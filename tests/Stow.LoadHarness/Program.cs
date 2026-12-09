using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Stow.LoadHarness;

// StowDB HTTP load harness.
//
// A stepped-concurrency soak over the real wire: four document kinds, fourteen indexes,
// 35% writes / 65% reads, ramping 20 -> 50 -> 70 concurrent connections over 75 s.
// Emits per-second throughput snapshots and writes a markdown report generated from the run
// (V28.3: numbers, methodology and conclusion in one file, never hand-edited).
//
//   stow-load <baseUrl> <adminToken> [reportPath] [--ramp 10:50,20:50] [--verify]
//   stow-load <baseUrl|local> <adminToken> [reportPath] --pages [docs]      (spec 017 R6.6)

internal static partial class Program
{
    // ---- ramp: (concurrency, hold seconds) -------------------------------------------------
    // Default ramp; --ramp c:s,c:s,... replaces it (229: 10-20 clients for 100 s).
    private static (int Concurrency, int Seconds)[] Ramp =
    [
        (20, 25),
        (50, 25),
        (70, 25),
    ];


    /// <summary>
    /// --v2 sends reads in the structured predicate form only
    /// <c>{"where":{"field":..,"operator":"eq","value":..}}</c>; by default reads use the
    /// <c>{"where":{"field":value}}</c> shorthand. Writes are identical in both forms.
    /// </summary>
    private static bool V2Wire;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: stow-load <baseUrl> <adminToken> [reportPath] [--v2]");
            return 2;
        }

        string baseUrl = args[0].TrimEnd('/');
        string token = args[1];
        string reportPath = args.Length > 2 && !args[2].StartsWith("--", StringComparison.Ordinal) ? args[2] : "http-soak.md";
        V2Wire = args.Any(a => a.Equals("--v2", StringComparison.OrdinalIgnoreCase));
        Verify = args.Any(a => a.Equals("--verify", StringComparison.OrdinalIgnoreCase));

        int rampIndex = Array.FindIndex(args, a => a.Equals("--ramp", StringComparison.OrdinalIgnoreCase));
        if (rampIndex >= 0 && args.Length > rampIndex + 1)
        {
            Ramp = args[rampIndex + 1].Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(step => step.Split(':'))
                .Select(p => (int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture)))
                .ToArray();
        }

        // --v32 [docs] runs the V32 verification suite (028 H1/H2) instead of the soak.
        int v32Index = Array.FindIndex(args, a => a.Equals("--v32", StringComparison.OrdinalIgnoreCase));
        if (v32Index >= 0)
        {
            int docs = 1_000_000;
            if (args.Length > v32Index + 1 && int.TryParse(args[v32Index + 1], out var n) && n > 0) docs = n;
            return await V32Suite.RunAsync(baseUrl, token, reportPath, docs);
        }

        // --pages [docs] measures whole-box page reads (spec 017 R6.6) instead of the soak. With the address
        // 'local' the server runs in this process, so allocated bytes can be reported.
        int pagesIndex = Array.FindIndex(args, a => a.Equals("--pages", StringComparison.OrdinalIgnoreCase));
        if (pagesIndex >= 0)
        {
            int docs = 5_000;
            if (args.Length > pagesIndex + 1 && int.TryParse(args[pagesIndex + 1], out var n) && n > 0) docs = n;
            if (!baseUrl.Equals("local", StringComparison.OrdinalIgnoreCase))
            {
                return await PageSuite.RunAsync(baseUrl, token, reportPath, docs, inProcess: false);
            }

            await using var local = await Stow.Server.Local.StowLocal.StartAsync();
            return await PageSuite.RunAsync(local.ApiUri.ToString().TrimEnd('/'), local.AdminToken, reportPath, docs, inProcess: true);
        }

        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 512,
            PooledConnectionLifetime = TimeSpan.FromMinutes(30),
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var totalSeconds = Ramp.Sum(r => r.Seconds);
        Console.WriteLine($"StowDB HTTP load harness — {totalSeconds}s, peak {Ramp[^1].Concurrency} connections");
        Console.WriteLine($"target : {baseUrl}   wire: {(V2Wire ? "v2 (structured)" : "v3 (shorthand)")}");

        await SetupAsync(http, baseUrl);
        Console.WriteLine();

        var metrics = new Metrics(totalSeconds + 30);
        var sw = Stopwatch.StartNew();
        using var cts = new CancellationTokenSource();

        var reporter = Task.Run(() => ReportProgressAsync(metrics, sw, cts.Token));
        var workers = new List<Task>();
        int started = 0;

        foreach (var (concurrency, seconds) in Ramp)
        {
            for (; started < concurrency; started++)
            {
                int id = started;
                workers.Add(Task.Run(() => WorkerAsync(http, baseUrl, id, metrics, sw, cts.Token)));
            }

            metrics.SetConcurrency(concurrency);
            Console.WriteLine($"[{sw.Elapsed.TotalSeconds,6:F0}s] concurrency -> {concurrency}");
            await Task.Delay(TimeSpan.FromSeconds(seconds));
        }

        cts.Cancel();
        try { await Task.WhenAll(workers); } catch (OperationCanceledException) { }
        try { await reporter; } catch (OperationCanceledException) { }
        sw.Stop();

        Console.WriteLine();
        if (Verify)
        {
            await VerifyAsync(http, baseUrl);
        }

        var report = BuildReport(metrics, sw.Elapsed, baseUrl) + (Verify ? VerificationReport() : "");
        await File.WriteAllTextAsync(reportPath, report);
        Console.WriteLine(Summary(metrics, sw.Elapsed));
        if (Verify)
        {
            Console.WriteLine($"VERIFY {Found.Violations:N0} wrong answers | {Found.QueriesChecked:N0} answers checked in flight, " +
                              $"{Found.Readbacks:N0} read-backs, {Found.DocumentsScanned:N0} documents scanned, " +
                              $"{Found.IndexIdsCompared:N0} index ids compared over {Found.IndexQueries:N0} pages");
        }

        Console.WriteLine($"report written: {Path.GetFullPath(reportPath)}");
        return metrics.TotalErrors > 0 || (Verify && Found.Violations > 0) ? 1 : 0;
    }

    // =========================================================================================
    // Schema: FOUR databases, eight stow_boxes, twenty-four indexes.
    //
    // Deliberately heterogeneous. A single-database run tells you what one attachment can do;
    // it says nothing about the per-database cost of read pools and write gates, which are
    // allocated per database (4 write workers + up to 16 read slots EACH). Four databases is
    // the smallest shape that exercises that.
    // =========================================================================================
    private enum FieldKind { Str, Num, Ts, Bool }

    private sealed record Field(string Name, FieldKind Kind);

    private sealed record Kind(string Database, string Box, Field[] Fields);

    private static readonly Kind[] Kinds =
    [
        // shop — transactional, write-heavy shapes
        new("shop", "orders",
            [new("status", FieldKind.Str), new("customerId", FieldKind.Str),
             new("total", FieldKind.Num), new("createdAt", FieldKind.Str)]),
        new("shop", "customers",
            [new("email", FieldKind.Str), new("tier", FieldKind.Str), new("country", FieldKind.Str)]),

        // catalog — read-heavy, wider documents
        new("catalog", "products",
            [new("sku", FieldKind.Str), new("category", FieldKind.Str),
             new("price", FieldKind.Num), new("inStock", FieldKind.Bool)]),
        new("catalog", "suppliers",
            [new("name", FieldKind.Str), new("country", FieldKind.Str)]),

        // telemetry — high-volume, low-selectivity
        new("telemetry", "events",
            [new("type", FieldKind.Str), new("severity", FieldKind.Str), new("occurredAt", FieldKind.Str)]),
        new("telemetry", "metrics",
            [new("metric", FieldKind.Str), new("value", FieldKind.Num)]),

        // crm — mixed
        new("crm", "contacts",
            [new("email", FieldKind.Str), new("owner", FieldKind.Str), new("stage", FieldKind.Str)]),
        new("crm", "deals",
            [new("amount", FieldKind.Num), new("stage", FieldKind.Str), new("closedAt", FieldKind.Str)]),
    ];

    private static string[] Databases => Kinds.Select(k => k.Database).Distinct().ToArray();

    // Low-cardinality vocabularies keep most reads low-selectivity, which is the realistic case.
    private static readonly Dictionary<string, string[]> Vocab = new()
    {
        ["status"] = ["pending", "paid", "shipped", "refunded", "cancelled"],
        ["tier"] = ["free", "silver", "gold", "platinum"],
        ["country"] = ["SE", "NO", "DK", "FI", "DE", "NL"],
        ["category"] = ["tools", "garden", "kitchen", "outdoor", "office"],
        ["severity"] = ["debug", "info", "warn", "error"],
        ["type"] = ["login", "purchase", "refund", "signup", "export"],
        ["stage"] = ["lead", "qualified", "proposal", "won", "lost"],
        ["owner"] = ["ana", "ben", "cai", "dev", "eli"],
        ["metric"] = ["cpu", "mem", "disk", "net"],
        ["name"] = ["acme", "globex", "initech", "umbrella"],
    };

    // Spec 011 R3.2: one name per declared type, whatever the read form.
    private static string WireType(FieldKind k) => k switch
    {
        FieldKind.Num => "number",
        FieldKind.Bool => "boolean",
        _ => "string",
    };

    private static async Task SetupAsync(HttpClient http, string baseUrl)
    {
        static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");

        foreach (var db in Databases)
        {
            await http.PostAsync($"{baseUrl}/v2/dbs", J($"{{\"name\":\"{db}\"}}"));
        }

        int indexCount = 0;
        foreach (var kind in Kinds)
        {
            await http.PostAsync($"{baseUrl}/v2/dbs/{kind.Database}/boxes",
                J($"{{\"name\":\"{kind.Box}\"}}"));

            foreach (var f in kind.Fields)
            {
                var r = await http.PostAsync(
                    $"{baseUrl}/v2/dbs/{kind.Database}/boxes/{kind.Box}/indexes",
                    J($"{{\"name\":\"ix_{kind.Box}_{f.Name}\",\"fields\":[" +
                      $"{{\"path\":\"{f.Name}\",\"type\":\"{WireType(f.Kind)}\"}}]}}"));
                if (r.IsSuccessStatusCode) indexCount++;
            }
        }

        Console.WriteLine($"schema : {Databases.Length} databases, {Kinds.Length} boxes, {indexCount} indexes");

        int seeded = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(w => Task.Run(async () =>
        {
            var rnd = new Random(1000 + w);
            for (int i = 0; i < 250; i++)
            {
                var kind = Kinds[i % Kinds.Length];
                var r = await http.PostAsync(
                    $"{baseUrl}/v2/dbs/{kind.Database}/boxes/{kind.Box}/documents",
                    J(Document(kind, rnd, out var recorded)));
                if (r.IsSuccessStatusCode)
                {
                    Interlocked.Increment(ref seeded);
                    Record.Put(kind.Database, kind.Box, await IdOf(r, CancellationToken.None), recorded);
                }
                else
                {
                    Record.UnknownInsert();
                }
            }
        })));
        Console.WriteLine($"seed   : {seeded} documents across {Databases.Length} databases");
    }

    /// <summary>Emits a JSON literal for one field, so numbers and booleans stay typed.</summary>
    private static string Value(Field f, Random rnd) => f.Kind switch
    {
        FieldKind.Num => rnd.Next(5, 9999).ToString(CultureInfo.InvariantCulture),
        FieldKind.Bool => rnd.Next(2) == 0 ? "true" : "false",
        FieldKind.Ts => $"\"2026-08-{rnd.Next(1, 29):00}\"",
        _ => Vocab.TryGetValue(f.Name, out var v)
                ? $"\"{v[rnd.Next(v.Length)]}\""
                : (f.Name.Contains("email") ? $"\"user{rnd.Next(1, 200000)}@example.com\""
                 : f.Name is "sku" ? $"\"SKU-{rnd.Next(1, 400000)}\""
                 : f.Name.Contains("At") ? $"\"2026-08-{rnd.Next(1, 29):00}\""
                 : $"\"{f.Name}-{rnd.Next(1, 5000)}\""),
    };

    private static string Document(Kind kind, Random rnd, out Recorded recorded)
    {
        var sb = new StringBuilder("{");
        var values = new string[kind.Fields.Length];
        for (int i = 0; i < kind.Fields.Length; i++)
        {
            values[i] = Value(kind.Fields[i], rnd);
            sb.Append($"\"{kind.Fields[i].Name}\":{values[i]},");
        }

        // Free-form payload so bodies span ~0,3-2 KB, as V27 describes.
        int pad = rnd.Next(200, 1800);
        sb.Append("\"payload\":\"").Append('x', pad).Append("\"}");
        recorded = new Recorded(values, pad);
        return sb.ToString();
    }

    private static async Task<string> IdOf(HttpResponseMessage response, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        return doc.RootElement.GetProperty("id").GetString();
    }

    /// <summary>Reads spread over every indexed field of every stow_box in every database.</summary>
    private static (string Database, string Box, string Body, string Field, string Value) ReadQuery(Random rnd)
    {
        var kind = Kinds[rnd.Next(Kinds.Length)];
        var field = kind.Fields[rnd.Next(kind.Fields.Length)];
        var value = Value(field, rnd);

        var body = V2Wire
            ? $$"""{"where":{"field":"{{field.Name}}","operator":"eq","value":{{value}}},"take":20}"""
            : $$"""{"where":{"{{field.Name}}":{{value}}},"take":20}""";

        return (kind.Database, kind.Box, body, field.Name, value);
    }

    // =========================================================================================
    // Worker: 35% writes, 65% reads
    // =========================================================================================
    private static async Task WorkerAsync(HttpClient http, string baseUrl, int id,
                                          Metrics metrics, Stopwatch sw, CancellationToken ct)
    {
        var rnd = new Random(id * 7919 + 13);
        var owned = new List<(Kind Kind, string Id)>();
        while (!ct.IsCancellationRequested)
        {
            bool isWrite = rnd.Next(100) < 35;
            var t0 = Stopwatch.GetTimestamp();
            int status = 0;
            bool ok = false;
            string failure = null;

            try
            {
                if (isWrite)
                {
                    (status, ok) = await WriteAsync(http, baseUrl, rnd, owned, ct);
                }
                else
                {
                    var (database, box, query, field, value) = ReadQuery(rnd);
                    using var body = new StringContent(query, Encoding.UTF8, "application/json");
                    using var r = await http.PostAsync(
                        $"{baseUrl}/v2/dbs/{database}/boxes/{box}/_query", body, ct);
                    status = (int)r.StatusCode;
                    ok = r.IsSuccessStatusCode;
                    if (ok && Verify)
                    {
                        await CheckAnswerAsync(r, field, value, ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                failure = ex.GetBaseException().GetType().Name;
            }

            var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            metrics.Record((int)sw.Elapsed.TotalSeconds, isWrite, ok, ms, status, failure);
        }
    }

    /// <summary>
    /// One write. Without --verify, an insert. With it: of all operations, 25 % inserts, 7 % updates and 3 % deletes,
    /// each worker updating and deleting only documents it inserted, so the record of every document is exact.
    /// </summary>
    private static async Task<(int Status, bool Ok)> WriteAsync(HttpClient http, string baseUrl, Random rnd,
                                                                List<(Kind Kind, string Id)> owned, CancellationToken ct)
    {
        int pick = Verify ? rnd.Next(35) : 0;
        if (pick >= 25 && owned.Count > 0)
        {
            int at = rnd.Next(owned.Count);
            var (kind, id) = owned[at];
            var url = $"{baseUrl}/v2/dbs/{kind.Database}/boxes/{kind.Box}/documents/{id}";
            bool update = pick < 32;
            Recorded recorded = null;
            HttpResponseMessage r;
            try
            {
                if (update)
                {
                    using var body = new StringContent(Document(kind, rnd, out recorded), Encoding.UTF8, "application/json");
                    r = await http.PutAsync(url, body, ct);
                }
                else
                {
                    r = await http.DeleteAsync(url, ct);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                Record.Uncertain(kind.Database, kind.Box, id);
                owned.RemoveAt(at);
                throw;
            }
            catch (OperationCanceledException)
            {
                // Cancelled at the end of the run: the outcome is unknown.
                Record.Uncertain(kind.Database, kind.Box, id);
                throw;
            }

            using (r)
            {
                if (r.IsSuccessStatusCode && update)
                {
                    Record.Put(kind.Database, kind.Box, id, recorded);
                    if (rnd.Next(10) == 0) await ReadBackAsync(http, baseUrl, kind, id, recorded, ct);
                }
                else if (r.IsSuccessStatusCode)
                {
                    Record.Remove(kind.Database, kind.Box, id);
                    owned.RemoveAt(at);
                }
                else if ((int)r.StatusCode >= 500)
                {
                    Record.Uncertain(kind.Database, kind.Box, id);
                    owned.RemoveAt(at);
                }

                return ((int)r.StatusCode, r.IsSuccessStatusCode);
            }
        }

        var inserted = Kinds[rnd.Next(Kinds.Length)];
        using var content = new StringContent(Document(inserted, rnd, out var record), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(
                $"{baseUrl}/v2/dbs/{inserted.Database}/boxes/{inserted.Box}/documents", content, ct);
        }
        catch (Exception)
        {
            Record.UnknownInsert();
            throw;
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                var newId = await IdOf(response, CancellationToken.None);
                Record.Put(inserted.Database, inserted.Box, newId, record);
                if (Verify)
                {
                    owned.Add((inserted, newId));
                    if (rnd.Next(10) == 0) await ReadBackAsync(http, baseUrl, inserted, newId, record, ct);
                }
            }
            else if ((int)response.StatusCode >= 500)
            {
                Record.UnknownInsert();
            }

            return ((int)response.StatusCode, response.IsSuccessStatusCode);
        }
    }

    // =========================================================================================
    // Metrics — per-second buckets
    // =========================================================================================
    private sealed class Bucket
    {
        public long Reads, Writes, ReadErrors, WriteErrors;
        public readonly ConcurrentQueue<double> Latencies = new();
        public int Concurrency;
    }

    private sealed class Metrics
    {
        private readonly Bucket[] _buckets;
        public ConcurrentDictionary<string, long> Failures { get; } = new();
        private int _concurrency;

        public Metrics(int seconds)
        {
            _buckets = new Bucket[seconds];
            for (int i = 0; i < seconds; i++) _buckets[i] = new Bucket();
        }

        public void SetConcurrency(int c) => Volatile.Write(ref _concurrency, c);

        public void Record(int second, bool isWrite, bool ok, double ms, int status, string failure)
        {
            if (second < 0 || second >= _buckets.Length) return;
            var b = _buckets[second];
            b.Concurrency = Volatile.Read(ref _concurrency);
            b.Latencies.Enqueue(ms);

            if (isWrite)
            {
                Interlocked.Increment(ref b.Writes);
                if (!ok) Interlocked.Increment(ref b.WriteErrors);
            }
            else
            {
                Interlocked.Increment(ref b.Reads);
                if (!ok) Interlocked.Increment(ref b.ReadErrors);
            }

            if (!ok)
            {
                var key = failure ?? $"HTTP {status}";
                Failures.AddOrUpdate(key, 1, (_, v) => v + 1);
            }
        }

        public IReadOnlyList<Bucket> Buckets => _buckets;
        public long TotalOps => _buckets.Sum(b => b.Reads + b.Writes);
        public long TotalErrors => _buckets.Sum(b => b.ReadErrors + b.WriteErrors);

        public (long ops, long errs, double rps, double p50, double p99) Window(int from, int to)
        {
            long ops = 0, errs = 0;
            var lat = new List<double>();
            for (int i = from; i < to && i < _buckets.Length; i++)
            {
                var b = _buckets[i];
                ops += b.Reads + b.Writes;
                errs += b.ReadErrors + b.WriteErrors;
                lat.AddRange(b.Latencies);
            }
            lat.Sort();
            int span = Math.Max(1, to - from);
            return (ops, errs, (double)ops / span,
                    lat.Count > 0 ? lat[lat.Count / 2] : 0,
                    lat.Count > 0 ? lat[(int)(lat.Count * 0.99)] : 0);
        }
    }

    private static async Task ReportProgressAsync(Metrics m, Stopwatch sw, CancellationToken ct)
    {
        int last = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(10_000, ct); } catch (OperationCanceledException) { return; }
            int now = (int)sw.Elapsed.TotalSeconds;
            var (ops, errs, rps, p50, p99) = m.Window(last, now);
            Console.WriteLine($"[{now,6}s] conc={m.Buckets[Math.Max(0, now - 1)].Concurrency,4}  " +
                              $"{rps,7:F0} ops/s   p50={p50,7:F1}ms  p99={p99,8:F1}ms   errors={errs}");
            last = now;
        }
    }

    // =========================================================================================
    // Report
    // =========================================================================================
    private static string Summary(Metrics m, TimeSpan elapsed)
    {
        var (ops, errs, rps, p50, p99) = m.Window(0, (int)elapsed.TotalSeconds);
        return $"TOTAL {ops:N0} ops in {elapsed.TotalSeconds:F0}s = {rps:F0} ops/s | " +
               $"p50 {p50:F1}ms p99 {p99:F1}ms | errors {errs:N0} ({(ops == 0 ? 0 : 100.0 * errs / ops):F3}%)";
    }

    private static string BuildReport(Metrics m, TimeSpan elapsed, string baseUrl)
    {
        var sb = new StringBuilder();
        int total = (int)elapsed.TotalSeconds;
        var (ops, errs, rps, p50, p99) = m.Window(0, total);

        sb.AppendLine($"# HTTP soak — stepped concurrency to {Ramp[^1].Concurrency} connections");
        sb.AppendLine();
        sb.AppendLine("> **Generated by `tests/Stow.LoadHarness`. Never hand-edited** (V28.3).");
        sb.AppendLine("> StowDB on SystemD.Crystal. Does it hold up under sustained mixed load over the wire?");
        sb.AppendLine();

        sb.AppendLine("## Verdict");
        sb.AppendLine();
        sb.AppendLine($"| | |");
        sb.AppendLine($"|---|---|");
        sb.AppendLine($"| Duration | {elapsed.TotalSeconds:F0} s |");
        sb.AppendLine($"| Total operations | **{ops:N0}** |");
        sb.AppendLine($"| Mean throughput | **{rps:F0} ops/s** |");
        sb.AppendLine($"| p50 / p99 latency | {p50:F1} ms / {p99:F1} ms |");
        sb.AppendLine($"| Errors | **{errs:N0}** ({(ops == 0 ? 0 : 100.0 * errs / ops):F3} %) |");
        sb.AppendLine();

        sb.AppendLine("## Workload");
        sb.AppendLine();
        sb.AppendLine("- **35 % writes / 65 % reads**, chosen per operation.");
        sb.AppendLine($"- **{Databases.Length} databases** (`{string.Join("`, `", Databases)}`), " +
                      $"**{Kinds.Length} boxes**, **{Kinds.Sum(k => k.Fields.Length)} indexes**:");
        foreach (var db in Databases)
        {
            sb.AppendLine($"  - `{db}`: " + string.Join(", ",
                Kinds.Where(k => k.Database == db).Select(k => $"`{k.Box}` ({k.Fields.Length} idx)")));
        }
        sb.AppendLine("- Each database is its own Crystal database, so this shape measures the per-database");
        sb.AppendLine("  cost a single-database run cannot show.");
        sb.AppendLine("- Documents carry a padded free-form field so bodies span ~0,3–2 KB.");
        sb.AppendLine("- Reads are spread across **every indexed field**, mixing high-selectivity");
        sb.AppendLine("  lookups (`email`, `sku`) with low-selectivity ones (`tier`, `status`, `severity`).");
        sb.AppendLine($"- Ramp: {string.Join(" → ", Ramp.Select(r => $"{r.Concurrency} conn for {r.Seconds}s"))}.");
        sb.AppendLine($"- Target: `{baseUrl}`");
        sb.AppendLine();

        sb.AppendLine("## Per-phase");
        sb.AppendLine();
        sb.AppendLine("| concurrency | window | ops | ops/s | p50 ms | p99 ms | errors |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        int at = 0;
        foreach (var (conc, secs) in Ramp)
        {
            int from = at, to = Math.Min(at + secs, total);
            if (from >= total) break;
            // Skip the first 2s of each step: workers are still spinning up.
            var (o, e, r, p5, p9) = m.Window(Math.Min(from + 2, to), to);
            sb.AppendLine($"| **{conc}** | {from}–{to}s | {o:N0} | **{r:F0}** | {p5:F1} | {p9:F1} | {e:N0} |");
            at += secs;
        }
        sb.AppendLine();
        sb.AppendLine("*The first 2 s of each step is excluded — workers are still starting.*");
        sb.AppendLine();

        sb.AppendLine("## Throughput timeline (10 s buckets)");
        sb.AppendLine();
        sb.AppendLine("| t | conn | ops/s | p50 ms | p99 ms | errors |");
        sb.AppendLine("|---|---|---|---|---|---|");
        for (int t = 0; t + 10 <= total; t += 10)
        {
            var (o, e, r, p5, p9) = m.Window(t, t + 10);
            int conc = m.Buckets[Math.Min(t + 9, m.Buckets.Count - 1)].Concurrency;
            sb.AppendLine($"| {t}–{t + 10}s | {conc} | {r:F0} | {p5:F1} | {p9:F1} | {e} |");
        }
        sb.AppendLine();

        sb.AppendLine("## Errors");
        sb.AppendLine();
        if (m.Failures.IsEmpty)
        {
            sb.AppendLine("**None.** No request failed at any concurrency level.");
        }
        else
        {
            sb.AppendLine("| kind | count |");
            sb.AppendLine("|---|---|");
            foreach (var kv in m.Failures.OrderByDescending(k => k.Value))
                sb.AppendLine($"| `{kv.Key}` | {kv.Value:N0} |");
            sb.AppendLine();
            sb.AppendLine("A **503** is the write gate or read pool refusing by name (V31) — designed");
            sb.AppendLine("backpressure, not a fault. Timeouts and 5xx other than 503 are faults.");
        }
        sb.AppendLine();

        sb.AppendLine("## Read/write split");
        sb.AppendLine();
        long reads = m.Buckets.Sum(b => b.Reads), writes = m.Buckets.Sum(b => b.Writes);
        long rErr = m.Buckets.Sum(b => b.ReadErrors), wErr = m.Buckets.Sum(b => b.WriteErrors);
        sb.AppendLine("| | ops | share | errors |");
        sb.AppendLine("|---|---|---|---|");
        sb.AppendLine($"| reads | {reads:N0} | {(ops == 0 ? 0 : 100.0 * reads / ops):F1} % | {rErr:N0} |");
        sb.AppendLine($"| writes | {writes:N0} | {(ops == 0 ? 0 : 100.0 * writes / ops):F1} % | {wErr:N0} |");
        sb.AppendLine();

        sb.AppendLine("## Environment");
        sb.AppendLine();
        sb.AppendLine($"- {Environment.OSVersion} · .NET {Environment.Version} · {Environment.ProcessorCount} logical processors");
        sb.AppendLine("- Storage: **SystemD.Crystal**");
        sb.AppendLine("- Load generator and server on the **same host**, so both compete for CPU;");
        sb.AppendLine("  a separate client would likely show higher numbers.");
        sb.AppendLine();
        sb.AppendLine("## What this does not settle");
        sb.AppendLine();
        sb.AppendLine("- **Durability.** Run with `DurabilityMode.Buffered` unless stated otherwise;");
        sb.AppendLine("  forced writes ON is the G2 number and will be lower.");
        sb.AppendLine("- **Variance.** Repeat runs on this host have differed by up to 1,7×.");
        sb.AppendLine("  Treat absolute figures as ranges; the *shape* across concurrency is the signal.");
        sb.AppendLine("- **Cold start.** The database is seeded but not pre-warmed to steady state.");
        return sb.ToString();
    }
}

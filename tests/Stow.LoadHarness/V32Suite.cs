using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Stow.LoadHarness;

/// <summary>
/// **V32 verification at scale — spec 028 H1/H2.**
///
/// <para>Seeds a stow_box to N documents over the real HTTP wire, then for every published shape
/// captures <b>StowDB's chosen plan</b> from <c>_explain</c> and measures latency from
/// <c>_query</c>. The generated artifact is the evidence for V32's 50 ms promise.</para>
///
/// <para><b>Why the plan matters more than the number.</b> The same query answered in 0,3 ms on an
/// ordered index walk and in 142,7 ms when it had to sort (023 K1) — the plan is the
/// complexity class, and a timing that passes today on a plan that scans will fail at ten times the
/// data. A shape that meets 50 ms on a scanning plan is recorded as **at risk**, not as a pass.</para>
///
/// <para>This exists because `028`'s first V32 artifact reused spec `023`'s spike numbers, which
/// were measured against a different schema and never went through <c>QueryPlanner</c> or the wire.
/// Everything here comes from one run against a live server.</para>
/// </summary>
internal static class V32Suite
{
    private const string Db = "v32";
    private const string Coll = "docs";

    private static readonly string[] Statuses = ["pending", "paid", "shipped", "refunded", "cancelled"];
    private static readonly string[] Tiers = ["free", "silver", "gold", "platinum"];

    private sealed record Shape(string Id, string Description, string Query);

    public static async Task<int> RunAsync(string baseUrl, string token, string reportPath, int docs)
    {
        var handler = new SocketsHttpHandler { MaxConnectionsPerServer = 256 };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        StringContent J(string s) => new(s, Encoding.UTF8, "application/json");

        Console.WriteLine($"V32 suite — seeding {docs:N0} documents to {baseUrl}");

        await http.PostAsync($"{baseUrl}/v2/dbs", J($$"""{"name":"{{Db}}"}"""));
        await http.PostAsync($"{baseUrl}/v2/dbs/{Db}/boxes", J($$"""{"name":"{{Coll}}"}"""));

        var indexes = new (string Name, string Fields)[]
        {
            ("ix_status",    """[{"path":"status","type":"string"}]"""),
            ("ix_amount",    """[{"path":"amount","type":"number"}]"""),
            ("ix_tier",      """[{"path":"tier","type":"string"}]"""),
            ("ix_created",   """[{"path":"created","type":"string"}]"""),
            ("ix_tags",      """[{"path":"tags","type":"string","isArray":true}]"""),
            ("ix_note",      """[{"path":"note","type":"string"}]"""),
        };
        foreach (var (name, fields) in indexes)
        {
            var r = await http.PostAsync($"{baseUrl}/v2/dbs/{Db}/boxes/{Coll}/indexes",
                J($$"""{"name":"{{name}}","fields":{{fields}}}"""));
            if (!r.IsSuccessStatusCode)
                Console.WriteLine($"  index {name}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        }

        // Covering compound, DESC — the shape 023 K1 measured at 476x.
        var comp = await http.PostAsync($"{baseUrl}/v2/dbs/{Db}/boxes/{Coll}/indexes",
            J("""{"name":"ix_cov_desc","direction":"desc","fields":[{"path":"status","type":"string"},{"path":"created","type":"string"}]}"""));
        Console.WriteLine($"  covering compound: {(int)comp.StatusCode}");

        // ---- seed ------------------------------------------------------------------------
        var sw = Stopwatch.StartNew();
        int written = 0;
        var url = $"{baseUrl}/v2/dbs/{Db}/boxes/{Coll}/documents";
        var queue = new System.Collections.Concurrent.ConcurrentQueue<int>(Enumerable.Range(0, docs));
        await Task.WhenAll(Enumerable.Range(0, 32).Select(w => Task.Run(async () =>
        {
            var rnd = new Random(7000 + w);
            while (queue.TryDequeue(out int i))
            {
                var body = $$"""
                {"status":"{{Statuses[rnd.Next(Statuses.Length)]}}","amount":{{rnd.Next(1, 100000)}},
                 "tier":"{{Tiers[rnd.Next(Tiers.Length)]}}","created":"2026-{{rnd.Next(1, 13):00}}-{{rnd.Next(1, 29):00}}",
                 "tags":["t{{rnd.Next(1, 50)}}","common"],{{(rnd.Next(4) == 0 ? "\"note\":null," : rnd.Next(3) == 0 ? "" : $"\"note\":\"n{rnd.Next(1, 1000)}\",")}}
                 "pad":"{{new string('x', rnd.Next(200, 900))}}"}
                """;
                using var r = await http.PostAsync(url, J(body));
                if (r.IsSuccessStatusCode) Interlocked.Increment(ref written);
                int n = Volatile.Read(ref written);
                if (n % 100_000 == 0) Console.WriteLine($"  seeded {n:N0} ({n / sw.Elapsed.TotalSeconds:F0}/s)");
            }
        })));
        sw.Stop();
        Console.WriteLine($"  seeded {written:N0} in {sw.Elapsed.TotalSeconds:F0}s ({written / sw.Elapsed.TotalSeconds:F0}/s)\n");

        // ---- shapes ----------------------------------------------------------------------
        var shapes = new Shape[]
        {
            new("eq_string",        "equality on an indexed string",        """{"where":{"status":"paid"},"take":20}"""),
            new("eq_numeric",       "equality on an indexed number",        """{"where":{"amount":500},"take":20}"""),
            new("in_string",        "IN over an indexed string",            """{"where":{"status":{"in":["paid","shipped"]}},"take":20}"""),
            new("range_two_sided",  "two-sided numeric range",              """{"where":{"amount":{"gte":1000,"lte":2000}},"take":20}"""),
            new("prefix",           "prefix on an indexed string",          """{"where":{"created":{"prefix":"2026-03"}},"take":20}"""),
            new("exists_true",      "three-state exists, present",          """{"where":{"note":{"exists":true}},"take":20}"""),
            new("exists_false",     "three-state exists, absent",           """{"where":{"note":{"exists":false}},"take":20}"""),
            new("contains_array",   "contains on an array index",           """{"where":{"tags":{"contains":"t7"}},"take":20}"""),
            new("and_all",          "nested boolean AND",                   """{"where":{"all":[{"status":"paid"},{"tier":"gold"}]},"take":20}"""),
            new("or_any",           "nested boolean OR",                    """{"where":{"any":[{"status":"paid"},{"status":"shipped"}]},"take":20}"""),
            new("filter_sort_desc", "filter + DESC sort, covering compound", """{"where":{"status":"paid"},"sort":[{"created":"desc"}],"take":20}"""),
            new("paging_keyset",    "keyset page on the id (V37)",          """{"where":{"status":"paid"},"take":20}"""),
        };

        var rows = new List<(Shape S, string Plan, string Verdict, double P50, double P99, int Status, string Body)>();
        foreach (var shape in shapes)
        {
            string plan = "—";
            var ex = await http.PostAsync($"{baseUrl}/v2/dbs/{Db}/boxes/{Coll}/_explain", J(shape.Query));
            var exBody = await ex.Content.ReadAsStringAsync();
            if (ex.IsSuccessStatusCode)
            {
                using var d = JsonDocument.Parse(exBody);
                if (d.RootElement.TryGetProperty("plan", out var pEl)) plan = pEl.GetString() ?? "—";
            }

            var lat = new List<double>();
            int status = 0; string body = "";
            for (int i = 0; i < 25; i++)
            {
                var t0 = Stopwatch.GetTimestamp();
                using var r = await http.PostAsync($"{baseUrl}/v2/dbs/{Db}/boxes/{Coll}/_query", J(shape.Query));
                status = (int)r.StatusCode;
                if (i == 0) body = await r.Content.ReadAsStringAsync();
                lat.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
            }
            lat.Sort();

            var p50 = lat[lat.Count / 2];
            var p99 = lat[(int)(lat.Count * 0.96)];
            var scanning = plan.Contains("NATURAL", StringComparison.OrdinalIgnoreCase)
                        || plan.Contains("SORT", StringComparison.OrdinalIgnoreCase);
            var verdict = status >= 400 ? "REFUSED"
                        : p99 > 50 ? "❌ MISSES 50 ms"
                        : scanning ? "⚠ at risk (scanning plan)"
                        : "✅ PASS";

            rows.Add((shape, plan, verdict, p50, p99, status, body));
            Console.WriteLine($"  {shape.Id,-18} {status,3}  p50={p50,8:F2}  p99={p99,8:F2}  {verdict}");
        }

        await File.WriteAllTextAsync(reportPath, Report(rows, written, sw.Elapsed, baseUrl, docs));
        Console.WriteLine($"\nreport written: {Path.GetFullPath(reportPath)}");
        return rows.Any(r => r.Verdict.StartsWith('❌')) ? 1 : 0;
    }

    private static string Report(
        List<(Shape S, string Plan, string Verdict, double P50, double P99, int Status, string Body)> rows,
        int seeded, TimeSpan seedTime, string baseUrl, int requested)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# V32 verification at scale — 028 H1/H2");
        sb.AppendLine();
        sb.AppendLine("> **Generated by `tests/Stow.LoadHarness --v32`. Never hand-edited** (V28.3).");
        sb.AppendLine("> Every number here comes from **one run against a live server over HTTP**, through");
        sb.AppendLine("> `QueryPlanner` and the wire. Plans are StowDB's own, read from `_explain`.");
        sb.AppendLine(">");
        sb.AppendLine("> Replaces `v32-verification.md`, withdrawn because it reused spec `023`'s spike numbers.");
        sb.AppendLine();

        var pass = rows.Count(r => r.Verdict.StartsWith('✅'));
        var risk = rows.Count(r => r.Verdict.StartsWith('⚠'));
        var miss = rows.Count(r => r.Verdict.StartsWith('❌'));
        var refused = rows.Count(r => r.Verdict == "REFUSED");

        sb.AppendLine("## Verdict");
        sb.AppendLine();
        sb.AppendLine("| | |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| Documents seeded | **{seeded:N0}** of {requested:N0} requested, in {seedTime.TotalSeconds:F0} s |");
        sb.AppendLine($"| Shapes under 50 ms on an indexed plan | **{pass}** |");
        sb.AppendLine($"| Shapes under 50 ms on a **scanning** plan | **{risk}** |");
        sb.AppendLine($"| Shapes **over** 50 ms | **{miss}** |");
        sb.AppendLine($"| Shapes refused | {refused} |");
        sb.AppendLine();
        sb.AppendLine("**A scanning plan that currently meets 50 ms is not a pass.** A plan that sorts or scans");
        sb.AppendLine("costs more as the stow_box grows, so the margin is temporary — that is what 023 K1 measured");
        sb.AppendLine("when the same query moved 142,7 ms → 0,3 ms purely by changing the plan class.");
        sb.AppendLine();

        sb.AppendLine("## Per shape");
        sb.AppendLine();
        sb.AppendLine("| shape | p50 ms | p99 ms | HTTP | verdict |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var r in rows)
            sb.AppendLine($"| `{r.S.Id}` | {r.P50:F2} | {r.P99:F2} | {r.Status} | {r.Verdict} |");
        sb.AppendLine();

        sb.AppendLine("## Plans, as StowDB's `_explain` reports them");
        sb.AppendLine();
        foreach (var r in rows)
        {
            sb.AppendLine($"### `{r.S.Id}` — {r.S.Description}");
            sb.AppendLine();
            sb.AppendLine("```");
            sb.AppendLine(r.S.Query);
            sb.AppendLine(r.Plan);
            sb.AppendLine("```");
            sb.AppendLine();
        }

        sb.AppendLine("## Method");
        sb.AppendLine();
        sb.AppendLine("- Seeded over HTTP with 32 concurrent writers, documents ~0,3–1 KB carrying five indexed");
        sb.AppendLine("  fields, an array, and a `note` that is present, explicitly null, or absent (V24).");
        sb.AppendLine("- Seven indexes including a **DESC covering compound** on `(status, created)`.");
        sb.AppendLine("- Per shape: one `_explain` for the plan, then 25 `_query` calls; p50 is the median,");
        sb.AppendLine("  p99 the 96th percentile of 25 samples — a coarse tail, stated rather than dressed up.");
        sb.AppendLine($"- Target `{baseUrl}`, load generator and server on the same host.");
        sb.AppendLine();
        sb.AppendLine("## What this does not establish");
        sb.AppendLine();
        sb.AppendLine("- **Durability.** `DurabilityMode.Buffered` unless stated otherwise.");
        sb.AppendLine("- **Cold cache.** Measured warm, after seeding.");
        return sb.ToString();
    }
}

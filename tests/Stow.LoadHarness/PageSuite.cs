using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Stow.LoadHarness;

/// <summary>
/// **Reading a stow_box page by page — spec 017 R6.6.**
///
/// <para>Seeds N documents of about 1 KiB over the wire, then reads the whole stow_box repeatedly through
/// <c>POST …/_query</c> and through <c>GET …/documents</c>, following the continuation to the end. Every traversal is
/// verified: each seeded document arrives exactly once and with the body that was written, so no throughput is
/// reported for answers that were not checked (playbook § 5).</para>
///
/// <para>With the address <c>local</c> the server runs in this process, and the bytes allocated per traversal are
/// reported as well. That figure includes this harness's own reading of the replies, which is the same code in every
/// run, so a difference between two runs is the server's.</para>
/// </summary>
internal static class PageSuite
{
    private const string Db = "pages";
    private const int PageTake = 1000;
    private const int Warmup = 5;
    private const int Measured = 40;

    private sealed record Result(string Name, double MedianMs, double P95Ms, double DocsPerSecond, int Requests, long ReplyBytes, long? AllocatedBytes);

    public static async Task<int> RunAsync(string baseUrl, string token, string reportPath, int docs, bool inProcess)
    {
        var handler = new SocketsHttpHandler { MaxConnectionsPerServer = 64 };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        StringContent J(string s) => new(s, Encoding.UTF8, "application/json");

        var box = "docs" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var root = $"{baseUrl}/v2/dbs/{Db}/boxes/{box}";
        Console.WriteLine($"page suite — {docs:N0} documents of ~1 KiB, {(inProcess ? "server in this process" : baseUrl)}");

        await http.PostAsync($"{baseUrl}/v2/dbs", J($$"""{"name":"{{Db}}"}"""));
        (await http.PostAsync($"{baseUrl}/v2/dbs/{Db}/boxes", J($$"""{"name":"{{box}}"}"""))).EnsureSuccessStatusCode();

        // ---- seed: {"n":i,"pad":"x…"}, 1024 bytes as sent ----------------------------------
        var queue = new System.Collections.Concurrent.ConcurrentQueue<int>(Enumerable.Range(0, docs));
        int written = 0;
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            while (queue.TryDequeue(out int i))
            {
                using var r = await http.PostAsync($"{root}/documents", J(Body(i)));
                r.EnsureSuccessStatusCode();
                Interlocked.Increment(ref written);
            }
        })));
        Console.WriteLine($"  seeded {written:N0}");

        string durability = "unknown";
        using (var caps = JsonDocument.Parse(await http.GetStringAsync($"{baseUrl}/v2/_capabilities")))
        {
            if (caps.RootElement.TryGetProperty("durability", out var d) && d.TryGetProperty("mode", out var m))
            {
                durability = m.GetString();
            }
        }

        var results = new List<Result>
        {
            await MeasureAsync("POST _query", docs, inProcess, () => TraverseQueryAsync(http, root, docs)),
            await MeasureAsync("GET documents", docs, inProcess, () => TraverseListAsync(http, root, docs)),
        };

        var report = new StringBuilder();
        report.AppendLine("# Page reads (spec 017 R6.6)");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"- Documents: {docs:N0} of 1,024 bytes as sent; `take` {PageTake}; every traversal verified.");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Server: {(inProcess ? "in this process" : "separate process")}; durability `{durability}`.");
        report.AppendLine(CultureInfo.InvariantCulture, $"- Harness build: {BuildConfiguration}; {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; {Environment.ProcessorCount} logical processors.");
        report.AppendLine(CultureInfo.InvariantCulture, $"- {Warmup} warm-up traversals, then {Measured} measured, one after another on one connection.");
        report.AppendLine();
        report.AppendLine("| Read | Median ms | p95 ms | Documents/s | Requests | Reply bytes | Allocated bytes per traversal |");
        report.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
        foreach (var r in results)
        {
            report.AppendLine(CultureInfo.InvariantCulture,
                $"| {r.Name} | {r.MedianMs:F1} | {r.P95Ms:F1} | {r.DocsPerSecond:N0} | {r.Requests} | {r.ReplyBytes:N0} | {(r.AllocatedBytes is { } a ? a.ToString("N0", CultureInfo.InvariantCulture) : "not measured")} |");
        }

        await File.WriteAllTextAsync(reportPath, report.ToString());
        Console.WriteLine();
        Console.WriteLine(report.ToString());
        Console.WriteLine($"report written: {Path.GetFullPath(reportPath)}");
        return 0;
    }

    private static string BuildConfiguration =>
#if DEBUG
        "Debug";
#else
        "Release";
#endif

    private const int BodyBytes = 1024;

    private static string Body(int i)
    {
        var head = "{\"n\":" + i.ToString(CultureInfo.InvariantCulture) + ",\"pad\":\"";
        return head + new string('x', BodyBytes - head.Length - 2) + "\"}";
    }

    private static async Task<Result> MeasureAsync(string name, int docs, bool inProcess, Func<Task<(int Requests, long Bytes)>> traverse)
    {
        for (var i = 0; i < Warmup; i++)
        {
            await traverse();
        }

        var times = new double[Measured];
        (int Requests, long Bytes) last = default;
        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < Measured; i++)
        {
            var sw = Stopwatch.StartNew();
            last = await traverse();
            times[i] = sw.Elapsed.TotalMilliseconds;
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        Array.Sort(times);
        var median = times[Measured / 2];
        var p95 = times[(int)(Measured * 0.95)];
        Console.WriteLine($"  {name}: median {median:F1} ms");
        return new Result(name, median, p95, docs / (median / 1000d), last.Requests, last.Bytes, inProcess ? allocated / Measured : null);
    }

    /// <summary><c>_query</c> with no filter is id order (algebra.md § 3); the traversal ends when no continuation is returned.</summary>
    private static async Task<(int Requests, long Bytes)> TraverseQueryAsync(HttpClient http, string root, int docs)
    {
        var seen = new bool[docs];
        int count = 0, requests = 0;
        long bytes = 0;
        string after = null;
        while (true)
        {
            var body = after == null ? $$"""{"take":{{PageTake}}}""" : $$"""{"take":{{PageTake}},"after":"{{after}}"}""";
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var r = await http.PostAsync($"{root}/_query", content);
            r.EnsureSuccessStatusCode();
            var reply = await r.Content.ReadAsByteArrayAsync();
            requests++;
            bytes += reply.Length;
            using var page = JsonDocument.Parse(reply);
            count += Check(page.RootElement.GetProperty("items"), seen);
            after = page.RootElement.TryGetProperty("continuationToken", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (after == null)
            {
                break;
            }
        }

        Complete(count, docs, "_query");
        return (requests, bytes);
    }

    /// <summary>The document list; the traversal ends when <c>next</c> is absent (protocol § 5.14).</summary>
    private static async Task<(int Requests, long Bytes)> TraverseListAsync(HttpClient http, string root, int docs)
    {
        var seen = new bool[docs];
        int count = 0, requests = 0;
        long bytes = 0;
        string after = null;
        while (true)
        {
            using var r = await http.GetAsync($"{root}/documents?take={PageTake}" + (after == null ? "" : "&after=" + Uri.EscapeDataString(after)));
            r.EnsureSuccessStatusCode();
            var reply = await r.Content.ReadAsByteArrayAsync();
            requests++;
            bytes += reply.Length;
            using var page = JsonDocument.Parse(reply);
            count += Check(page.RootElement.GetProperty("items"), seen);
            after = page.RootElement.TryGetProperty("next", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (after == null)
            {
                break;
            }
        }

        Complete(count, docs, "documents");
        return (requests, bytes);
    }

    /// <summary>Each item is a seeded document, not seen before in this traversal, with the padding that was written.</summary>
    private static int Check(JsonElement items, bool[] seen)
    {
        var count = 0;
        foreach (var item in items.EnumerateArray())
        {
            var document = item.GetProperty("document");
            var n = document.GetProperty("n").GetInt32();
            if (n < 0 || n >= seen.Length || seen[n])
            {
                throw new InvalidOperationException($"Document n={n} is unknown or was returned twice.");
            }

            var head = "{\"n\":" + n.ToString(CultureInfo.InvariantCulture) + ",\"pad\":\"";
            if (document.GetProperty("pad").GetString().Length != BodyBytes - head.Length - 2)
            {
                throw new InvalidOperationException($"Document n={n} came back with a different body.");
            }

            seen[n] = true;
            count++;
        }

        return count;
    }

    private static void Complete(int count, int docs, string read)
    {
        if (count != docs)
        {
            throw new InvalidOperationException($"{read} returned {count} documents; {docs} were written.");
        }
    }
}

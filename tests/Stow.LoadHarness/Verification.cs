using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Stow.LoadHarness;

// --verify: correctness under load.
//
// Every acknowledged write is recorded on the client: the document's indexed values and its payload length, by id.
// With --verify the write mix also updates and deletes, each worker touching only documents it inserted itself, so
// the record of a document is exact (one writer per document, in order). Three checks:
//
//   1. In flight, every query answer is checked against its predicate.
//   2. In flight, one acknowledged write in ten is read back by id at once (read-your-writes).
//   3. After the run, each stow_box is scanned whole and compared with the record (no lost, extra or stale
//      document), and each index is queried, page by page, for every value of a low-cardinality field and a sample of
//      the others; the answer must be exactly the recorded set of ids.
//
// A write whose outcome the client cannot know (a timeout, a broken connection, a 5xx) makes its document uncertain:
// it is left out of the comparisons and counted.

/// <summary>One recorded document: its indexed values as JSON literals, in the kind's field order, and its payload.</summary>
internal sealed record Recorded(string[] Values, int Payload);

internal sealed class Truth
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, Recorded>> _byBox = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _uncertain = new();
    private long _unknownInserts;

    private static string Key(string database, string box) => database + "/" + box;

    public ConcurrentDictionary<string, Recorded> Of(string database, string box) =>
        _byBox.GetOrAdd(Key(database, box), _ => new());

    public ConcurrentDictionary<string, byte> UncertainOf(string database, string box) =>
        _uncertain.GetOrAdd(Key(database, box), _ => new());

    public void Put(string database, string box, string id, Recorded recorded) =>
        Of(database, box)[id] = recorded;

    public void Remove(string database, string box, string id) =>
        Of(database, box).TryRemove(id, out _);

    public void Uncertain(string database, string box, string id)
    {
        Of(database, box).TryRemove(id, out _);
        UncertainOf(database, box)[id] = 0;
    }

    public void UnknownInsert() => Interlocked.Increment(ref _unknownInserts);

    public long UnknownInserts => Interlocked.Read(ref _unknownInserts);

    public long Documents => _byBox.Values.Sum(c => (long)c.Count);

    public long UncertainDocuments => _uncertain.Values.Sum(c => (long)c.Count);
}

/// <summary>What the checks found. A violation is a wrong answer; anything else is counted, not failed.</summary>
internal sealed class Findings
{
    public long QueriesChecked;
    public long QueryItemsChecked;
    public long QueryWrongItems;
    public long Readbacks;
    public long ReadbackWrong;

    public long DocumentsScanned;
    public long Missing;
    public long Extra;
    public long ExtraExplainedByUnknownInserts;
    public long Stale;
    public long IndexQueries;
    public long IndexIdsCompared;
    public long IndexMissing;
    public long IndexExtra;
    public long IndexDuplicates;

    public readonly ConcurrentQueue<string> Examples = new();

    public long Violations =>
        QueryWrongItems + ReadbackWrong + Missing + (Extra - ExtraExplainedByUnknownInserts) + Stale
        + IndexMissing + IndexExtra + IndexDuplicates;

    public void Example(string text)
    {
        if (Examples.Count < 25)
        {
            Examples.Enqueue(text);
        }
    }
}

internal static class Literal
{
    /// <summary>True when <paramref name="element"/> is the value the literal <paramref name="literal"/> wrote.</summary>
    public static bool Same(JsonElement element, string literal)
    {
        using var expected = JsonDocument.Parse(literal);
        var e = expected.RootElement;
        return (e.ValueKind, element.ValueKind) switch
        {
            (JsonValueKind.String, JsonValueKind.String) => e.GetString() == element.GetString(),
            (JsonValueKind.Number, JsonValueKind.Number) => e.GetDecimal() == element.GetDecimal(),
            (JsonValueKind.True, JsonValueKind.True) or (JsonValueKind.False, JsonValueKind.False) => true,
            _ => false,
        };
    }

    public static bool Matches(JsonElement document, string[] fieldNames, Recorded recorded, out string difference)
    {
        for (var i = 0; i < fieldNames.Length; i++)
        {
            if (!document.TryGetProperty(fieldNames[i], out var value) || !Same(value, recorded.Values[i]))
            {
                difference = $"{fieldNames[i]}: wrote {recorded.Values[i]}, read " +
                             (document.TryGetProperty(fieldNames[i], out var v) ? v.GetRawText() : "(absent)");
                return false;
            }
        }

        var payload = document.TryGetProperty("payload", out var p) ? p.GetString()?.Length ?? -1 : -1;
        if (payload != recorded.Payload)
        {
            difference = $"payload: wrote {recorded.Payload} chars, read {payload}";
            return false;
        }

        difference = null;
        return true;
    }
}

internal static partial class Program
{
    private static bool Verify;
    private static readonly Truth Record = new();
    private static readonly Findings Found = new();

    /// <summary>Checks one query answer in flight: every item has the predicate's value.</summary>
    private static async Task CheckAnswerAsync(HttpResponseMessage response, string field, string literal, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        Interlocked.Increment(ref Found.QueriesChecked);
        foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray())
        {
            Interlocked.Increment(ref Found.QueryItemsChecked);
            var document = item.GetProperty("document");
            if (!document.TryGetProperty(field, out var value) || !Literal.Same(value, literal))
            {
                Interlocked.Increment(ref Found.QueryWrongItems);
                Found.Example($"query {field}={literal} returned {item.GetProperty("id").GetString()} with " +
                              (document.TryGetProperty(field, out var v) ? v.GetRawText() : "(absent)"));
            }
        }
    }

    /// <summary>Reads a just-acknowledged write back by id.</summary>
    private static async Task ReadBackAsync(HttpClient http, string baseUrl, Kind kind, string id, Recorded recorded, CancellationToken ct)
    {
        using var r = await http.GetAsync($"{baseUrl}/v2/dbs/{kind.Database}/boxes/{kind.Box}/documents/{id}", ct);
        Interlocked.Increment(ref Found.Readbacks);
        if (!r.IsSuccessStatusCode)
        {
            Interlocked.Increment(ref Found.ReadbackWrong);
            Found.Example($"read-back {kind.Box}/{id}: HTTP {(int)r.StatusCode} after an acknowledged write");
            return;
        }

        using var doc = JsonDocument.Parse(await r.Content.ReadAsStreamAsync(ct));
        if (!Literal.Matches(doc.RootElement, kind.Fields.Select(f => f.Name).ToArray(), recorded, out var difference))
        {
            Interlocked.Increment(ref Found.ReadbackWrong);
            Found.Example($"read-back {kind.Box}/{id}: {difference}");
        }
    }

    /// <summary>After the run: every stow_box against the record, and every index against it.</summary>
    private static async Task VerifyAsync(HttpClient http, string baseUrl)
    {
        Console.WriteLine("verify : scanning every box and querying every index …");
        var rnd = new Random(4242);
        foreach (var kind in Kinds)
        {
            var truth = Record.Of(kind.Database, kind.Box);
            var uncertain = Record.UncertainOf(kind.Database, kind.Box);
            var names = kind.Fields.Select(f => f.Name).ToArray();
            var seen = new HashSet<string>();
            var strangers = new HashSet<string>();   // in the stow_box, and in no acknowledged write
            string after = null;
            while (true)
            {
                var url = $"{baseUrl}/v2/dbs/{kind.Database}/boxes/{kind.Box}/documents?take=1000" +
                          (after == null ? "" : "&after=" + Uri.EscapeDataString(after));
                using var r = await http.GetAsync(url);
                r.EnsureSuccessStatusCode();
                using var page = JsonDocument.Parse(await r.Content.ReadAsStreamAsync());
                var items = page.RootElement.GetProperty("items");
                if (items.GetArrayLength() == 0)
                {
                    break;
                }

                foreach (var item in items.EnumerateArray())
                {
                    var id = item.GetProperty("id").GetString();
                    after = id;
                    Found.DocumentsScanned++;
                    if (!seen.Add(id))
                    {
                        Found.IndexDuplicates++;
                        Found.Example($"scan of {kind.Box} returned {id} twice");
                        continue;
                    }

                    if (uncertain.ContainsKey(id))
                    {
                        continue;
                    }

                    if (!truth.TryGetValue(id, out var recorded))
                    {
                        strangers.Add(id);
                        Found.Extra++;
                        Found.Example($"{kind.Box}/{id} exists but no acknowledged write left it there");
                        continue;
                    }

                    if (!Literal.Matches(item.GetProperty("document"), names, recorded, out var difference))
                    {
                        Found.Stale++;
                        Found.Example($"{kind.Box}/{id} is stale: {difference}");
                    }
                }
            }

            foreach (var id in truth.Keys.Where(id => !seen.Contains(id)))
            {
                Found.Missing++;
                Found.Example($"{kind.Box}/{id} was acknowledged and is gone");
            }

            // A document an insert of unknown outcome left behind has an id the record never learnt. Once the scan has
            // counted it as explained by such an insert, the index check must not count it again for holding values the
            // record knows nothing of.
            var excluded = new ConcurrentDictionary<string, byte>(uncertain);
            if (strangers.Count <= Record.UnknownInserts)
            {
                foreach (var id in strangers)
                {
                    excluded[id] = 0;
                }
            }

            for (var f = 0; f < kind.Fields.Length; f++)
            {
                var byValue = truth
                    .GroupBy(kv => Normal(kv.Value.Values[f]))
                    .ToDictionary(g => g.Key, g => (Literal: g.First().Value.Values[f], Ids: g.Select(kv => kv.Key).ToHashSet()));
                var values = byValue.Keys.ToList();
                if (values.Count > 64)
                {
                    values = values.OrderBy(_ => rnd.Next()).Take(64).ToList();
                }

                foreach (var value in values)
                {
                    await CheckIndexAsync(http, baseUrl, kind, kind.Fields[f].Name, byValue[value].Literal, byValue[value].Ids, excluded);
                }
            }
        }

        Found.ExtraExplainedByUnknownInserts = Math.Min(Found.Extra, Record.UnknownInserts);
    }

    private static string Normal(string literal)
    {
        using var doc = JsonDocument.Parse(literal);
        var e = doc.RootElement;
        return e.ValueKind == JsonValueKind.Number ? "n:" + e.GetDecimal() : e.GetRawText();
    }

    private static async Task CheckIndexAsync(HttpClient http, string baseUrl, Kind kind, string field, string literal,
                                              HashSet<string> expected, ConcurrentDictionary<string, byte> uncertain)
    {
        var got = new HashSet<string>();
        string after = null;
        while (true)
        {
            var body = $$"""{"where":{"{{field}}":{{literal}}},"take":1000{{(after == null ? "" : $",\"after\":\"{after}\"")}}}""";
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var r = await http.PostAsync($"{baseUrl}/v2/dbs/{kind.Database}/boxes/{kind.Box}/_query", content);
            r.EnsureSuccessStatusCode();
            using var page = JsonDocument.Parse(await r.Content.ReadAsStreamAsync());
            Found.IndexQueries++;
            foreach (var item in page.RootElement.GetProperty("items").EnumerateArray())
            {
                var id = item.GetProperty("id").GetString();
                if (!got.Add(id))
                {
                    Found.IndexDuplicates++;
                    Found.Example($"{kind.Box} {field}={literal} returned {id} twice");
                }
            }

            var next = page.RootElement.TryGetProperty("continuationToken", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()
                : null;
            if (next == null)
            {
                break;
            }

            after = next;
        }

        got.ExceptWith(uncertain.Keys);
        Found.IndexIdsCompared += expected.Count;
        foreach (var id in expected.Where(id => !got.Contains(id)))
        {
            Found.IndexMissing++;
            Found.Example($"{kind.Box} {field}={literal} misses {id}");
        }

        foreach (var id in got.Where(id => !expected.Contains(id)))
        {
            Found.IndexExtra++;
            Found.Example($"{kind.Box} {field}={literal} returned {id}, which does not hold that value");
        }
    }

    private static string VerificationReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Correctness (--verify)");
        sb.AppendLine();
        sb.AppendLine($"**{(Found.Violations == 0 ? "No wrong answer." : $"{Found.Violations:N0} wrong answers.")}**");
        sb.AppendLine();
        sb.AppendLine("| check | compared | wrong |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine($"| query answers in flight (each item holds the predicate's value) | {Found.QueriesChecked:N0} queries, {Found.QueryItemsChecked:N0} items | {Found.QueryWrongItems:N0} |");
        sb.AppendLine($"| read-back of acknowledged writes (1 in 10) | {Found.Readbacks:N0} | {Found.ReadbackWrong:N0} |");
        sb.AppendLine($"| final scan against the record: missing | {Record.Documents:N0} recorded | {Found.Missing:N0} |");
        sb.AppendLine($"| final scan: stale (values differ from the last acknowledged write) | {Found.DocumentsScanned:N0} scanned | {Found.Stale:N0} |");
        sb.AppendLine($"| final scan: extra | | {Found.Extra:N0} ({Found.ExtraExplainedByUnknownInserts:N0} explained by inserts of unknown outcome) |");
        sb.AppendLine($"| index answers, exact id sets | {Found.IndexQueries:N0} pages, {Found.IndexIdsCompared:N0} ids | missing {Found.IndexMissing:N0}, extra {Found.IndexExtra:N0}, duplicated {Found.IndexDuplicates:N0} |");
        sb.AppendLine();
        sb.AppendLine($"Documents of unknown outcome, left out: {Record.UncertainDocuments:N0}; inserts of unknown outcome: {Record.UnknownInserts:N0}.");
        if (!Found.Examples.IsEmpty)
        {
            sb.AppendLine();
            sb.AppendLine("Examples:");
            sb.AppendLine();
            foreach (var example in Found.Examples)
            {
                sb.AppendLine($"- {example}");
            }
        }

        sb.AppendLine();
        return sb.ToString();
    }
}

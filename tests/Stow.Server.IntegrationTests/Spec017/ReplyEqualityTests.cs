using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Spec017;

/// <summary>
/// Spec 017 R6.4 (R3.3, R3.4): the replies of <c>_query</c> and <c>GET …/documents</c> are the same JSON values as
/// before documents were written as stored: the same fields, in the same order, with the same values, including the
/// fields that are <c>null</c> and a refusal's status and body.
///
/// <para>The files under <c>replies/</c> were captured from the server as it was before spec 017, by running this
/// test with <c>STOW017_CAPTURE=1</c>. Ids are supplied by the test, so every reply is the same on every run.</para>
///
/// <para>One difference is intended and allowed here: <c>revision</c> in a document-list item was the revision's
/// digits as a string, and is a number (R3.5).</para>
/// </summary>
public sealed class ReplyEqualityTests : IAsyncLifetime
{
    private const string Box = "replies";
    private static string Url => $"/v2/dbs/default/boxes/{Box}";
    private static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");
    private static string Id(int n) => $"01920000000070008000{n:x12}";

    private StowLocal _server = null!;
    private HttpClient _client = null!;

    // White space, escapes, non-ASCII text and exponents are here on purpose: the stored bytes are now sent as they
    // are, and the value a caller parses must not change.
    private static readonly string[] Documents =
    [
        """{"status":"paid","total":100,"name":"Zoë"}""",
        """{ "status" : "paid" , "total" : 200.50, "note" : null }""",
        """{"status":"paid","total":300,"text":"aé\"b\\c <&> +","tags":["x","y"]}""",
        """{"status":"shipped","total":400,"nested":{"a":{"b":[1,2,{"c":true}]}}}""",
        """{"status":"shipped","total":5e2}""",
        """{"status":"refunded","total":600,"emoji":"😀"}""",
    ];

    public static IEnumerable<object[]> Requests() =>
    [
        ["query_first_page",   "POST", "/_query", """{"take":3}"""],
        ["query_whole_box",    "POST", "/_query", """{"take":50}"""],
        ["query_filtered",     "POST", "/_query", """{"where":{"status":"paid"},"take":2}"""],
        ["query_projected",    "POST", "/_query", """{"where":{"status":"shipped"},"select":["total"],"take":10}"""],
        ["query_sorted",       "POST", "/_query", """{"sort":[{"total":"asc"}],"take":4}"""],
        ["query_wrong_direction", "POST", "/_query", """{"sort":[{"total":"desc"}],"take":4}"""],
        ["query_refused",      "POST", "/_query", """{"where":{"undeclared":1},"take":5}"""],
        ["list_first_page",    "GET",  "/documents?take=3", null],
        ["list_whole_box",     "GET",  "/documents?take=50", null],
        ["list_after",         "GET",  "/documents?take=2&after=" + Id(2), null],
    ];

    public async Task InitializeAsync()
    {
        _server = await StowLocal.StartAsync();
        _client = _server.CreateClient();
        (await _client.PostAsync("/v2/dbs/default/boxes", J($$"""{"name":"{{Box}}"}"""))).EnsureSuccessStatusCode();
        (await _client.PostAsync($"{Url}/indexes", J("""{"name":"ix_status","fields":[{"path":"status","type":"string"}]}"""))).EnsureSuccessStatusCode();
        (await _client.PostAsync($"{Url}/indexes", J("""{"name":"ix_total","fields":[{"path":"total","type":"number"}]}"""))).EnsureSuccessStatusCode();
        for (var i = 0; i < Documents.Length; i++)
        {
            (await _client.PutAsync($"{Url}/documents/{Id(i + 1)}", J(Documents[i]))).EnsureSuccessStatusCode();
        }
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_server is not null) await _server.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task The_reply_is_the_same_value_as_before(string name, string method, string path, string body)
    {
        using var response = method == "GET"
            ? await _client.GetAsync(Url + path)
            : await _client.PostAsync(Url + path, J(body));
        var reply = await response.Content.ReadAsStringAsync();
        var file = Path.Combine(RepliesDirectory(), name + ".json");

        if (Environment.GetEnvironmentVariable("STOW017_CAPTURE") == "1")
        {
            Directory.CreateDirectory(RepliesDirectory());
            await File.WriteAllTextAsync(file, $"{(int)response.StatusCode}\n{reply}");
            return;
        }

        var captured = await File.ReadAllTextAsync(file);
        var newline = captured.IndexOf('\n');
        ((int)response.StatusCode).Should().Be(int.Parse(captured[..newline]), $"'{name}' answers with the status it had");

        using var before = JsonDocument.Parse(captured[(newline + 1)..]);
        using var after = JsonDocument.Parse(reply);
        var difference = Difference(before.RootElement, after.RootElement, "$", listRevision: name.StartsWith("list_", StringComparison.Ordinal));
        difference.Should().BeNull($"'{name}' must be the same JSON value as before spec 017. Now: {reply}");
    }

    private static string RepliesDirectory([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "replies");

    /// <summary>The first difference between two JSON values, with object fields compared in order; null when equal.</summary>
    private static string Difference(JsonElement before, JsonElement after, string path, bool listRevision)
    {
        // R3.5: the document list's revision was a string of digits and is a number.
        if (listRevision && path.EndsWith("].revision", StringComparison.Ordinal)
            && before.ValueKind == JsonValueKind.String && after.ValueKind == JsonValueKind.Number)
        {
            return before.GetString() == after.GetRawText() ? null : $"{path}: {before.GetString()} became {after.GetRawText()}";
        }

        if (before.ValueKind != after.ValueKind)
        {
            return $"{path}: {before.ValueKind} became {after.ValueKind}";
        }

        switch (before.ValueKind)
        {
            case JsonValueKind.Object:
                var was = before.EnumerateObject().ToList();
                var now = after.EnumerateObject().ToList();
                if (!was.Select(p => p.Name).SequenceEqual(now.Select(p => p.Name)))
                {
                    return $"{path}: fields [{string.Join(",", was.Select(p => p.Name))}] became [{string.Join(",", now.Select(p => p.Name))}]";
                }

                for (var i = 0; i < was.Count; i++)
                {
                    if (Difference(was[i].Value, now[i].Value, $"{path}.{was[i].Name}", listRevision) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            case JsonValueKind.Array:
                if (before.GetArrayLength() != after.GetArrayLength())
                {
                    return $"{path}: {before.GetArrayLength()} items became {after.GetArrayLength()}";
                }

                for (var i = 0; i < before.GetArrayLength(); i++)
                {
                    if (Difference(before[i], after[i], $"{path}[{i}]", listRevision) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            case JsonValueKind.String:
                return before.GetString() == after.GetString() ? null : $"{path}: \"{before.GetString()}\" became \"{after.GetString()}\"";
            case JsonValueKind.Number:
                return before.GetDecimal() == after.GetDecimal() ? null : $"{path}: {before.GetRawText()} became {after.GetRawText()}";
            default:
                return null;
        }
    }
}

using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **The continuation token carries `lastId` and nothing else (V37).**
///
/// <para>This test exists because of how `asOf` survived its own removal. The field was dropped
/// from the response envelope and from each item, and the wire looked clean — but the paging token
/// was a separate base64 payload that still serialised
/// <c>{"lastId":"01a010db5108…","asOf":3}</c>. Nothing decoded it in review, so a field the design
/// had removed kept shipping inside an opaque blob.</para>
///
/// <para>An opaque token is exactly where a removed field hides: it is base64, so it does not show
/// up in a response diff, and no assertion looks inside it. So one does now.</para>
/// </summary>
public sealed class PagingTokenTests
{
    private const string Coll = "paged";
    private static string Url => $"/v2/dbs/default/boxes/{Coll}";
    private static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");

    private static async Task<HttpClient> SeedAsync(StowLocal server, int count)
    {
        var client = server.CreateClient();

        (await client.PostAsync("/v2/dbs/default/boxes",
            J($$"""{"name":"{{Coll}}"}"""))).StatusCode.Should().Be(HttpStatusCode.Created);

        (await client.PostAsync($"{Url}/indexes",
            J("""{"name":"ix_s","fields":[{"path":"s","type":"string"}]}"""))).StatusCode.Should().Be(HttpStatusCode.Created);

        for (int i = 0; i < count; i++)
        {
            (await client.PostAsync($"{Url}/documents", J("""{"s":"a"}""")))
                .StatusCode.Should().Be(HttpStatusCode.Created);
        }

        return client;
    }

    [Fact]
    public async Task Continuation_token_contains_only_lastId()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server, 6);

        var body = await (await client.PostAsync($"{Url}/_query",
            J("""{"where":{"s":"a"},"take":3}"""))).Content.ReadAsStringAsync();

        using var doc = JsonDocument.Parse(body);
        var token = doc.RootElement.GetProperty("continuationToken").GetString();
        token.Should().NotBeNullOrEmpty("six documents taken three at a time must page");

        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(token!));
        using var payload = JsonDocument.Parse(decoded);

        var properties = payload.RootElement.EnumerateObject();
        var names = new System.Collections.Generic.List<string>();
        foreach (var p in properties) names.Add(p.Name);

        names.Should().BeEquivalentTo(["lastId"],
            $"the token must carry the id and nothing else (V37). Decoded: {decoded}");
    }

    [Fact]
    public async Task No_response_field_named_asOf_or_hasDrift_anywhere()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server, 3);

        var write = await (await client.PostAsync($"{Url}/documents", J("""{"s":"b"}"""))).Content.ReadAsStringAsync();
        var query = await (await client.PostAsync($"{Url}/_query", J("""{"where":{"s":"a"},"take":2}"""))).Content.ReadAsStringAsync();

        foreach (var (name, payload) in new[] { ("write receipt", write), ("query response", query) })
        {
            payload.Should().NotContain("asOf", $"V37 removed asOf from the {name}");
            payload.Should().NotContain("hasDrift", $"V37 removed hasDrift from the {name}");
        }
    }

    /// <summary>
    /// Paging must still resume correctly — the point of V37 was that the id is a *better* key,
    /// not merely a smaller one. Ids are unique and immutable, so no page can skip or repeat.
    /// </summary>
    [Fact]
    public async Task Paging_by_id_returns_every_document_exactly_once()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server, 7);

        var seen = new System.Collections.Generic.HashSet<string>();
        string? after = null;

        for (int page = 0; page < 10; page++)
        {
            var q = after is null
                ? """{"where":{"s":"a"},"take":3}"""
                : $$"""{"where":{"s":"a"},"take":3,"after":"{{after}}"}""";

            using var doc = JsonDocument.Parse(
                await (await client.PostAsync($"{Url}/_query", J(q))).Content.ReadAsStringAsync());

            var items = doc.RootElement.GetProperty("items");
            if (items.GetArrayLength() == 0) break;

            foreach (var item in items.EnumerateArray())
            {
                var id = item.GetProperty("id").GetString()!;
                seen.Add(id).Should().BeTrue($"'{id}' was returned twice — keyset paging must not repeat");
                after = id;
            }
        }

        seen.Count.Should().Be(7, "every seeded document must appear exactly once across all pages");
    }
}

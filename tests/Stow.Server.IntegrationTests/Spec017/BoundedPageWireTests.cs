using Stow.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Spec017;

/// <summary>
/// Spec 017 over the wire, against a server started with a small <c>Query:MaxPageBytes</c>: a document larger than
/// the budget (R6.2), the last page (R6.3), the published limit (R1.5), the refused setting (R1.1) and the export
/// that reads every page (R4.3).
/// </summary>
public sealed class BoundedPageWireTests
{
    private const string Box = "bounded";
    private const int Mebibyte = 1024 * 1024;
    private static string Url => $"/v2/dbs/default/boxes/{Box}";
    private static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");
    private static string Id(int n) => $"01920000000070008000{n:x12}";

    private static async Task<HttpClient> SeedAsync(StowLocal server, IEnumerable<string> bodies)
    {
        var client = server.CreateClient();
        (await client.PostAsync("/v2/dbs/default/boxes", J($$"""{"name":"{{Box}}"}"""))).EnsureSuccessStatusCode();
        var n = 0;
        foreach (var body in bodies)
        {
            (await client.PutAsync($"{Url}/documents/{Id(++n)}", J(body))).EnsureSuccessStatusCode();
        }

        return client;
    }

    /// <summary>The ids of every page, read to the end through <c>_query</c> or through the document list.</summary>
    private static async Task<List<List<string>>> PagesAsync(HttpClient client, bool query, int take)
    {
        var pages = new List<List<string>>();
        string after = null;
        while (true)
        {
            using var response = query
                ? await client.PostAsync($"{Url}/_query", J(after is null ? $$"""{"take":{{take}}}""" : $$"""{"take":{{take}},"after":"{{after}}"}"""))
                : await client.GetAsync($"{Url}/documents?take={take}" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after)));
            response.EnsureSuccessStatusCode();
            using var reply = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            pages.Add(reply.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).ToList());

            var hasNext = reply.RootElement.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String;
            if (query)
            {
                reply.RootElement.GetProperty("hasMore").GetBoolean().Should().Be(hasNext, "hasMore and next say the same thing");
                reply.RootElement.GetProperty("continuationToken").ValueKind.Should().Be(next.ValueKind, "continuationToken and next are one token");
            }

            if (!hasNext)
            {
                return pages;
            }

            after = next.GetString();
            pages.Count.Should().BeLessThan(1000, "paging must end");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_document_larger_than_the_budget_arrives_alone_and_its_neighbours_in_order(bool query)
    {
        await using var server = await StowLocal.StartAsync(new StowLocalOptions { Query = new QueryOptions { MaxPageBytes = Mebibyte } });
        var small = """{"kind":"small"}""";
        var large = "{\"kind\":\"large\",\"pad\":\"" + new string('L', Mebibyte + Mebibyte / 2) + "\"}";
        using var client = await SeedAsync(server, [small, small, large, small, small]);

        var pages = await PagesAsync(client, query, take: 10);

        pages.Should().BeEquivalentTo(
            new[] { new[] { Id(1), Id(2) }, new[] { Id(3) }, new[] { Id(4), Id(5) } },
            o => o.WithStrictOrdering(),
            "the 1.5 MiB document does not fit a 1 MiB page beside anything, so it is sent alone, and nothing is lost or repeated around it");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_full_page_that_ends_the_result_has_no_continuation(bool query)
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server, Enumerable.Range(0, 50).Select(i => $$"""{"n":{{i}}}"""));

        var pages = await PagesAsync(client, query, take: 50);

        pages.Should().HaveCount(1, "50 documents read 50 at a time are one page, and nothing follows it");
        pages[0].Should().Equal(Enumerable.Range(1, 50).Select(Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_document_past_a_full_page_is_a_second_page(bool query)
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server, Enumerable.Range(0, 51).Select(i => $$"""{"n":{{i}}}"""));

        var pages = await PagesAsync(client, query, take: 50);

        pages.Select(p => p.Count).Should().Equal([50, 1], "the 51st document is the second page, and nothing follows that");
        pages.SelectMany(p => p).Should().Equal(Enumerable.Range(1, 51).Select(Id));
    }

    [Fact]
    public async Task Capabilities_publish_the_page_byte_bound()
    {
        await using var server = await StowLocal.StartAsync(new StowLocalOptions { Query = new QueryOptions { MaxPageBytes = 123_456 } });
        using var client = server.CreateClient();

        using var reply = JsonDocument.Parse(await client.GetStringAsync("/v2/_capabilities"));

        reply.RootElement.GetProperty("query").GetProperty("maxPageBytes").GetInt32().Should().Be(123_456);
    }

    [Fact]
    public void The_default_page_byte_bound_is_ten_mebibytes()
    {
        new QueryOptions().MaxPageBytes.Should().Be(10 * Mebibyte);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task A_page_byte_bound_below_one_is_refused_at_start(int value)
    {
        var start = () => StowLocal.StartAsync(new StowLocalOptions { Query = new QueryOptions { MaxPageBytes = value } });

        (await start.Should().ThrowAsync<ConfigurationValidationException>()).WithMessage("*Query:MaxPageBytes*");
    }

    [Fact]
    public async Task An_export_holds_every_document_of_a_box_larger_than_one_page()
    {
        // 2,500 documents: more than the export's page of 1,000, and a byte budget that cuts pages earlier still.
        await using var server = await StowLocal.StartAsync(new StowLocalOptions { Query = new QueryOptions { MaxPageBytes = 20_000 } });
        using var client = server.CreateClient();
        (await client.PostAsync("/v2/dbs/default/boxes", J($$"""{"name":"{{Box}}"}"""))).EnsureSuccessStatusCode();
        const int count = 2500;
        for (var start = 0; start < count; start += 500)
        {
            var save = string.Join(",", Enumerable.Range(start + 1, 500).Select(n => $$"""{"id":"{{Id(n)}}","n":{{n}}}"""));
            (await client.PostAsync($"{Url}/documents/_batch", J($$"""{"save":[{{save}}]}"""))).EnsureSuccessStatusCode();
        }

        using var response = await client.GetAsync("/v2/dbs/default/_export");
        response.EnsureSuccessStatusCode();
        using var archive = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        using var entry = archive.GetEntry($"boxes/{Box}.json")!.Open();
        using var exported = await JsonDocument.ParseAsync(entry);

        exported.RootElement.GetProperty("name").GetString().Should().Be(Box);
        exported.RootElement.GetProperty("documents").EnumerateArray().Select(d => d.GetProperty("n").GetInt32())
            .Should().Equal(Enumerable.Range(1, count), "the export reads page after page to the end of the stow_box");
    }
}

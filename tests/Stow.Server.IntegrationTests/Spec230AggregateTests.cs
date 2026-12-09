using Stow.Hosting;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 230 over HTTP, on the engine under test (<c>STOW_ENGINE</c>): algebra.md § 7 worked by hand on five documents,
/// every refusal with its code and remedy, the limits, and what <c>_capabilities</c> and <c>_queryable</c> publish.
/// </summary>
public sealed class Spec230AggregateTests : IAsyncLifetime
{
    private const string Coll = "/v2/dbs/default/boxes/orders";

    private static readonly string[] Documents =
    [
        """{"site":1,"status":"paid","nick":"Ärla","total":20,"tags":["a","b","a"],"at":"2026-01-02T00:00:00Z"}""",
        """{"site":1,"status":"paid","nick":"ÄRLA","total":20.0,"tags":["b"]}""",
        """{"site":2,"status":null,"nick":"bo","total":5,"tags":[]}""",
        """{"site":2,"nick":"Bo","total":-1.5,"at":"2025-12-31T23:00:00Z"}""",
        """{"site":1,"status":"open","tags":["c"]}""",
    ];

    private StowLocal _stow = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _stow = await StowLocal.StartAsync();
        _client = _stow.CreateClient();
        await SetUpAsync(_client);
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_stow is not null) await _stow.DisposeAsync();
    }

    private static StringContent Json(string s) => new(s, Encoding.UTF8, "application/json");

    private static async Task SetUpAsync(HttpClient client)
    {
        (await client.PostAsync("/v2/dbs/default/boxes", Json("""{"name":"orders"}"""))).IsSuccessStatusCode.Should().BeTrue();
        string[] indexes =
        [
            """{"name":"ix_status","kind":"range","fields":[{"path":"status","type":"string"}]}""",
            """{"name":"ix_nick","ignoreCase":true,"fields":[{"path":"nick","type":"string"}]}""",
            """{"name":"ix_total","kind":"range","fields":[{"path":"total","type":"number"}]}""",
            """{"name":"ix_tags","fields":[{"path":"tags","type":"string","isArray":true}]}""",
            """{"name":"ix_at","kind":"range","fields":[{"path":"at","type":"timestamp"}]}""",
            """{"name":"ix_site_status","fields":[{"path":"site","type":"number"},{"path":"status","type":"string"}]}""",
        ];
        foreach (var index in indexes)
        {
            var response = await client.PostAsync($"{Coll}/indexes", Json(index));
            response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        }

        foreach (var document in Documents)
        {
            var response = await client.PostAsync($"{Coll}/documents", Json(document));
            response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        }
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> AggregateAsync(string body, HttpClient client = null)
    {
        var response = await (client ?? _client).PostAsync($"{Coll}/_aggregate", Json(body));
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        return (response.StatusCode, doc.RootElement.Clone());
    }

    private async Task<string> GroupsAsync(string body)
    {
        var (status, json) = await AggregateAsync(body);
        status.Should().Be(HttpStatusCode.OK, json.GetRawText());
        json.GetProperty("aggregate").GetString().Should().Be("groupBy");
        return string.Join(" ", json.GetProperty("groups").EnumerateArray()
            .Select(g => Key(g.GetProperty("key")) + ":" + g.GetProperty("count").GetInt64()));
    }

    /// <summary>A key as text: strings decoded (the writer may escape non-ASCII), everything else as written.</summary>
    private static string Key(JsonElement key) =>
        key.ValueKind == JsonValueKind.String ? "\"" + key.GetString() + "\"" : key.GetRawText();

    [Fact]
    public async Task Missing_and_null_are_one_null_group_first() =>
        (await GroupsAsync("""{"groupBy":"status"}""")).Should().Be("""null:2 "open":1 "paid":2""");

    [Fact]
    public async Task An_array_counts_each_distinct_element_once_and_empty_has_no_value() =>
        (await GroupsAsync("""{"groupBy":"tags"}""")).Should().Be("""null:2 "a":1 "b":2 "c":1""");

    [Fact]
    public async Task Ignore_case_keys_are_folded() =>
        (await GroupsAsync("""{"groupBy":"nick"}""")).Should().Be("""null:1 "bo":2 "ärla":2""");

    [Fact]
    public async Task Equal_numbers_are_one_key_written_in_their_shortest_form() =>
        (await GroupsAsync("""{"groupBy":"total"}""")).Should().Be("null:1 -1.5:1 5:1 20:2");

    [Fact]
    public async Task Equality_on_the_fields_before_the_aggregate_field_filters_it()
    {
        (await GroupsAsync("""{"where":{"site":1},"groupBy":"status"}""")).Should().Be("""
            "open":1 "paid":2
            """.Trim());
        (await GroupsAsync("""{"where":{"site":2},"groupBy":"status"}""")).Should().Be("null:2");
    }

    [Fact]
    public async Task A_predicate_on_the_aggregate_field_restricts_it() =>
        (await GroupsAsync("""{"where":{"status":{"prefix":"p"}},"groupBy":"status"}""")).Should().Be("\"paid\":2");

    [Fact]
    public async Task Distinct_is_the_keys()
    {
        var (status, json) = await AggregateAsync("""{"distinct":"status"}""");
        status.Should().Be(HttpStatusCode.OK, json.GetRawText());
        json.GetProperty("values").GetRawText().Should().Be("""[null,"open","paid"]""");
    }

    [Theory]
    [InlineData("""{"min":"total"}""", "-1.5")]
    [InlineData("""{"max":"total"}""", "20")]
    [InlineData("""{"min":"at"}""", "\"2025-12-31T23:00:00.0000000Z\"")]
    [InlineData("""{"max":"tags"}""", "\"c\"")]
    [InlineData("""{"where":{"site":2},"min":"status"}""", "null")]
    public async Task Min_and_max_ignore_no_value(string body, string expected)
    {
        var (status, json) = await AggregateAsync(body);
        status.Should().Be(HttpStatusCode.OK, json.GetRawText());
        json.GetProperty("value").GetRawText().Should().Be(expected);
    }

    [Theory]
    [InlineData("""{"where":{"nick":"bo"},"groupBy":"status"}""", "(nick, status)")]
    [InlineData("""{"groupBy":"colour"}""", "Declare an index on 'colour'")]
    [InlineData("""{"where":{"tags":{"contains":"a"}},"groupBy":"tags"}""", "is an array")]
    public async Task What_no_single_index_serves_is_refused_naming_the_index(string body, string remedy)
    {
        var (status, json) = await AggregateAsync(body);
        status.Should().Be(HttpStatusCode.UnprocessableEntity, json.GetRawText());
        json.GetProperty("code").GetString().Should().Be("index_required");
        json.GetProperty("remedy").GetString().Should().Contain(remedy);
    }

    [Theory]
    [InlineData("""{"groupBy":"status","distinct":"status"}""", "distinct")]
    [InlineData("""{"groupBy":"status","take":5}""", "take")]
    [InlineData("""{"where":{"site":1}}""", "$")]
    [InlineData("""{"groupBy":7}""", "groupBy")]
    public async Task A_malformed_body_is_400_naming_the_key(string body, string field)
    {
        var (status, json) = await AggregateAsync(body);
        status.Should().Be(HttpStatusCode.BadRequest, json.GetRawText());
        json.GetProperty("code").GetString().Should().Be("invalid_parameter");
        json.GetProperty("field").GetString().Should().Be(field);
    }

    [Fact]
    public async Task Crossing_a_limit_is_refused_as_broad_never_answered_partially()
    {
        await using var narrow = await StowLocal.StartAsync(new StowLocalOptions
        {
            Aggregates = new AggregateOptions { MaxGroups = 2, MaxEntries = 4 },
        });
        using var client = narrow.CreateClient();
        await SetUpAsync(client);

        var (groups, groupsBody) = await AggregateAsync("""{"groupBy":"status"}""", client);
        groups.Should().Be(HttpStatusCode.UnprocessableEntity, groupsBody.GetRawText());
        groupsBody.GetProperty("code").GetString().Should().Be("broad_aggregate");
        groupsBody.TryGetProperty("groups", out _).Should().BeFalse();

        var (entries, entriesBody) = await AggregateAsync("""{"groupBy":"tags"}""", client);
        entries.Should().Be(HttpStatusCode.UnprocessableEntity, entriesBody.GetRawText());
        entriesBody.GetProperty("code").GetString().Should().Be("broad_aggregate");

        var (fits, _) = await AggregateAsync("""{"where":{"site":2},"groupBy":"status"}""", client);
        fits.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Capabilities_and_queryable_publish_the_aggregate_surface()
    {
        using var capabilities = JsonDocument.Parse(await _client.GetStringAsync("/v2/_capabilities"));
        var aggregates = capabilities.RootElement.GetProperty("aggregates");
        aggregates.GetProperty("operations").GetRawText().Should().Be("""["groupBy","distinct","min","max"]""");
        aggregates.GetProperty("maxGroups").GetInt32().Should().BePositive();
        capabilities.RootElement.GetProperty("unsupportedFeatures").EnumerateArray()
            .Select(f => f.GetString()).Should().NotContain("aggregates");

        using var queryable = JsonDocument.Parse(await _client.GetStringAsync($"{Coll}/_queryable"));
        var status = queryable.RootElement.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("path").GetString() == "status");
        status.GetProperty("supportedAggregates").GetRawText().Should().Contain("groupBy");
        var compound = queryable.RootElement.GetProperty("indexes").EnumerateArray().Single(i => i.GetProperty("name").GetString() == "ix_site_status");
        compound.GetProperty("aggregatePrefixes").EnumerateArray()
            .Should().Contain(p => p.GetProperty("field").GetString() == "status"
                                   && p.GetProperty("equalityOn").GetRawText() == """["site"]""");
    }

    [Fact]
    public async Task The_unfiltered_count_refusal_speaks_StowDB_on_every_engine()
    {
        var response = await _client.PostAsync($"{Coll}/_count", Json("{}"));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        body.Should().NotContain("COUNT(*)");
    }
}

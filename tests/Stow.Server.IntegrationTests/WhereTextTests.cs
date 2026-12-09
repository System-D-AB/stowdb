#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Client.Http;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 015 R6.3, R6.5: integration parity between text <c>where</c> and its JSON twin across <c>_query</c>,
/// <c>_count</c>, <c>_explain</c>, and <c>_aggregate</c>, plus HTTP error envelope positions, <c>StowClient</c> DTOs,
/// and hostile input bounds.
/// </summary>
public sealed class WhereTextTests
{
    private const string Db = "default";
    private const string BoxName = "orders";

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Http)> SeedOrdersAsync()
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync(Db);
        await db.CreateBoxAsync(BoxName);

        var http = stow.CreateClient();

        // Declare equality, compound, range, dotted, and array indexes on the stow_box.
        var indexes = new[]
        {
            """{"name":"by_status_tier","kind":"equality","fields":[{"path":"status","type":"string"},{"path":"tier","type":"string"}]}""",
            """{"name":"by_tier","kind":"equality","fields":[{"path":"tier","type":"string"}]}""",
            """{"name":"by_total","kind":"range","fields":[{"path":"total","type":"number"}]}""",
            """{"name":"by_active","kind":"equality","fields":[{"path":"active","type":"boolean"}]}""",
            """{"name":"by_email","kind":"equality","fields":[{"path":"customer.email","type":"string"}]}""",
            """{"name":"by_tags","kind":"equality","fields":[{"path":"tags[]","type":"string","isArray":true}]}"""
        };

        foreach (var ix in indexes)
        {
            var resp = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/indexes", Json(ix));
            resp.StatusCode.Should().Be(HttpStatusCode.Created, await resp.Content.ReadAsStringAsync());
        }

        // Seed documents into the stow_box (varying status, tier, total, tags[], and customer.email presence).
        var batch = """
        {
            "save": [
                {"status":"paid","tier":"gold","total":250,"active":true,"customer":{"email":"alice@example.com"},"tags":["vip","fast"]},
                {"status":"paid","tier":"silver","total":1200,"active":true,"customer":{"email":"bob@example.com"},"tags":["sale"]},
                {"status":"paid","tier":"bronze","total":80,"active":false,"tags":["sale","urgent"]},
                {"status":"paid","tier":"gold","total":499.5,"active":true,"customer":{"email":"cara@example.com"},"tags":["vip"]},
                {"status":"pending","tier":"gold","total":1500,"active":true,"customer":{"email":"dan@example.com"},"tags":["urgent"]},
                {"status":"shipped","tier":"bronze","total":300,"active":false,"tags":["standard"]}
            ]
        }
        """;

        var writeResp = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/documents/_batch", Json(batch));
        writeResp.StatusCode.Should().Be(HttpStatusCode.OK, await writeResp.Content.ReadAsStringAsync());

        return (stow, http);
    }

    private static List<string> ExtractIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(e => e.GetProperty("id").GetString()!)
            .ToList();
    }

    [Theory]
    [InlineData(
        "status eq paid and (tier eq gold or total gte 1000)",
        """{"all":[{"status":"paid"},{"any":[{"tier":"gold"},{"total":{"gte":1000}}]}]}""")]
    [InlineData(
        "total gte 100 and total lt 500",
        """{"total":{"gte":100,"lt":500}}""")]
    [InlineData(
        "status in [paid, shipped] and active eq true",
        """{"all":[{"status":{"in":["paid","shipped"]}},{"active":true}]}""")]
    [InlineData(
        "customer.email exists false",
        """{"customer.email":{"exists":false}}""")]
    [InlineData(
        "tags[] contains urgent",
        """{"tags[]":{"contains":"urgent"}}""")]
    public async Task TextWhere_MatchesJsonTwin_AcrossQueryCountExplainAndPaging(string textWhere, string jsonWhere)
    {
        var (stow, http) = await SeedOrdersAsync();
        await using var _ = stow;
        using var __ = http;

        var textQueryBody = $$"""{"where":{{JsonSerializer.Serialize(textWhere)}},"take":2}""";
        var jsonQueryBody = $$"""{"where":{{jsonWhere}},"take":2}""";

        // 1. Page 1 of _query
        var tq1 = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_query", Json(textQueryBody));
        var jq1 = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_query", Json(jsonQueryBody));
        tq1.StatusCode.Should().Be(HttpStatusCode.OK, await tq1.Content.ReadAsStringAsync());
        jq1.StatusCode.Should().Be(HttpStatusCode.OK, await jq1.Content.ReadAsStringAsync());

        var tq1Str = await tq1.Content.ReadAsStringAsync();
        var jq1Str = await jq1.Content.ReadAsStringAsync();
        ExtractIds(tq1Str).Should().Equal(ExtractIds(jq1Str));

        using var tq1Doc = JsonDocument.Parse(tq1Str);
        using var jq1Doc = JsonDocument.Parse(jq1Str);
        var tNext = tq1Doc.RootElement.TryGetProperty("next", out var tn) && tn.ValueKind == JsonValueKind.String ? tn.GetString() : null;
        var jNext = jq1Doc.RootElement.TryGetProperty("next", out var jn) && jn.ValueKind == JsonValueKind.String ? jn.GetString() : null;
        tNext.Should().Be(jNext);

        if (tNext is not null)
        {
            var textPage2 = $$"""{"where":{{JsonSerializer.Serialize(textWhere)}},"take":2,"after":{{JsonSerializer.Serialize(tNext)}}}""";
            var jsonPage2 = $$"""{"where":{{jsonWhere}},"take":2,"after":{{JsonSerializer.Serialize(jNext)}}}""";
            var tq2 = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_query", Json(textPage2));
            var jq2 = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_query", Json(jsonPage2));
            tq2.StatusCode.Should().Be(HttpStatusCode.OK);
            jq2.StatusCode.Should().Be(HttpStatusCode.OK);
            ExtractIds(await tq2.Content.ReadAsStringAsync()).Should().Equal(ExtractIds(await jq2.Content.ReadAsStringAsync()));
        }

        // 2. _count
        var tc = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_count", Json($$"""{"where":{{JsonSerializer.Serialize(textWhere)}}}"""));
        var jc = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_count", Json($$"""{"where":{{jsonWhere}}}"""));
        tc.StatusCode.Should().Be(HttpStatusCode.OK);
        jc.StatusCode.Should().Be(HttpStatusCode.OK);
        using var tcDoc = JsonDocument.Parse(await tc.Content.ReadAsStringAsync());
        using var jcDoc = JsonDocument.Parse(await jc.Content.ReadAsStringAsync());
        tcDoc.RootElement.GetProperty("count").GetInt64().Should().Be(jcDoc.RootElement.GetProperty("count").GetInt64());
        tcDoc.RootElement.GetProperty("relation").GetString().Should().Be(jcDoc.RootElement.GetProperty("relation").GetString());

        // 3. _explain (including canonical 'query')
        var te = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_explain", Json(textQueryBody));
        var je = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_explain", Json(jsonQueryBody));
        te.StatusCode.Should().Be(HttpStatusCode.OK);
        je.StatusCode.Should().Be(HttpStatusCode.OK);
        using var teDoc = JsonDocument.Parse(await te.Content.ReadAsStringAsync());
        using var jeDoc = JsonDocument.Parse(await je.Content.ReadAsStringAsync());
        teDoc.RootElement.GetProperty("index").GetString().Should().Be(jeDoc.RootElement.GetProperty("index").GetString());
        teDoc.RootElement.GetProperty("strategy").GetString().Should().Be(jeDoc.RootElement.GetProperty("strategy").GetString());
        teDoc.RootElement.GetProperty("plan").GetString().Should().Be(jeDoc.RootElement.GetProperty("plan").GetString());
        teDoc.RootElement.GetProperty("query").GetRawText().Should().Be(jeDoc.RootElement.GetProperty("query").GetRawText());
    }

    [Fact]
    public async Task TextWhere_MatchesJsonTwin_OnAggregate()
    {
        var (stow, http) = await SeedOrdersAsync();
        await using var _ = stow;
        using var __ = http;

        var ta = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_aggregate", Json("""{"where":"status eq paid","groupBy":"tier"}"""));
        var ja = await http.PostAsync($"/v2/dbs/{Db}/boxes/{BoxName}/_aggregate", Json("""{"where":{"status":"paid"},"groupBy":"tier"}"""));

        ta.StatusCode.Should().Be(HttpStatusCode.OK, await ta.Content.ReadAsStringAsync());
        ja.StatusCode.Should().Be(HttpStatusCode.OK, await ja.Content.ReadAsStringAsync());
        (await ta.Content.ReadAsStringAsync()).Should().Be(await ja.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TextRefusal_AndClientDtos_ExposePositionTokenQueryAndWhereText()
    {
        var (stow, http) = await SeedOrdersAsync();
        await using var _ = stow;
        using var __ = http;

        using var sdk = new StowClient(new StowClientOptions
        {
            BaseUrl = stow.ApiUri.ToString(),
            AuthToken = stow.AdminToken
        });

        // 1. Capabilities via StowClient
        var caps = await sdk.Admin.GetCapabilitiesAsync();
        caps.IsSuccess.Should().BeTrue();
        caps.Value!.Query.Should().NotBeNull();
        caps.Value.Query!.WhereText.Should().BeTrue();

        // 2. _explain via StowClient
        var explain = await sdk.Transport.SendAsync<QueryExplainResult>(
            HttpMethod.Post,
            $"/v2/dbs/{Db}/boxes/{BoxName}/_explain",
            StowRequestKind.Read,
            body: new { where = "status eq paid", take = 15 });
        explain.IsSuccess.Should().BeTrue();
        explain.Value!.Query.Should().NotBeNull();
        explain.Value.Query!.Value.GetProperty("where").GetProperty("status").GetString().Should().Be("paid");
        explain.Value.Query!.Value.GetProperty("take").GetInt32().Should().Be(15);

        // 3. Syntax refusal through StowClient -> Position & Token populated
        var badSyntax = await sdk.Transport.SendAsync<JsonElement>(
            HttpMethod.Post,
            $"/v2/dbs/{Db}/boxes/{BoxName}/_query",
            StowRequestKind.Read,
            body: new { where = "status eq paid and tier eq gold or total gt 10" });
        badSyntax.IsSuccess.Should().BeFalse();
        badSyntax.Error.Should().NotBeNull();
        badSyntax.Error!.StatusCode.Should().Be(400);
        badSyntax.Error.Code.Should().Be("invalid_parameter");
        badSyntax.Error.Field.Should().Be("where");
        badSyntax.Error.Position.Should().Be(32);
        badSyntax.Error.Token.Should().Be("or");

        // 4. Unindexed field refusal on text 'where' -> 422 index_required (remedy from engine, no syntax position)
        var unindexed = await http.PostAsync(
            $"/v2/dbs/{Db}/boxes/{BoxName}/_query",
            Json("""{"where":"unindexed eq 1"}"""));
        unindexed.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var unindexedDoc = JsonDocument.Parse(await unindexed.Content.ReadAsStringAsync());
        unindexedDoc.RootElement.GetProperty("code").GetString().Should().Be("index_required");
        unindexedDoc.RootElement.GetProperty("remedy").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task HostileTextWhere_EchoesAtMost80CharactersAndNoInternals()
    {
        var (stow, http) = await SeedOrdersAsync();
        await using var _ = stow;
        using var __ = http;

        var payload = "status \"</script><script>alert(1)</script>{" + new string('x', 10_000) + "} paid";
        var resp = await http.PostAsync(
            $"/v2/dbs/{Db}/boxes/{BoxName}/_query",
            Json($$"""{"where":{{JsonSerializer.Serialize(payload)}}}"""));

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        root.GetProperty("code").GetString().Should().Be("invalid_parameter");
        root.GetProperty("field").GetString().Should().Be("where");
        root.GetProperty("position").GetInt32().Should().Be(7);

        var echoedToken = root.GetProperty("token").GetString()!;
        echoedToken.Length.Should().Be(80);
        root.GetProperty("message").GetString()!.Length.Should().BeLessThan(200);
        body.Length.Should().BeLessThan(512);
        body.Should().NotContain("Exception").And.NotContain("WhereText");
    }
}

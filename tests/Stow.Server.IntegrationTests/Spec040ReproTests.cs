using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 040 — Group 0 reproductions of query parser defects identified in requirements § 1.
///
/// <para>Under the current (unfixed) build, these tests fail, exposing wrong answers delivered as 200,
/// misreported refusals, and 500s. In Group F, these tests are turned green once the parser and planner
/// changes land.</para>
/// </summary>
public sealed class Spec040ReproTests : IAsyncLifetime
{
    private StowLocal _stow = null!;
    private HttpClient _client = null!;
    private string _coll = null!;
    private static int _seq;

    public async Task InitializeAsync()
    {
        _stow = await StowLocal.StartAsync();
        _client = _stow.CreateClient();

        _coll = $"repro{Interlocked.Increment(ref _seq)}";
        var response = await _client.PostAsync("/v2/dbs/default/boxes", Json($$"""{"name":"{{_coll}}"}"""));
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

        // Declare indexes on status and tier
        var ix1 = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/indexes",
            Json("""{"name":"ix_status","fields":[{"path":"status","type":"string"}]}"""));
        ix1.IsSuccessStatusCode.Should().BeTrue(await ix1.Content.ReadAsStringAsync());

        var ix2 = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/indexes",
            Json("""{"name":"ix_tier","fields":[{"path":"tier","type":"string"}]}"""));
        ix2.IsSuccessStatusCode.Should().BeTrue(await ix2.Content.ReadAsStringAsync());

        // Seed twelve documents:
        // status: paid ×6, shipped ×4, pending ×2
        // tier: gold ×6, free ×6
        // paid+gold: 3, paid+free: 3, shipped+gold: 2, shipped+free: 2, pending+gold: 1, pending+free: 1
        for (var i = 0; i < 3; i++) await WriteDocAsync("paid", "gold");
        for (var i = 0; i < 3; i++) await WriteDocAsync("paid", "free");
        for (var i = 0; i < 2; i++) await WriteDocAsync("shipped", "gold");
        for (var i = 0; i < 2; i++) await WriteDocAsync("shipped", "free");
        for (var i = 0; i < 1; i++) await WriteDocAsync("pending", "gold");
        for (var i = 0; i < 1; i++) await WriteDocAsync("pending", "free");
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_stow is not null) await _stow.DisposeAsync();
    }

    private static StringContent Json(string s) => new(s, Encoding.UTF8, "application/json");

    private async Task WriteDocAsync(string status, string tier)
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/documents",
            Json($$"""{"status":"{{status}}","tier":"{{tier}}"}"""));
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private static async Task<(string Code, string Field, string Message, string Remedy, string Body)> ErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        string? Get(string p) => doc.RootElement.TryGetProperty(p, out var e) ? e.GetString() : null;
        return (Get("code") ?? "", Get("field") ?? "", Get("message") ?? "", Get("remedy") ?? "", body);
    }

    // =============================================================================================
    // Row 1: Several fields in shorthand where must evaluate as AND (D-J)
    // =============================================================================================

    [Fact]
    public async Task Row1_MultiFieldShorthand_EvaluatesAsAnd_NotDroppingSecondField()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":"paid","tier":"gold"}}"""));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("items").GetArrayLength();
        items.Should().Be(3, "status=paid (6) AND tier=gold (6) intersection is exactly 3 documents");
    }

    [Fact]
    public async Task Row1b_Count_MultiFieldShorthand_ReturnsCountOfAnd()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_count",
            Json("""{"where":{"status":"paid","tier":"gold"}}"""));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var doc = JsonDocument.Parse(body);
        var count = doc.RootElement.GetProperty("count").GetInt32();
        count.Should().Be(3, "count of status=paid AND tier=gold is 3");
    }

    // =============================================================================================
    // Row 2: Typo in top-level where must refuse, not return whole stow_box unfiltered
    // =============================================================================================

    [Fact]
    public async Task Row2_WhereTypo_RefusesAsInvalidParameter()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"wher":{"status":"pending"}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, field, _, remedy, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("wher");
        remedy.Should().Contain("where");
    }

    // =============================================================================================
    // Row 3: Sibling field beside all must refuse (cannot mix composition and field predicates)
    // =============================================================================================

    [Fact]
    public async Task Row3_SiblingFieldBesideAll_RefusesMixing()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"all":[{"status":"paid"}],"tier":"gold"}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, _, _, _, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
    }

    // =============================================================================================
    // Row 4: Non-string prefix operator must refuse
    // =============================================================================================

    [Fact]
    public async Task Row4_PrefixWithNumber_RefusesAsInvalidParameter()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":{"prefix":5}}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, field, _, _, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("where.status.prefix");
    }

    // =============================================================================================
    // Row 5: Conflicting non-range operators on one field must refuse
    // =============================================================================================

    [Fact]
    public async Task Row5_ConflictingNonRangeOperators_Refuses()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":{"eq":"paid","in":["shipped"]}}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, _, _, _, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
    }

    // =============================================================================================
    // Row 6: Typo in take parameter must refuse
    // =============================================================================================

    [Fact]
    public async Task Row6_TakeTypo_RefusesAsInvalidParameter()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":"pending"},"tkae":1}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, field, _, remedy, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("tkae");
        remedy.Should().Contain("take");
    }

    // =============================================================================================
    // Row 7: Unknown key in long-form predicate must refuse
    // =============================================================================================

    [Fact]
    public async Task Row7_UnknownPredicateKey_Refuses()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"field":"status","operator":"eq","value":"paid","extra":1}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, field, _, _, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("where.extra");
    }

    // =============================================================================================
    // Row 8: take: 0 and take: -5 must refuse
    // =============================================================================================

    [Fact]
    public async Task Row8_TakeZeroOrNegative_Refuses()
    {
        var resp0 = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":"paid"},"take":0}"""));
        resp0.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var respNeg = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":"paid"},"take":-5}"""));
        respNeg.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // =============================================================================================
    // Row 9: Unsupported operator 'not' must refuse as shape_refused (422), not 500
    // =============================================================================================

    [Fact]
    public async Task Row9_NotOperator_RefusesAsShapeRefused_Not500()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":{"not":"paid"}}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var (code, field, _, remedy, _) = await ErrorAsync(response);
        code.Should().Be("shape_refused");
        field.Should().Be("where.status.not");
        remedy.Should().NotBeNullOrEmpty();
    }

    // =============================================================================================
    // Row 10: Top-level 'not' must refuse as shape_refused (422), not unindexed field
    // =============================================================================================

    [Fact]
    public async Task Row10_TopLevelNot_RefusesAsShapeRefused_NotUnindexedField()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"not":{"status":"paid"}}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var (code, field, message, remedy, _) = await ErrorAsync(response);
        code.Should().Be("shape_refused");
        field.Should().Be("where.not");
        message.Should().NotContain("unindexed");
        remedy.Should().NotBeNullOrEmpty();
    }

    // =============================================================================================
    // Row 11: Nested all/any must execute recursively, not report 'any' as unindexed field
    // =============================================================================================

    [Fact]
    public async Task Row11_NestedComposition_EvaluatesRecursively()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"all":[{"any":[{"status":"paid"}]},{"tier":"gold"}]}}"""));
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("items").GetArrayLength();
        items.Should().Be(3, "nested all/any should match paid and gold documents");
    }

    // =============================================================================================
    // Row 12: take: "3" is valid JSON, must report invalid_parameter (400), not malformed_json
    // =============================================================================================

    [Fact]
    public async Task Row12_TakeAsString_ReportsInvalidParameter_NotMalformedJson()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":"paid"},"take":"3"}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, field, message, _, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("take");
        message.Should().NotContain("not valid JSON");
    }

    // =============================================================================================
    // Row 13: in with scalar must report invalid_parameter requiring array
    // =============================================================================================

    [Fact]
    public async Task Row13_InWithScalar_ReportsInvalidParameterArrayRequired()
    {
        var response = await _client.PostAsync($"/v2/dbs/default/boxes/{_coll}/_query",
            Json("""{"where":{"status":{"in":"paid"}}}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (code, field, _, remedy, _) = await ErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("where.status.in");
        remedy.Should().Contain("array");
    }
}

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
/// **Response-shape conformance for the index endpoints.**
///
/// <para><see cref="ProtocolConformanceTests"/> states its own scope: it checks that documented
/// routes exist and that exposed routes are documented. It does <b>not</b> check response
/// bodies. That gap is not theoretical — it is exactly how this broke:</para>
///
/// <para>v3 enriched index metadata with Model S concepts (<c>slot</c>, per-field
/// <c>declaredType</c>, <c>isArray</c>) and the engine records were serialised straight to HTTP.
/// The wire silently changed from <c>"fields": ["status"]</c> to <c>"fields": [{…}]</c>, three
/// client DTOs still expected strings, and every Explorer page touching an index threw
/// <c>StowProtocolException</c>. Routes all existed; the contract had moved underneath them.</para>
///
/// <para>These tests pin the two shapes so the next change is a failing build rather than a
/// 500 discovered by clicking. See <c>STOW-PROTOCOL.md</c> § "Index shapes".</para>
/// </summary>
public sealed class ProtocolShapeConformanceTests
{
    private const string Coll = "shape_conf";

    private static async Task<HttpClient> SeedAsync(StowLocal server)
    {
        var client = server.CreateClient();

        await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent($$"""{"name":"{{Coll}}"}""", Encoding.UTF8, "application/json"));

        var idx = await client.PostAsync($"/v2/dbs/default/boxes/{Coll}/indexes",
            new StringContent("""
            { "name": "by_status", "kind": "equality",
              "fields": [{ "path": "status", "type": "string" }] }
            """, Encoding.UTF8, "application/json"));
        idx.StatusCode.Should().Be(HttpStatusCode.Created);

        return client;
    }

    [Fact]
    public async Task Index_definition_publishes_fields_as_objects_with_path_and_type()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server);

        var json = await client.GetStringAsync($"/v2/dbs/default/boxes/{Coll}/indexes");
        using var doc = JsonDocument.Parse(json);

        var index = doc.RootElement.GetProperty("indexes")[0];
        index.GetProperty("name").GetString().Should().Be("by_status");
        index.TryGetProperty("unique", out _).Should().BeTrue("the wire property is 'unique', not 'isUnique'");

        var field = index.GetProperty("fields")[0];
        field.ValueKind.Should().Be(JsonValueKind.Object,
            "GET /indexes is the DEFINITION endpoint — fields are objects, not bare names");
        field.GetProperty("path").GetString().Should().Be("status");
        field.TryGetProperty("declaredType", out _).Should().BeTrue();
        field.TryGetProperty("position", out _).Should().BeTrue();
        field.TryGetProperty("isArray", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Queryable_publishes_field_names_not_definition_objects()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server);

        var json = await client.GetStringAsync($"/v2/dbs/default/boxes/{Coll}/_queryable");
        using var doc = JsonDocument.Parse(json);

        var index = doc.RootElement.GetProperty("indexes")[0];
        index.GetProperty("fields")[0].ValueKind.Should().Be(JsonValueKind.String,
            "_queryable is V7's CAPABILITY document — it publishes what can be answered, " +
            "so its index fields are names. Returning the definition shape here is the " +
            "regression this test exists for.");
    }

    /// <summary>
    /// <c>slot</c> is Model S physical layout (spec 024 § 13) and is reassignable under V33.2, so
    /// a client that cached one would be silently wrong later. It must not appear in any index
    /// response — this is the layering rule in V35.3, enforced rather than intended.
    /// </summary>
    [Theory]
    [InlineData("indexes")]
    [InlineData("_queryable")]
    public async Task Slot_is_never_published_on_the_wire(string endpoint)
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server);

        var json = await client.GetStringAsync($"/v2/dbs/default/boxes/{Coll}/{endpoint}");

        json.Should().NotContain("\"slot\"",
            $"'{endpoint}' must not leak the physical slot; map engine records to " +
            "IndexWire/IndexFieldWire before serialising");
        json.Should().NotContain("\"s01\"");
    }

    /// <summary>
    /// Response enums are PascalCase while requests accept lowercase. That asymmetry is known and
    /// deliberate for now; this test pins it so normalising it must be a decision rather than an
    /// accident that breaks every client at once.
    /// </summary>
    [Fact]
    public async Task Response_enum_casing_is_pinned()
    {
        await using var server = await StowLocal.StartAsync();
        using var client = await SeedAsync(server);

        var json = await client.GetStringAsync($"/v2/dbs/default/boxes/{Coll}/indexes");
        using var doc = JsonDocument.Parse(json);

        var index = doc.RootElement.GetProperty("indexes")[0];
        index.GetProperty("state").GetString().Should().Be("Ready");
        index.GetProperty("direction").GetString().Should().Be("Ascending");
    }

    [Fact]
    public async Task Capabilities_publishes_whereText()
    {
        await using var stow = await StowLocal.StartAsync();
        using var client = stow.CreateUnauthenticatedClient();

        var json = await client.GetStringAsync("/v2/_capabilities");
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("query").GetProperty("whereText").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Explain_publishes_canonical_query_and_refusals_scope_position_and_token()
    {
        await using var stow = await StowLocal.StartAsync();
        using var client = await SeedAsync(stow);

        var explainResp = await client.PostAsync(
            $"/v2/dbs/default/boxes/{Coll}/_explain",
            new StringContent("""{"where":"status eq paid","take":10}""", Encoding.UTF8, "application/json"));
        explainResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await explainResp.Content.ReadAsStringAsync()))
        {
            var queryEl = doc.RootElement.GetProperty("query");
            queryEl.ValueKind.Should().Be(JsonValueKind.Object);
            queryEl.GetProperty("where").GetProperty("status").GetString().Should().Be("paid");
            queryEl.GetProperty("take").GetInt32().Should().Be(10);
        }

        // Text 'where' refusal carries 'position' and 'token'.
        var textRefusal = await client.PostAsync(
            $"/v2/dbs/default/boxes/{Coll}/_query",
            new StringContent("""{"where":"status eq"}""", Encoding.UTF8, "application/json"));
        textRefusal.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using (var doc = JsonDocument.Parse(await textRefusal.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("field").GetString().Should().Be("where");
            doc.RootElement.GetProperty("position").GetInt32().Should().Be(9);
            doc.RootElement.GetProperty("token").GetString().Should().Be("");
        }

        // JSON 'where' refusal omits both 'position' and 'token'.
        var jsonRefusal = await client.PostAsync(
            $"/v2/dbs/default/boxes/{Coll}/_query",
            new StringContent("""{"where":{"status":{"ne":"paid"}}}""", Encoding.UTF8, "application/json"));
        jsonRefusal.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using (var doc = JsonDocument.Parse(await jsonRefusal.Content.ReadAsStringAsync()))
        {
            doc.RootElement.TryGetProperty("position", out _).Should().BeFalse();
            doc.RootElement.TryGetProperty("token", out _).Should().BeFalse();
        }
    }
}

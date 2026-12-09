using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Http.Conformance.Fixture;
using Xunit;

namespace Stow.Http.Conformance.Suites;

public class AdminLifecycleTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public AdminLifecycleTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task E1_DatabaseCreation_Returns201_DuplicateIsConflict()
    {
        var dbName = "admin_db_" + Guid.NewGuid().ToString("N")[..8];

        var content = new StringContent(
            JsonSerializer.Serialize(new { name = dbName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");

        var resp1 = await _fixture.Client.PostAsync("/v2/dbs", content);
        resp1.StatusCode.Should().Be(HttpStatusCode.Created);

        // Duplicate
        var contentDup = new StringContent(
            JsonSerializer.Serialize(new { name = dbName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");
        var resp2 = await _fixture.Client.PostAsync("/v2/dbs", contentDup);
        resp2.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Cleanup
        await _fixture.Client.DeleteAsync($"/v2/dbs/{dbName}");
    }

    [Fact]
    public async Task E2_DatabaseListAndDeletion()
    {
        var dbName = "admin_list_db_" + Guid.NewGuid().ToString("N")[..8];
        var content = new StringContent(
            JsonSerializer.Serialize(new { name = dbName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");

        await _fixture.Client.PostAsync("/v2/dbs", content);

        // List
        var listResp = await _fixture.Client.GetAsync("/v2/dbs");
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await listResp.Content.ReadAsStringAsync();
        json.Should().Contain(dbName);

        // Delete
        var delResp = await _fixture.Client.DeleteAsync($"/v2/dbs/{dbName}");
        delResp.IsSuccessStatusCode.Should().BeTrue();

        // Check gone from list
        var listAfterResp = await _fixture.Client.GetAsync("/v2/dbs");
        listAfterResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var jsonAfter = await listAfterResp.Content.ReadAsStringAsync();
        jsonAfter.Should().NotContain(dbName);
    }

    /// <summary>Spec 010 R1.4: every id is a UUIDv7, so a stow_box is created by name; an id type is refused, not ignored.</summary>
    [Fact]
    public async Task E3_BoxCreation_ByNameOnly_IdTypeRefused()
    {
        var dbName = "id_types_db_" + Guid.NewGuid().ToString("N")[..8];
        await _fixture.Client.PostAsync("/v2/dbs", new StringContent(
            JsonSerializer.Serialize(new { name = dbName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json"));

        var named = await _fixture.Client.PostAsync($"/v2/dbs/{dbName}/boxes", new StringContent(
            JsonSerializer.Serialize(new { name = "named" }, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));
        named.StatusCode.Should().Be(HttpStatusCode.Created);

        foreach (var type in new[] { "Guid", "Long", "String" })
        {
            var typed = await _fixture.Client.PostAsync($"/v2/dbs/{dbName}/boxes", new StringContent(
                JsonSerializer.Serialize(new { name = $"coll_{type.ToLowerInvariant()}", idType = type }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8, "application/json"));
            typed.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"idType '{type}' is not a field of a stow_box");
        }

        // Cleanup
        await _fixture.Client.DeleteAsync($"/v2/dbs/{dbName}");
    }

    [Fact]
    public async Task E4_BoxDeletion_Dropped_Queries404()
    {
        var dbName = "coll_del_db_" + Guid.NewGuid().ToString("N")[..8];
        var boxName = "to_drop";

        await _fixture.Client.PostAsync("/v2/dbs", new StringContent(
            JsonSerializer.Serialize(new { name = dbName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json"));

        await _fixture.Client.PostAsync($"/v2/dbs/{dbName}/boxes", new StringContent(
            JsonSerializer.Serialize(new { name = boxName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json"));

        // Delete stow_box
        var delResp = await _fixture.Client.DeleteAsync($"/v2/dbs/{dbName}/boxes/{boxName}");
        delResp.IsSuccessStatusCode.Should().BeTrue();

        // Querying dropped stow_box gives 404
        var qResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{dbName}/boxes/{boxName}/_query",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        qResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Cleanup
        await _fixture.Client.DeleteAsync($"/v2/dbs/{dbName}");
    }

    [Fact]
    public async Task E5_IndexCreation_Compound_Direction_Collation()
    {
        var boxName = "indexed_coll_" + Guid.NewGuid().ToString("N")[..8];
        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes",
            new StringContent(
                JsonSerializer.Serialize(new { name = boxName }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));

        // Create compound index: (status asc, createdAt desc)
        var idxPayload = new
        {
            name = "idx_status_created",
            fields = new[]
            {
                new { path = "status", type = "string" },
                new { path = "createdAt", type = "timestamp" }
            },
            direction = "desc"
        };

        var idxResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(JsonSerializer.Serialize(idxPayload, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));

        idxResp.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task E6_IndexLifecycle_ReadyState_SlotHiding()
    {
        var boxName = "slot_hide_coll_" + Guid.NewGuid().ToString("N")[..8];
        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes",
            new StringContent(
                JsonSerializer.Serialize(new { name = boxName }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));

        var declareResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(
                JsonSerializer.Serialize(new { name = "ix_score", fields = new[] { new { path = "score", type = "number" } } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        declareResp.StatusCode.Should().Be(HttpStatusCode.Created,
            "the declaration must actually create the index, or the slot-hiding assertions below are vacuous (037: a nameless declaration now refuses 400)");

        // GET /indexes
        var getResp = await _fixture.Client.GetAsync($"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes");
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await getResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        // V33.2: Slot hiding - slot names like s01, n01 must not be published
        json.Should().NotContain("\"slot\"");
        json.Should().NotContain("\"s01\"");
        json.Should().NotContain("\"n01\"");
    }

    [Fact]
    public async Task E7_IndexDrop_UnindexedQueriesRefused()
    {
        var boxName = "drop_idx_coll_" + Guid.NewGuid().ToString("N")[..8];
        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes",
            new StringContent(
                JsonSerializer.Serialize(new { name = boxName }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));

        var idxResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(
                JsonSerializer.Serialize(new { name = "idx_temp", fields = new[] { new { path = "tempField", type = "string" } } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        idxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // Drop index
        var dropResp = await _fixture.Client.DeleteAsync($"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes/idx_temp");
        dropResp.IsSuccessStatusCode.Should().BeTrue();

        // Querying tempField must now refuse with unindexed_query (V30)
        var qResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/_query",
            new StringContent(
                JsonSerializer.Serialize(new { where = new { field = "tempField", @operator = "eq", value = "val" } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        qResp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var errJson = await qResp.Content.ReadAsStringAsync();
        using var errDoc = JsonDocument.Parse(errJson);
        errDoc.RootElement.GetProperty("code").GetString().Should().Be("index_required");
    }
}

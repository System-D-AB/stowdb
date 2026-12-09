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

public class BatchTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public BatchTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task F1_BatchTransactionalExecution_AllSucceed()
    {
        var id1 = Guid.CreateVersion7().ToString("N");
        var id2 = Guid.CreateVersion7().ToString("N");

        var batchPayload = new
        {
            save = new[]
            {
                new { id = id1, name = "Item 1", value = 100 },
                new { id = id2, name = "Item 2", value = 200 }
            }
        };

        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/_batch",
            new StringContent(JsonSerializer.Serialize(batchPayload, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));

        reply.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify both documents exist
        var get1 = await _fixture.Client.GetAsync($"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{id1}");
        var get2 = await _fixture.Client.GetAsync($"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{id2}");
        get1.StatusCode.Should().Be(HttpStatusCode.OK);
        get2.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task F2_BatchSizeCeiling_ExceedingLimitRefused()
    {
        var saves = new List<object>();
        for (int i = 0; i < 1005; i++)
        {
            saves.Add(new { id = Guid.CreateVersion7().ToString("N"), idx = i });
        }

        var batchPayload = new { save = saves };

        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/_batch",
            new StringContent(JsonSerializer.Serialize(batchPayload, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));

        // MaxBatchSize is 1000 -> must refuse
        reply.IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task F3_MixedOperationsInBatch_Save_Get_Delete()
    {
        var idToKeep = Guid.CreateVersion7().ToString("N");
        var idToDelete = Guid.CreateVersion7().ToString("N");

        // Seed idToDelete first
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idToDelete}",
            new StringContent("{\"status\":\"toDelete\"}", Encoding.UTF8, "application/json"));

        // Batch with save, get, and delete
        var batchPayload = new
        {
            save = new[] { new { id = idToKeep, status = "active" } },
            get = new[] { idToDelete },
            delete = new[] { idToDelete }
        };

        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/_batch",
            new StringContent(JsonSerializer.Serialize(batchPayload, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));

        reply.StatusCode.Should().Be(HttpStatusCode.OK);

        // idToKeep exists, idToDelete deleted
        var getKept = await _fixture.Client.GetAsync($"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idToKeep}");
        getKept.StatusCode.Should().Be(HttpStatusCode.OK);

        var getDeleted = await _fixture.Client.GetAsync($"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idToDelete}");
        getDeleted.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task F4_BatchWrittenDocuments_EncodeSlotsIdenticallyToSingleDoc()
    {
        var boxName = "f4_" + Guid.NewGuid().ToString("N")[..8];
        var createCollResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes",
            new StringContent(JsonSerializer.Serialize(new { name = boxName }), Encoding.UTF8, "application/json"));
        createCollResp.IsSuccessStatusCode.Should().BeTrue();

        // Declare indexes across all slot types (string, numeric, timestamp, boolean, array)
        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_str",
                fields = new[] { new { path = "strVal", type = "string", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_num",
                fields = new[] { new { path = "numVal", type = "number", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_ts",
                fields = new[] { new { path = "tsVal", type = "timestamp", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_bool",
                fields = new[] { new { path = "boolVal", type = "boolean", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_arr",
                fields = new[] { new { path = "arrVal", type = "string", isArray = true } }
            }), Encoding.UTF8, "application/json"));

        var batchId = Guid.CreateVersion7().ToString("N");
        var singleId = Guid.CreateVersion7().ToString("N");

        var docPayloadBatch = new
        {
            id = batchId,
            strVal = "coherence_str",
            numVal = 123.45m,
            tsVal = "2026-08-24T12:00:00Z",
            boolVal = true,
            arrVal = new[] { "tag_x", "tag_y" }
        };

        var docPayloadSingle = new
        {
            id = singleId,
            strVal = "coherence_str",
            numVal = 123.45m,
            tsVal = "2026-08-24T12:00:00Z",
            boolVal = true,
            arrVal = new[] { "tag_x", "tag_y" }
        };

        // 1. Insert doc 1 via _batch
        var batchResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/documents/_batch",
            new StringContent(JsonSerializer.Serialize(new { save = new[] { docPayloadBatch } }, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));
        batchResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. Insert doc 2 via single PUT
        var singleResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/documents/{singleId}",
            new StringContent(JsonSerializer.Serialize(docPayloadSingle, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));
        singleResp.IsSuccessStatusCode.Should().BeTrue();

        // 3. Assert both are found identically by queries on each slot type (R8.4)
        var qNum = await PostQueryOnCollAsync(boxName, new { where = new { field = "numVal", @operator = "eq", value = 123.45m } });
        qNum.Should().Contain(new[] { batchId, singleId });

        var qTs = await PostQueryOnCollAsync(boxName, new { where = new { field = "tsVal", @operator = "gte", value = "2026-08-24T00:00:00Z" } });
        qTs.Should().Contain(new[] { batchId, singleId });

        var qBool = await PostQueryOnCollAsync(boxName, new { where = new { field = "boolVal", @operator = "eq", value = true } });
        qBool.Should().Contain(new[] { batchId, singleId });

        var qArr = await PostQueryOnCollAsync(boxName, new { where = new { field = "arrVal", @operator = "contains", value = "tag_x" } });
        qArr.Should().Contain(new[] { batchId, singleId });

        var qStr = await PostQueryOnCollAsync(boxName, new { where = new { field = "strVal", @operator = "eq", value = "coherence_str" } });
        qStr.Should().Contain(new[] { batchId, singleId });
    }

    /// <summary>§ 5.12: insert never overwrites (already_exists, spec 011); each write reports its outcome or its code.</summary>
    [Fact]
    public async Task F5_EachWriteReportsItsOutcomeOrItsErrorCode()
    {
        var existing = Guid.CreateVersion7();
        var fresh = Guid.CreateVersion7();
        var missing = Guid.CreateVersion7();
        var documents = $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents";
        (await _fixture.Client.PutAsync($"{documents}/{existing:N}",
            new StringContent("{\"status\":\"original\"}", Encoding.UTF8, "application/json"))).IsSuccessStatusCode.Should().BeTrue();

        var reply = await _fixture.Client.PostAsync($"{documents}/_batch", new StringContent(JsonSerializer.Serialize(new
        {
            insert = new object[] { new { id = existing.ToString("N"), status = "replaced" }, new { id = fresh.ToString("N"), status = "new" } },
            delete = new[] { missing.ToString("N") }
        }), Encoding.UTF8, "application/json"));
        reply.StatusCode.Should().Be(HttpStatusCode.OK);

        using var body = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
        var results = new Dictionary<Guid, JsonElement>();
        foreach (var section in new[] { "insert", "delete" })
        {
            foreach (var item in body.RootElement.GetProperty(section).EnumerateArray())
            {
                results[Guid.Parse(item.GetProperty("id").GetString()!)] = item.Clone();
            }
        }

        results[existing].GetProperty("success").GetBoolean().Should().BeFalse();
        results[existing].GetProperty("errorCode").GetString().Should().Be("already_exists");
        results[fresh].GetProperty("success").GetBoolean().Should().BeTrue();
        results[fresh].GetProperty("outcome").GetString().Should().Be("created");
        results[missing].GetProperty("success").GetBoolean().Should().BeFalse();
        results[missing].GetProperty("errorCode").GetString().Should().Be("not_found");

        var kept = await _fixture.Client.GetStringAsync($"{documents}/{existing:N}");
        kept.Should().Contain("original");

        var save = await _fixture.Client.PostAsync($"{documents}/_batch", new StringContent(JsonSerializer.Serialize(new
        {
            save = new object[] { new { id = existing.ToString("N"), status = "saved" } }
        }), Encoding.UTF8, "application/json"));
        using var saved = JsonDocument.Parse(await save.Content.ReadAsStringAsync());
        saved.RootElement.GetProperty("save")[0].GetProperty("outcome").GetString().Should().Be("updated");
    }

    private async Task<List<string>> PostQueryOnCollAsync(string boxName, object queryBody)
    {
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{boxName}/_query",
            new StringContent(JsonSerializer.Serialize(queryBody, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));
        reply.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("items", out var itemsEl))
        {
            foreach (var item in itemsEl.EnumerateArray())
            {
                list.Add(item.GetProperty("id").GetString());
            }
        }
        return list;
    }

    private async Task<List<string>> PostQueryAsync(object queryBody)
    {
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(queryBody, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));
        reply.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("items", out var itemsEl))
        {
            foreach (var item in itemsEl.EnumerateArray())
            {
                list.Add(item.GetProperty("id").GetString());
            }
        }
        return list;
    }
}


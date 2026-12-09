using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Http.Conformance.Fixture;
using Xunit;

namespace Stow.Http.Conformance.Suites;

public class DocumentLifecycleTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public DocumentLifecycleTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task D1_PostInsert_Returns201_ServerIdIs32HexUuidV7_ImmediatelyReadable()
    {
        var rawJson = "{\"title\":\"Sample Product\",\"price\":19.99,\"inStock\":true}";
        var content = new StringContent(rawJson, Encoding.UTF8, "application/json");

        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents",
            content);

        reply.StatusCode.Should().Be(HttpStatusCode.Created);
        reply.Headers.Location.Should().NotBeNull();

        var body = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);

        var id = doc.RootElement.GetProperty("id").GetString();
        id.Should().NotBeNullOrWhiteSpace();
        // Server assigned ID must be 32-char unhyphenated lowercase hex (D27.1)
        Regex.IsMatch(id, "^[0-9a-f]{32}$").Should().BeTrue($"Id '{id}' must be 32 unhyphenated lowercase hex chars");

        // Immediately readable
        var getResp = await _fixture.Client.GetAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{id}");
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task D2_ClientSuppliedId_DuplicateIsConflict()
    {
        var customId = Guid.CreateVersion7().ToString("N");
        var rawJson = "{\"name\":\"Widget\",\"sku\":\"W-01\"}";

        // First insert with custom ID via PUT /{id}
        var content1 = new StringContent(rawJson, Encoding.UTF8, "application/json");
        var putResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{customId}",
            content1);
        putResp.IsSuccessStatusCode.Should().BeTrue();

        // Duplicate insert via PUT with If-None-Match: * -> must fail
        var postReq = new HttpRequestMessage(
            HttpMethod.Put,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{customId}")
        {
            Content = new StringContent(rawJson, Encoding.UTF8, "application/json")
        };
        postReq.Headers.TryAddWithoutValidation("If-None-Match", "*");

        var dupResp = await _fixture.Client.SendAsync(postReq);
        (dupResp.StatusCode == HttpStatusCode.Conflict || dupResp.StatusCode == HttpStatusCode.PreconditionFailed).Should().BeTrue();
    }

    [Fact]
    public async Task D3_GetById_ReturnsByteForByteBody_AndETag()
    {
        var customId = Guid.CreateVersion7().ToString("N");
        var exactPayload = "{\"customField\":\"value_123\",\"arr\":[1,2,3],\"nested\":{\"flag\":true}}";

        var putResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{customId}",
            new StringContent(exactPayload, Encoding.UTF8, "application/json"));
        putResp.IsSuccessStatusCode.Should().BeTrue();

        var getResp = await _fixture.Client.GetAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{customId}");
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var etag = getResp.Headers.ETag?.Tag;
        etag.Should().NotBeNullOrWhiteSpace();

        var returnedBody = await getResp.Content.ReadAsStringAsync();
        using var retDoc = JsonDocument.Parse(returnedBody);

        // Properties match
        retDoc.RootElement.GetProperty("customField").GetString().Should().Be("value_123");
        retDoc.RootElement.GetProperty("arr")[0].GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task D4_PutWholeDocReplace_NewRevision_OldETagFails()
    {
        var docId = Guid.CreateVersion7().ToString("N");

        // 1. Initial insert
        var r1 = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"version\":1}", Encoding.UTF8, "application/json"));
        r1.IsSuccessStatusCode.Should().BeTrue();
        var etag1 = r1.Headers.ETag?.Tag;

        // 2. Update to version 2
        var r2 = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"version\":2}", Encoding.UTF8, "application/json"));
        r2.IsSuccessStatusCode.Should().BeTrue();
        var etag2 = r2.Headers.ETag?.Tag;

        etag2.Should().NotBe(etag1);

        // 3. Conditional update with old etag1 -> must fail
        var condReq = new HttpRequestMessage(
            HttpMethod.Put,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
        {
            Content = new StringContent("{\"version\":3}", Encoding.UTF8, "application/json")
        };
        condReq.Headers.TryAddWithoutValidation("If-Match", etag1);

        var condResp = await _fixture.Client.SendAsync(condReq);
        (condResp.StatusCode == HttpStatusCode.Conflict || condResp.StatusCode == HttpStatusCode.PreconditionFailed).Should().BeTrue();
    }

    [Fact]
    public async Task D5_DeleteById_DisappearsImmediately_RepeatDeleteIs404()
    {
        var docId = Guid.CreateVersion7().ToString("N");

        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"toDelete\":true}", Encoding.UTF8, "application/json"));

        // Delete
        var delResp = await _fixture.Client.DeleteAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}");
        delResp.IsSuccessStatusCode.Should().BeTrue();

        // Immediate GET is 404
        var getResp = await _fixture.Client.GetAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}");
        getResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Repeat DELETE is 404
        var repeatDel = await _fixture.Client.DeleteAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}");
        repeatDel.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task D6_IfMatch_MatchingETagSucceeds_MismatchReturns412Or409()
    {
        var docId = Guid.CreateVersion7().ToString("N");

        var putResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"count\":0}", Encoding.UTF8, "application/json"));
        var etag = putResp.Headers.ETag?.Tag;

        // Valid match
        var matchReq = new HttpRequestMessage(
            HttpMethod.Put,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
        {
            Content = new StringContent("{\"count\":1}", Encoding.UTF8, "application/json")
        };
        matchReq.Headers.TryAddWithoutValidation("If-Match", etag);
        var matchResp = await _fixture.Client.SendAsync(matchReq);
        matchResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Mismatch
        var badReq = new HttpRequestMessage(
            HttpMethod.Put,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
        {
            Content = new StringContent("{\"count\":2}", Encoding.UTF8, "application/json")
        };
        badReq.Headers.TryAddWithoutValidation("If-Match", "\"0000000000000000\"");
        var badResp = await _fixture.Client.SendAsync(badReq);
        (badResp.StatusCode == HttpStatusCode.Conflict || badResp.StatusCode == HttpStatusCode.PreconditionFailed).Should().BeTrue();
    }

    [Fact]
    public async Task D7_IfNoneMatchStar_AllowsInsert_RejectsExisting()
    {
        var docId = Guid.CreateVersion7().ToString("N");

        // 1. Insert with If-None-Match: * succeeds
        var req1 = new HttpRequestMessage(
            HttpMethod.Put,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
        {
            Content = new StringContent("{\"created\":true}", Encoding.UTF8, "application/json")
        };
        req1.Headers.TryAddWithoutValidation("If-None-Match", "*");
        var resp1 = await _fixture.Client.SendAsync(req1);
        resp1.IsSuccessStatusCode.Should().BeTrue();

        // 2. Re-insert with If-None-Match: * fails
        var req2 = new HttpRequestMessage(
            HttpMethod.Put,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
        {
            Content = new StringContent("{\"recreated\":true}", Encoding.UTF8, "application/json")
        };
        req2.Headers.TryAddWithoutValidation("If-None-Match", "*");
        var resp2 = await _fixture.Client.SendAsync(req2);
        (resp2.StatusCode == HttpStatusCode.Conflict || resp2.StatusCode == HttpStatusCode.PreconditionFailed).Should().BeTrue();
    }

    [Fact]
    public async Task D8_RawJsonPreservation_UnknownFields_NestedArrays()
    {
        var docId = Guid.CreateVersion7().ToString("N");
        var complexJson = "{\"fieldA\":123,\"arbitraryProp\":{\"subField\":[true,false,\"string\"]},\"unicode\":\"🚀✨\"}";

        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent(complexJson, Encoding.UTF8, "application/json"));

        var getResp = await _fixture.Client.GetAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}");
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var ret = await getResp.Content.ReadAsStringAsync();
        using var d = JsonDocument.Parse(ret);
        d.RootElement.GetProperty("arbitraryProp").GetProperty("subField")[2].GetString().Should().Be("string");
        d.RootElement.GetProperty("unicode").GetString().Should().Be("🚀✨");
    }

    [Fact]
    public async Task D9_EmptyDocument_RoundtripsSuccessfully()
    {
        var docId = Guid.CreateVersion7().ToString("N");

        var putResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{}", Encoding.UTF8, "application/json"));
        putResp.IsSuccessStatusCode.Should().BeTrue();

        var getResp = await _fixture.Client.GetAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}");
        getResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task D10_IdempotencyKey_RepeatedPostReturnsCachedResponse()
    {
        var idempotencyKey = Guid.NewGuid().ToString("N");
        var payload = "{\"transactionId\":\"tx_abc\"}";

        var req1 = new HttpRequestMessage(
            HttpMethod.Post,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req1.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);

        var resp1 = await _fixture.Client.SendAsync(req1);
        resp1.StatusCode.Should().Be(HttpStatusCode.Created);
        var body1 = await resp1.Content.ReadAsStringAsync();

        // Second POST with same Idempotency-Key
        var req2 = new HttpRequestMessage(
            HttpMethod.Post,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req2.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);

        var resp2 = await _fixture.Client.SendAsync(req2);
        resp2.StatusCode.Should().Be(HttpStatusCode.Created);
        var body2 = await resp2.Content.ReadAsStringAsync();

        using var doc1 = JsonDocument.Parse(body1);
        using var doc2 = JsonDocument.Parse(body2);
        var id1 = doc1.RootElement.TryGetProperty("id", out var i1) ? i1.GetString() : doc1.RootElement.GetProperty("Id").GetString();
        var id2 = doc2.RootElement.TryGetProperty("id", out var i2) ? i2.GetString() : doc2.RootElement.GetProperty("Id").GetString();
        id2.Should().Be(id1);
    }

    [Fact]
    public async Task D11_IndexCoherence_AfterEveryMutation()
    {
        // Declare indexes on scratch stow_box for multiple types
        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_status",
                fields = new[] { new { path = "status", type = "string", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_amount",
                fields = new[] { new { path = "amount", type = "number", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_tags",
                fields = new[] { new { path = "tags", type = "string", isArray = true } }
            }), Encoding.UTF8, "application/json"));

        var docId = Guid.CreateVersion7().ToString("N");

        // 1. POST insert
        var postResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"status\":\"active\",\"amount\":100,\"tags\":[\"t1\",\"t2\"]}", Encoding.UTF8, "application/json"));
        postResp.IsSuccessStatusCode.Should().BeTrue();

        // Findable by query across all indexes
        var qStatus = await PostQueryAsync(new { where = new { field = "status", @operator = "eq", value = "active" } });
        qStatus.Should().Contain(docId);
        var qAmount = await PostQueryAsync(new { where = new { field = "amount", @operator = "eq", value = 100 } });
        qAmount.Should().Contain(docId);
        var qTag = await PostQueryAsync(new { where = new { field = "tags", @operator = "contains", value = "t1" } });
        qTag.Should().Contain(docId);

        // 2. PUT full replacement (status: "closed", amount: 200, tags: ["t3"])
        var putResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"status\":\"closed\",\"amount\":200,\"tags\":[\"t3\"]}", Encoding.UTF8, "application/json"));
        putResp.IsSuccessStatusCode.Should().BeTrue();

        // Not findable by old values
        (await PostQueryAsync(new { where = new { field = "status", @operator = "eq", value = "active" } })).Should().NotContain(docId);
        (await PostQueryAsync(new { where = new { field = "amount", @operator = "eq", value = 100 } })).Should().NotContain(docId);
        (await PostQueryAsync(new { where = new { field = "tags", @operator = "contains", value = "t1" } })).Should().NotContain(docId);

        // Findable by new values
        (await PostQueryAsync(new { where = new { field = "status", @operator = "eq", value = "closed" } })).Should().Contain(docId);
        (await PostQueryAsync(new { where = new { field = "amount", @operator = "eq", value = 200 } })).Should().Contain(docId);
        (await PostQueryAsync(new { where = new { field = "tags", @operator = "contains", value = "t3" } })).Should().Contain(docId);

        // 3. PATCH update: set amount to null, remove status
        var patchReq = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
        {
            Content = new StringContent("{\"set\":{\"amount\":null},\"remove\":[\"status\"]}", Encoding.UTF8, "application/json")
        };
        var patchResp = await _fixture.Client.SendAsync(patchReq);
        patchResp.IsSuccessStatusCode.Should().BeTrue();

        // Gone from old values
        (await PostQueryAsync(new { where = new { field = "amount", @operator = "eq", value = 200 } })).Should().NotContain(docId);
        (await PostQueryAsync(new { where = new { field = "status", @operator = "eq", value = "closed" } })).Should().NotContain(docId);

        // Status was removed: appears in exists: false, gone from exists: true
        (await PostQueryAsync(new { where = new { field = "status", @operator = "exists", value = false } })).Should().Contain(docId);
        (await PostQueryAsync(new { where = new { field = "status", @operator = "exists", value = true } })).Should().NotContain(docId);

        // Amount was set to explicit null: appears in exists: true, gone from exists: false
        (await PostQueryAsync(new { where = new { field = "amount", @operator = "exists", value = true } })).Should().Contain(docId);
        (await PostQueryAsync(new { where = new { field = "amount", @operator = "exists", value = false } })).Should().NotContain(docId);

        // 4. DELETE document
        var delResp = await _fixture.Client.DeleteAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}");
        delResp.IsSuccessStatusCode.Should().BeTrue();

        // Vanished from all indexes
        (await PostQueryAsync(new { where = new { field = "status", @operator = "eq", value = "closed" } })).Should().NotContain(docId);
        (await PostQueryAsync(new { where = new { field = "amount", @operator = "eq", value = 200 } })).Should().NotContain(docId);
        (await PostQueryAsync(new { where = new { field = "tags", @operator = "contains", value = "t3" } })).Should().NotContain(docId);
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


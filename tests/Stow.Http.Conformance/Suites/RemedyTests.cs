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

public class RemedyTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public RemedyTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task G5_1_IndexRequired_ExecuteRemedy_QuerySucceeds()
    {
        // 1. Seed document
        var docId = Guid.CreateVersion7().ToString("N");
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"unindexedField\":\"val_123\"}", Encoding.UTF8, "application/json"));

        // 2. Query unindexed field -> refuses with 422 index_required
        var unindexedQuery = new { where = new { field = "unindexedField", @operator = "eq", value = "val_123" } };
        var resp1 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(unindexedQuery), Encoding.UTF8, "application/json"));

        resp1.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var errJson = await resp1.Content.ReadAsStringAsync();
        using var doc1 = JsonDocument.Parse(errJson);
        doc1.RootElement.GetProperty("code").GetString().Should().Be("index_required");
        var remedy = doc1.RootElement.GetProperty("remedy").GetString();
        remedy.Should().NotBeNullOrWhiteSpace();

        // 3. Parse required field from remedy text: e.g. "Declare an index on 'unindexedField'..."
        var match = Regex.Match(remedy, @"'([^']+)'");
        match.Success.Should().BeTrue("Remedy must name the field to index in quotes");
        var fieldToDeclare = match.Groups[1].Value;

        var createIdxReq = new
        {
            name = $"idx_{fieldToDeclare}",
            fields = new[]
            {
                new { path = fieldToDeclare, type = "string", isArray = false, ignoreCase = false }
            }
        };
        var idxResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(createIdxReq), Encoding.UTF8, "application/json"));
        idxResp.IsSuccessStatusCode.Should().BeTrue();

        // 4. Re-run original query -> must succeed with 200 OK (R3.3)
        var resp2 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(unindexedQuery), Encoding.UTF8, "application/json"));
        var resp2Content = await resp2.Content.ReadAsStringAsync();
        resp2.StatusCode.Should().Be(HttpStatusCode.OK, $"Query must succeed after executing remedy. Server returned: {resp2Content}");
        var okJson = resp2Content;
        using var okDoc = JsonDocument.Parse(okJson);
        okDoc.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task G5_2_ScalarContains_ExecuteRemedy_ParsedOperatorSucceeds()
    {
        // 1. Seed document with scalar status & index
        var docId = Guid.CreateVersion7().ToString("N");
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"status\":\"active\"}", Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_status",
                fields = new[] { new { path = "status", type = "string", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        // 2. Query scalar field with 'contains' operator -> refused
        var containsQuery = new { where = new { field = "status", @operator = "contains", value = "active" } };
        var resp1 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(containsQuery), Encoding.UTF8, "application/json"));

        resp1.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errJson = await resp1.Content.ReadAsStringAsync();
        using var doc1 = JsonDocument.Parse(errJson);
        var remedy = doc1.RootElement.GetProperty("remedy").GetString();
        remedy.Should().NotBeNullOrWhiteSpace();

        // 3. Extract offered operator directly from remedy (e.g. "Use 'eq' for equality comparison..." or "operator":"eq")
        var offeredOp = ExtractOfferedOperator(remedy);
        offeredOp.Should().NotBeNullOrWhiteSpace("Remedy must offer a replacement operator");

        // 4. Re-run query with the EXACT operator extracted from the remedy
        var correctedQuery = new { where = new { field = "status", @operator = offeredOp, value = "active" } };
        var resp2 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(correctedQuery), Encoding.UTF8, "application/json"));

        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var okJson = await resp2.Content.ReadAsStringAsync();
        using var okDoc = JsonDocument.Parse(okJson);
        okDoc.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task G5_3_WrongDirectionSort_ExecuteRemedy_ParsedDirectionSucceeds()
    {
        // 1. Declare ascending index on 'createdAt'
        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_created_at_asc",
                direction = "Ascending",
                fields = new[] { new { path = "createdAt", type = "timestamp", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        var docId = Guid.CreateVersion7().ToString("N");
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"createdAt\":\"2026-08-24T12:00:00Z\"}", Encoding.UTF8, "application/json"));

        // 2. Query with descending sort -> refused with wrong_direction
        var descQuery = new { sort = new { field = "createdAt", direction = "desc" } };
        var resp1 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(descQuery), Encoding.UTF8, "application/json"));

        resp1.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var errJson = await resp1.Content.ReadAsStringAsync();
        using var doc1 = JsonDocument.Parse(errJson);
        doc1.RootElement.GetProperty("code").GetString().Should().Be("wrong_direction");
        var remedy = doc1.RootElement.GetProperty("remedy").GetString();
        remedy.Should().NotBeNullOrWhiteSpace();

        // 3. Extract declared direction from remedy text (e.g. "Index '...' on 'createdAt' is declared Ascending...")
        var match = Regex.Match(remedy, @"is declared (\w+)", RegexOptions.IgnoreCase);
        match.Success.Should().BeTrue("Remedy must specify the declared index direction");
        var declaredDirStr = match.Groups[1].Value;
        var validDir = declaredDirStr.StartsWith("Asc", StringComparison.OrdinalIgnoreCase) ? "asc" : "desc";

        // Perform the remedy: re-issue the sort query in the direction supported by the index
        var correctedSortQuery = new { sort = new { field = "createdAt", direction = validDir } };
        var resp2 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(correctedSortQuery), Encoding.UTF8, "application/json"));

        var resp2Content = await resp2.Content.ReadAsStringAsync();
        resp2.StatusCode.Should().Be(HttpStatusCode.OK, $"Sort query must succeed after executing remedy ({validDir}). Server returned: {resp2Content}");
        var okJson = resp2Content;
        using var okDoc = JsonDocument.Parse(okJson);
        okDoc.RootElement.GetProperty("items").GetArrayLength().Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task G5_4_ExistsWithNonBoolean_ExecuteRemedy_ParsedOperatorSucceeds()
    {
        // 1. Seed document
        var docId = Guid.CreateVersion7().ToString("N");
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"category\":\"books\"}", Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_category",
                fields = new[] { new { path = "category", type = "string", isArray = false } }
            }), Encoding.UTF8, "application/json"));

        // 2. Query exists with string value -> refused
        var badExistsQuery = new { where = new { field = "category", @operator = "exists", value = "books" } };
        var resp1 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(badExistsQuery), Encoding.UTF8, "application/json"));

        resp1.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errJson = await resp1.Content.ReadAsStringAsync();
        using var doc1 = JsonDocument.Parse(errJson);
        var remedy = doc1.RootElement.GetProperty("remedy").GetString();
        remedy.Should().NotBeNullOrWhiteSpace();

        // 3. Extract the suggested remedy JSON queries (e.g. exists:true and eq:"books")
        var jsonMatches = Regex.Matches(remedy, @"\{[^{}]+\}");
        jsonMatches.Count.Should().BeGreaterThan(0, "Remedy must include suggested query object(s)");

        // Execute the first suggested JSON predicate from the remedy (exists: true)
        var suggestedPredicate1 = jsonMatches[0].Value;
        var resp2 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent($"{{\"where\":{suggestedPredicate1}}}", Encoding.UTF8, "application/json"));

        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var okJson = await resp2.Content.ReadAsStringAsync();
        using var okDoc = JsonDocument.Parse(okJson);
        okDoc.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);

        // Also execute the second suggested JSON predicate if present (eq: "books")
        if (jsonMatches.Count > 1)
        {
            var suggestedPredicate2 = jsonMatches[1].Value;
            var resp3 = await _fixture.Client.PostAsync(
                $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
                new StringContent($"{{\"where\":{suggestedPredicate2}}}", Encoding.UTF8, "application/json"));

            resp3.StatusCode.Should().Be(HttpStatusCode.OK);
            var okJson3 = await resp3.Content.ReadAsStringAsync();
            using var okDoc3 = JsonDocument.Parse(okJson3);
            okDoc3.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
        }
    }

    [Fact]
    public async Task G5_5_OrderedOperatorOnArray_ExecuteRemedy_ParsedContainsSucceeds()
    {
        // 1. Seed document with array tags & index
        var docId = Guid.CreateVersion7().ToString("N");
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"tags\":[\"electronics\",\"gadgets\"]}", Encoding.UTF8, "application/json"));

        await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(JsonSerializer.Serialize(new
            {
                name = "idx_tags",
                fields = new[] { new { path = "tags", type = "string", isArray = true } }
            }), Encoding.UTF8, "application/json"));

        // 2. Query array field with ordered operator 'gt' -> refused
        var badArrQuery = new { where = new { field = "tags", @operator = "gt", value = "electronics" } };
        var resp1 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(badArrQuery), Encoding.UTF8, "application/json"));

        resp1.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errJson = await resp1.Content.ReadAsStringAsync();
        using var doc1 = JsonDocument.Parse(errJson);
        var remedy = doc1.RootElement.GetProperty("remedy").GetString();
        remedy.Should().NotBeNullOrWhiteSpace();

        // 3. Extract offered operator (e.g. "contains") from remedy
        var offeredOp = ExtractOfferedOperator(remedy);
        offeredOp.Should().NotBeNullOrWhiteSpace();

        var correctedQuery = new { where = new { field = "tags", @operator = offeredOp, value = "electronics" } };
        var resp2 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(correctedQuery), Encoding.UTF8, "application/json"));

        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var okJson = await resp2.Content.ReadAsStringAsync();
        using var okDoc = JsonDocument.Parse(okJson);
        okDoc.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task G5_6_IdNonEqInOperator_ExecuteRemedy_ParsedEqSucceeds()
    {
        // 1. Seed document
        var docId = Guid.CreateVersion7().ToString("N");
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"title\":\"Document 1\"}", Encoding.UTF8, "application/json"));

        // 2. Query id field with unsupported operator 'gt' -> refused
        var badIdQuery = new { where = new { field = "id", @operator = "gt", value = docId } };
        var resp1 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(badIdQuery), Encoding.UTF8, "application/json"));

        resp1.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var errJson = await resp1.Content.ReadAsStringAsync();
        using var doc1 = JsonDocument.Parse(errJson);
        var remedy = doc1.RootElement.GetProperty("remedy").GetString();
        remedy.Should().NotBeNullOrWhiteSpace();

        // 3. Extract offered operator ('eq') from remedy text
        var offeredOp = ExtractOfferedOperator(remedy);
        offeredOp.Should().NotBeNullOrWhiteSpace();

        var correctedQuery = new { where = new { field = "id", @operator = offeredOp, value = docId } };
        var resp2 = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(JsonSerializer.Serialize(correctedQuery), Encoding.UTF8, "application/json"));

        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var okJson = await resp2.Content.ReadAsStringAsync();
        using var okDoc = JsonDocument.Parse(okJson);
        okDoc.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    private static string ExtractOfferedOperator(string remedy)
    {
        // Matches e.g. "Use 'eq'", "Use contains", ""operator":"eq"", "use eq"
        var match = Regex.Match(remedy, @"(?:Use '([^']+)'|Use ([a-z_]+)|""operator""\s*:\s*""([^""]+)""|use ([a-z_]+))", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            for (int i = 1; i <= match.Groups.Count; i++)
            {
                if (match.Groups[i].Success)
                    return match.Groups[i].Value;
            }
        }
        return null;
    }
}


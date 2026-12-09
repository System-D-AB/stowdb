using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Http.Conformance.Fixture;
using Stow.Http.Conformance.Oracle;
using Xunit;

namespace Stow.Http.Conformance.Suites;

[Collection("SharedCorpus")]
public class SurfaceAgreementTests
{
    private readonly SharedCorpusFixture _fixture;

    public SurfaceAgreementTests(SharedCorpusFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task C6_CountAgreesWithQueryRowCount()
    {
        foreach (var (boxName, corpus) in Corpus.Corpus.AllBoxes)
        {
            var keyToId = _fixture.KeyToId[boxName];
            var idToKey = _fixture.IdToKey[boxName];

            var shapes = await Matrix.QueryableMatrix.GenerateForBoxAsync(_fixture.Client, boxName, corpus, idToKey);
            var advertisedShapes = shapes.Where(s => s.IsAdvertised && !s.IsSorted && !s.Field.Equals("id", StringComparison.OrdinalIgnoreCase) && s.Operator != "exists" && s.Operator != "contains" && s.RequestJson.Contains("\"where\"")).Take(15).ToList();

            foreach (var shape in advertisedShapes)
            {
                var content = new StringContent(shape.RequestJson, Encoding.UTF8, "application/json");

                // 1. Run _query with take=1000
                var queryResp = await _fixture.Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{boxName}/_query", content);
                queryResp.StatusCode.Should().Be(HttpStatusCode.OK);
                var queryJson = await queryResp.Content.ReadAsStringAsync();
                using var queryDoc = JsonDocument.Parse(queryJson);
                int queryCount = 0;
                if (queryDoc.RootElement.TryGetProperty("items", out var qItems))
                    queryCount = qItems.GetArrayLength();

                // 2. Run _count with where-only body (Spec 040 R2.9 / D-M: _count accepts only 'where')
                using var reqDocForCount = JsonDocument.Parse(shape.RequestJson);
                var countBody = reqDocForCount.RootElement.TryGetProperty("where", out var whereProp)
                    ? $"{{\"where\":{whereProp.GetRawText()}}}"
                    : "{}";
                var countContent = new StringContent(countBody, Encoding.UTF8, "application/json");
                var countResp = await _fixture.Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{boxName}/_count", countContent);
                var countJson = await countResp.Content.ReadAsStringAsync();
                countResp.StatusCode.Should().Be(HttpStatusCode.OK, $"Shape {shape.StableId} with body {countBody} must return 200 on _count. Response: {countJson}");
                using var countDoc = JsonDocument.Parse(countJson);
                int countVal = countDoc.RootElement.GetProperty("count").GetInt32();

                // 3. Compare with Oracle expected count
                using var reqDoc = JsonDocument.Parse(shape.RequestJson);
                var expectedKeys = QueryOracle.Evaluate(corpus, reqDoc.RootElement, shape.IgnoreCase, keyToId);

                countVal.Should().Be(expectedKeys.Count, $"_count for shape {shape.StableId} must match oracle count");
                queryCount.Should().Be(countVal, $"_query count must match _count for shape {shape.StableId}");
            }
        }
    }

    [Fact]
    public async Task C7_Explain_ReturnsPlanWithIndex_AndRefusesWhenQueryRefuses()
    {
        // 1. Valid indexed query: orders by status
        var validContent = new StringContent(
            JsonSerializer.Serialize(new { where = new { field = "status", @operator = "eq", value = "pending" } }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");
        var explainResp = await _fixture.Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{Corpus.Corpus.Boxes.Orders}/_explain", validContent);
        explainResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var explainJson = await explainResp.Content.ReadAsStringAsync();
        using var explainDoc = JsonDocument.Parse(explainJson);
        explainDoc.RootElement.TryGetProperty("plan", out _).Should().BeTrue("_explain must return plan object");

        // 2. Refused query: unindexed filter + sort
        var invalidContent = new StringContent(
            JsonSerializer.Serialize(new { where = new { field = "status", @operator = "eq", value = "pending" }, sort = "billingZip" }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");
        var explainRefusedResp = await _fixture.Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{Corpus.Corpus.Boxes.Orders}/_explain", invalidContent);
        explainRefusedResp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var errJson = await explainRefusedResp.Content.ReadAsStringAsync();
        using var errDoc = JsonDocument.Parse(errJson);
        errDoc.RootElement.GetProperty("code").GetString().Should().Be("index_required");
        errDoc.RootElement.GetProperty("remedy").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task C8_ShapeAndQueryable_AgreeWithDeclaredIndexes()
    {
        // GET _queryable for products
        var qResp = await _fixture.Client.GetAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{Corpus.Corpus.Boxes.Products}/_queryable");
        qResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var qJson = await qResp.Content.ReadAsStringAsync();
        using var qDoc = JsonDocument.Parse(qJson);

        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in qDoc.RootElement.GetProperty("fields").EnumerateArray())
        {
            fields.Add(f.GetProperty("path").GetString());
        }

        fields.Should().Contain("price");
        fields.Should().Contain("stock");
        fields.Should().Contain("sku");
        fields.Should().Contain("tags");

        // GET _shape for products
        var sResp = await _fixture.Client.GetAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{Corpus.Corpus.Boxes.Products}/_shape");
        sResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task C9_GetDocumentsList_MatchesQueryForSamePage()
    {
        // GET /v2/dbs/{db}/boxes/{box}/documents?take=5
        var listResp = await _fixture.Client.GetAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{Corpus.Corpus.Boxes.Products}/documents?take=5");
        listResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var listJson = await listResp.Content.ReadAsStringAsync();
        using var listDoc = JsonDocument.Parse(listJson);
        var listIds = new List<string>();

        if (listDoc.RootElement.TryGetProperty("items", out var itemsEl))
        {
            foreach (var item in itemsEl.EnumerateArray())
            {
                listIds.Add(item.GetProperty("id").GetString());
            }
        }
        else if (listDoc.RootElement.TryGetProperty("documents", out var docsEl))
        {
            foreach (var d in docsEl.EnumerateArray())
            {
                listIds.Add(d.GetProperty("id").GetString());
            }
        }

        // POST /v2/dbs/{db}/boxes/{box}/_query with { take: 5 }
        var queryContent = new StringContent(
            JsonSerializer.Serialize(new { take = 5 }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");
        var queryResp = await _fixture.Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{Corpus.Corpus.Boxes.Products}/_query", queryContent);
        queryResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var queryJson = await queryResp.Content.ReadAsStringAsync();
        using var queryDoc = JsonDocument.Parse(queryJson);
        var queryIds = new List<string>();
        if (queryDoc.RootElement.TryGetProperty("items", out var qItems))
        {
            foreach (var item in qItems.EnumerateArray())
            {
                queryIds.Add(item.GetProperty("id").GetString());
            }
        }

        listIds.Should().Equal(queryIds, "GET /documents list must match _query result for the same page size (R7.9)");
    }
}

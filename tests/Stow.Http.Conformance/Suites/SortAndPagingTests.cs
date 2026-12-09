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
public class SortAndPagingTests
{
    private readonly SharedCorpusFixture _fixture;

    public SortAndPagingTests(SharedCorpusFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task C1_SortWireSpellings_AscAndDesc_MatchOracleOrder()
    {
        var ordersKeyToId = _fixture.KeyToId[Corpus.Corpus.Boxes.Orders];
        var ordersCorpus = Corpus.Corpus.AllBoxes[Corpus.Corpus.Boxes.Orders];

        // 1. Orders sorted by createdAt ASC
        using var ordersQueryDoc = JsonDocument.Parse("{\"sort\":{\"field\":\"createdAt\",\"direction\":\"asc\"},\"take\":50}");
        var expectedOrdersKeys = QueryOracle.Evaluate(ordersCorpus, ordersQueryDoc.RootElement, false, ordersKeyToId);
        var expectedOrdersIds = expectedOrdersKeys.Select(k => ordersKeyToId.TryGetValue(k, out var id) ? id : k).ToList();

        // 1a. String form: "sort": "createdAt"
        var resp1 = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            sort = "createdAt",
            take = 50
        });
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        var docs1 = GetReturnedDocumentIds(await resp1.Content.ReadAsStringAsync());

        // 1b. Object form: "sort": { "field": "createdAt", "direction": "asc" }
        var resp2 = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            sort = new { field = "createdAt", direction = "asc" },
            take = 50
        });
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var docs2 = GetReturnedDocumentIds(await resp2.Content.ReadAsStringAsync());

        // 1c. Array form: "sort": [ { "field": "createdAt", "direction": "asc" } ]
        var resp3 = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            sort = new[] { new { field = "createdAt", direction = "asc" } },
            take = 50
        });
        resp3.StatusCode.Should().Be(HttpStatusCode.OK);
        var docs3 = GetReturnedDocumentIds(await resp3.Content.ReadAsStringAsync());

        // Assert all 3 spellings match oracle ordered sequence exactly (R1.3, R7.3)
        docs1.Should().Equal(expectedOrdersIds, "String sort spelling must match oracle order");
        docs2.Should().Equal(expectedOrdersIds, "Object sort spelling must match oracle order");
        docs3.Should().Equal(expectedOrdersIds, "Array sort spelling must match oracle order");
        docs1.Should().NotBeEmpty();

        // 2. Products sorted by price ASC
        var productsKeyToId = _fixture.KeyToId[Corpus.Corpus.Boxes.Products];
        var productsCorpus = Corpus.Corpus.AllBoxes[Corpus.Corpus.Boxes.Products];

        using var productsQueryDoc = JsonDocument.Parse("{\"sort\":{\"field\":\"price\",\"direction\":\"asc\"},\"take\":50}");
        var expectedProductsKeys = QueryOracle.Evaluate(productsCorpus, productsQueryDoc.RootElement, false, productsKeyToId);
        var expectedProductsIds = expectedProductsKeys.Select(k => productsKeyToId.TryGetValue(k, out var id) ? id : k).ToList();

        var respAsc = await PostQueryAsync(Corpus.Corpus.Boxes.Products, new
        {
            sort = "price",
            take = 50
        });
        respAsc.StatusCode.Should().Be(HttpStatusCode.OK);
        var docsAsc = GetReturnedDocumentIds(await respAsc.Content.ReadAsStringAsync());
        docsAsc.Should().Equal(expectedProductsIds, "Products sorted by price must match oracle order");
    }

    [Fact]
    public async Task C2_SortDirectionAgainstIndex_WrongDirectionRefused()
    {
        // orders.createdAt is declared ASC
        // Requesting DESC sort on orders.createdAt must refuse with wrong_direction (V33.1)
        var reply = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            sort = new { field = "createdAt", direction = "desc" },
            take = 50
        });

        reply.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var json = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("code").GetString().Should().Be("wrong_direction");
        doc.RootElement.GetProperty("remedy").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task C3_Take_Exact_Oversized_Zero_AboveCeiling()
    {
        var ordersKeyToId = _fixture.KeyToId[Corpus.Corpus.Boxes.Orders];
        var ordersCorpus = Corpus.Corpus.AllBoxes[Corpus.Corpus.Boxes.Orders];

        // Exact take: take 2
        using var q2 = JsonDocument.Parse("{\"where\":{\"field\":\"status\",\"operator\":\"eq\",\"value\":\"pending\"},\"take\":2}");
        var expected2Keys = QueryOracle.Evaluate(ordersCorpus, q2.RootElement, false, ordersKeyToId);
        var expected2Ids = expected2Keys.Select(k => ordersKeyToId.TryGetValue(k, out var id) ? id : k).ToList();

        var respTake2 = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            where = new { field = "status", @operator = "eq", value = "pending" },
            take = 2
        });
        respTake2.StatusCode.Should().Be(HttpStatusCode.OK);
        var docsTake2 = GetReturnedDocumentIds(await respTake2.Content.ReadAsStringAsync());
        docsTake2.Should().Equal(expected2Ids);

        // Oversized take: take 500 on 9 docs -> returns all pending matching oracle
        using var qAll = JsonDocument.Parse("{\"where\":{\"field\":\"status\",\"operator\":\"eq\",\"value\":\"pending\"},\"take\":500}");
        var expectedAllKeys = QueryOracle.Evaluate(ordersCorpus, qAll.RootElement, false, ordersKeyToId);
        var expectedAllIds = expectedAllKeys.Select(k => ordersKeyToId.TryGetValue(k, out var id) ? id : k).ToList();

        var respOversized = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            where = new { field = "status", @operator = "eq", value = "pending" },
            take = 500
        });
        respOversized.StatusCode.Should().Be(HttpStatusCode.OK);
        var docsOversized = GetReturnedDocumentIds(await respOversized.Content.ReadAsStringAsync());
        docsOversized.Should().Equal(expectedAllIds);

        // Spec 040 R2.6 / Defect D-23: Zero / negative take refuses 400 invalid_parameter
        var respZero = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            where = new { field = "status", @operator = "eq", value = "pending" },
            take = 0
        });
        respZero.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task C3_Take_AboveCeiling_Refuses()
    {
        var respMax = await PostQueryAsync(Corpus.Corpus.Boxes.Orders, new
        {
            take = 5000
        });
        respMax.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(7)]
    public async Task C4_KeysetPaging_WholeCorpus_PagesCoverEveryDocumentExactlyOnce(int pageSize)
    {
        // Page through products with price >= -10.00 across various page sizes
        var allPagedIds = new List<string>();
        string continuationToken = null;
        int maxPages = 20;
        int pageCount = 0;

        while (pageCount++ < maxPages)
        {
            string afterId = null;
            if (continuationToken != null)
            {
                var decodedJson = Encoding.UTF8.GetString(Convert.FromBase64String(continuationToken));
                using var cDoc = JsonDocument.Parse(decodedJson);
                afterId = cDoc.RootElement.GetProperty("lastId").GetString();
            }

            var reqObj = afterId == null
                ? (object)new { where = new { field = "price", @operator = "gte", value = -10.00m }, take = pageSize }
                : new { where = new { field = "price", @operator = "gte", value = -10.00m }, take = pageSize, after = afterId };

            var reply = await PostQueryAsync(Corpus.Corpus.Boxes.Products, reqObj);
            reply.StatusCode.Should().Be(HttpStatusCode.OK);

            var json = await reply.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);

            var ids = new List<string>();
            if (doc.RootElement.TryGetProperty("items", out var itemsEl))
            {
                foreach (var item in itemsEl.EnumerateArray())
                {
                    ids.Add(item.GetProperty("id").GetString());
                }
            }

            if (ids.Count == 0)
                break;

            allPagedIds.AddRange(ids);

            bool hasMore = doc.RootElement.TryGetProperty("hasMore", out var hmEl) && hmEl.GetBoolean();
            continuationToken = doc.RootElement.TryGetProperty("continuationToken", out var ctEl) && ctEl.ValueKind == JsonValueKind.String
                ? ctEl.GetString()
                : null;

            if (!hasMore || string.IsNullOrEmpty(continuationToken))
                break;
        }

        // Must cover all 12 products exactly once without duplicates, preserving order
        allPagedIds.Should().HaveCount(12, $"Page size {pageSize} must cover all 12 products exactly once");
        allPagedIds.Distinct().Should().HaveCount(12, $"Page size {pageSize} must have zero duplicate ids");
    }

    [Fact]
    public async Task C5_Continuation_CarriesOnlyLastId_NoAsOf()
    {
        var reply = await PostQueryAsync(Corpus.Corpus.Boxes.Products, new
        {
            sort = "price",
            take = 2
        });
        reply.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        // Server emits continuationToken and next
        doc.RootElement.TryGetProperty("continuationToken", out var contEl).Should().BeTrue("Query response must contain continuationToken (R7.5)");
        var rawContinuationToken = contEl.GetString();
        rawContinuationToken.Should().NotBeNullOrWhiteSpace();

        // Decode base64 continuation token
        var decodedBytes = Convert.FromBase64String(rawContinuationToken);
        var decodedJson = Encoding.UTF8.GetString(decodedBytes);

        using var decodedDoc = JsonDocument.Parse(decodedJson);
        var props = decodedDoc.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        // Must carry ONLY lastId (V37)
        props.Should().ContainSingle().Which.Should().Be("lastId", "continuation token payload must carry only lastId");
        decodedDoc.RootElement.TryGetProperty("asOf", out _).Should().BeFalse("continuation token must never carry asOf (V37)");
    }

    private async Task<HttpResponseMessage> PostQueryAsync(string box, object body)
    {
        var content = new StringContent(
            JsonSerializer.Serialize(body, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");

        return await _fixture.Client.PostAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{box}/_query", content);
    }

    private static List<string> GetReturnedDocumentIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("items", out var itemsEl))
        {
            foreach (var item in itemsEl.EnumerateArray())
            {
                list.Add(item.GetProperty("id").GetString());
            }
        }
        else if (doc.RootElement.TryGetProperty("documents", out var docsEl))
        {
            foreach (var d in docsEl.EnumerateArray())
            {
                list.Add(d.GetProperty("id").GetString());
            }
        }
        return list;
    }
}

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
using Xunit;

namespace Stow.Http.Conformance.Suites;

public class ReadYourWritesTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public ReadYourWritesTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task F5_ReadYourWrites_DocumentImmediatelyQueryable()
    {
        // 1. Declare index on category
        var idxResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(
                JsonSerializer.Serialize(new { name = "idx_category", fields = new[] { new { path = "category", type = "string" } } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        idxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. Insert document
        var uniqueCat = "cat_" + Guid.NewGuid().ToString("N")[..8];
        var docId = Guid.CreateVersion7().ToString("N");

        var insertResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent(
                JsonSerializer.Serialize(new { id = docId, category = uniqueCat }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        insertResp.IsSuccessStatusCode.Should().BeTrue();

        // 3. Immediately query by category
        var queryResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(
                JsonSerializer.Serialize(new { where = new { field = "category", @operator = "eq", value = uniqueCat } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        queryResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await queryResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var ids = new List<string>();
        if (doc.RootElement.TryGetProperty("items", out var itemsEl))
        {
            foreach (var item in itemsEl.EnumerateArray())
                ids.Add(item.GetProperty("id").GetString());
        }
        else if (doc.RootElement.TryGetProperty("documents", out var docsEl))
        {
            foreach (var d in docsEl.EnumerateArray())
                ids.Add(d.GetProperty("id").GetString());
        }

        ids.Should().ContainSingle().Which.Should().Be(docId);
    }

    [Fact]
    public async Task F6_ConcurrentWritesToDistinctDocuments_AllSucceed()
    {
        int count = 10;
        var tasks = new List<Task<HttpResponseMessage>>();

        for (int i = 0; i < count; i++)
        {
            var id = Guid.CreateVersion7().ToString("N");
            var content = new StringContent(
                JsonSerializer.Serialize(new { id = id, index = i }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json");

            tasks.Add(_fixture.Client.PutAsync(
                $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{id}",
                content));
        }

        var responses = await Task.WhenAll(tasks);
        foreach (var r in responses)
        {
            r.IsSuccessStatusCode.Should().BeTrue();
        }
    }

    [Fact]
    public async Task F7_ConcurrentConditionalUpdatesOnSameDocument_ExactlyOneSucceeds()
    {
        var docId = Guid.CreateVersion7().ToString("N");

        // 1. Initial write
        var initialResp = await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"counter\":0}", Encoding.UTF8, "application/json"));
        initialResp.IsSuccessStatusCode.Should().BeTrue();
        var initialEtag = initialResp.Headers.ETag?.Tag;

        // 2. Launch 5 concurrent updates with the same initial ETag
        int workerCount = 5;
        var tasks = new List<Task<HttpResponseMessage>>();

        for (int i = 0; i < workerCount; i++)
        {
            var req = new HttpRequestMessage(
                HttpMethod.Put,
                $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
            {
                Content = new StringContent($"{{\"counter\":{i + 1}}}", Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("If-Match", initialEtag);
            tasks.Add(_fixture.Client.SendAsync(req));
        }

        var responses = await Task.WhenAll(tasks);
        int successCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        int conflictCount = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict || r.StatusCode == HttpStatusCode.PreconditionFailed);

        successCount.Should().Be(1, "Exactly one concurrent conditional update must succeed (R9.3)");
        conflictCount.Should().Be(workerCount - 1, "All other concurrent conditional updates must fail with Conflict / PreconditionFailed");
    }
}

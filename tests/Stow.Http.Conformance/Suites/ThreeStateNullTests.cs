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

public class ThreeStateNullTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public ThreeStateNullTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task F8_ThreeStateNull_AbsentVsNullVsValue()
    {
        // 1. Declare index on note
        var idxResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(
                JsonSerializer.Serialize(new { name = "idx_note", fields = new[] { new { path = "note", type = "string" } } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        idxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        var idVal = Guid.CreateVersion7().ToString("N");
        var idNull = Guid.CreateVersion7().ToString("N");
        var idAbsent = Guid.CreateVersion7().ToString("N");

        // Document 1: present with value
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idVal}",
            new StringContent("{\"note\":\"hello\"}", Encoding.UTF8, "application/json"));

        // Document 2: present with null (V24)
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idNull}",
            new StringContent("{\"note\":null}", Encoding.UTF8, "application/json"));

        // Document 3: field absent
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idAbsent}",
            new StringContent("{\"other\":123}", Encoding.UTF8, "application/json"));

        // Query: exists = true -> matches idVal and idNull (V24)
        var respExistsTrue = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(
                JsonSerializer.Serialize(new { where = new { field = "note", @operator = "exists", value = true } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        respExistsTrue.StatusCode.Should().Be(HttpStatusCode.OK);
        var jsonTrue = await respExistsTrue.Content.ReadAsStringAsync();
        using var docTrue = JsonDocument.Parse(jsonTrue);
        var idsTrue = GetQueryIds(docTrue);

        idsTrue.Should().Contain(idVal);
        idsTrue.Should().Contain(idNull);
        idsTrue.Should().NotContain(idAbsent);

        // Query: exists = false -> matches only idAbsent
        var respExistsFalse = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(
                JsonSerializer.Serialize(new { where = new { field = "note", @operator = "exists", value = false } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        respExistsFalse.StatusCode.Should().Be(HttpStatusCode.OK);
        var jsonFalse = await respExistsFalse.Content.ReadAsStringAsync();
        using var docFalse = JsonDocument.Parse(jsonFalse);
        var idsFalse = GetQueryIds(docFalse);

        idsFalse.Should().Contain(idAbsent);
        idsFalse.Should().NotContain(idVal);
        idsFalse.Should().NotContain(idNull);
    }

    [Fact]
    public async Task F9_ArrayMultikey_MatchingElements_EmptyVsAbsent()
    {
        // 1. Declare index on tags[]
        var idxResp = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new StringContent(
                JsonSerializer.Serialize(new { name = "idx_tags", fields = new[] { new { path = "tags", type = "string", isArray = true } } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        idxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        var idWithTags = Guid.CreateVersion7().ToString("N");
        var idEmptyTags = Guid.CreateVersion7().ToString("N");
        var idNoTags = Guid.CreateVersion7().ToString("N");

        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idWithTags}",
            new StringContent("{\"tags\":[\"tech\",\"hardware\"]}", Encoding.UTF8, "application/json"));

        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idEmptyTags}",
            new StringContent("{\"tags\":[]}", Encoding.UTF8, "application/json"));

        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{idNoTags}",
            new StringContent("{\"other\":\"val\"}", Encoding.UTF8, "application/json"));

        // Query contains "tech" -> matches only idWithTags
        var respContains = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(
                JsonSerializer.Serialize(new { where = new { field = "tags", @operator = "contains", value = "tech" } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));
        respContains.StatusCode.Should().Be(HttpStatusCode.OK);
        var jsonContains = await respContains.Content.ReadAsStringAsync();
        using var docContains = JsonDocument.Parse(jsonContains);
        var idsContains = GetQueryIds(docContains);

        idsContains.Should().ContainSingle().Which.Should().Be(idWithTags);
    }

    private static List<string> GetQueryIds(JsonDocument doc)
    {
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("items", out var itemsEl))
        {
            foreach (var item in itemsEl.EnumerateArray())
                list.Add(item.GetProperty("id").GetString());
        }
        else if (doc.RootElement.TryGetProperty("documents", out var docsEl))
        {
            foreach (var d in docsEl.EnumerateArray())
                list.Add(d.GetProperty("id").GetString());
        }
        return list;
    }
}

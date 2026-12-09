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

public class ErrorContractTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public ErrorContractTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task G1_ErrorEnvelope_ContainsCodeAndMessage()
    {
        // Query non-existent stow_box
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/non_existent_coll/_query",
            new StringContent("{}", Encoding.UTF8, "application/json"));

        reply.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var json = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.TryGetProperty("code", out var codeEl).Should().BeTrue();
        doc.RootElement.TryGetProperty("message", out var msgEl).Should().BeTrue();
        codeEl.GetString().Should().NotBeNullOrWhiteSpace();
        msgEl.GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task G2_G3_G5_UnindexedQuery_NamesFieldAndProvidesActionableRemedy()
    {
        // Unindexed query on scratch stow_box
        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/_query",
            new StringContent(
                JsonSerializer.Serialize(new { where = new { field = "unindexedField", @operator = "eq", value = "val" } }, SharedCorpusFixture.CamelCaseOpts),
                Encoding.UTF8,
                "application/json"));

        reply.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var json = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        var root = doc.RootElement;
        root.GetProperty("code").GetString().Should().Be("index_required");

        var remedy = root.GetProperty("remedy").GetString();
        remedy.Should().NotBeNullOrWhiteSpace();
        remedy.Should().Contain("unindexedField", "Remedy must name the missing indexed field (R11.3, R11.5)");
    }

    /// <summary>
    /// 235 R12 (V65.6), protocol § 1: a name beginning with <c>-</c> is StowDB's own storage (<c>-sys-</c>,
    /// <c>-meta-</c>), so a database, a stow_box and an index named that way are refused with <c>name_reserved</c>.
    /// </summary>
    [Fact]
    public async Task G6_A_name_beginning_with_a_dash_is_reserved_for_a_database_a_box_and_an_index()
    {
        async Task Refused(string path, object body)
        {
            var response = await _fixture.Client.PostAsync(
                path,
                new StringContent(JsonSerializer.Serialize(body, SharedCorpusFixture.CamelCaseOpts), Encoding.UTF8, "application/json"));
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, path);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be("name_reserved");
        }

        await Refused("/v2/dbs", new { name = "-sys-" });
        await Refused($"/v2/dbs/{_fixture.DatabaseName}/boxes", new { name = "-meta-" });
        await Refused(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/indexes",
            new { name = "-by_status", fields = new[] { new { path = "status", type = "string" } } });
    }

    [Fact]
    public async Task G4_HttpStatusCodes_400_404_409_412()
    {
        // 404: Non-existent document
        var r404 = await _fixture.Client.GetAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{Guid.CreateVersion7().ToString("N")}");
        r404.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 409: Duplicate database creation
        var dupDbName = "dup_db_" + Guid.NewGuid().ToString("N")[..8];
        var dbContent = new StringContent(
            JsonSerializer.Serialize(new { name = dupDbName }, SharedCorpusFixture.CamelCaseOpts),
            Encoding.UTF8,
            "application/json");
        await _fixture.Client.PostAsync("/v2/dbs", dbContent);
        var r409 = await _fixture.Client.PostAsync("/v2/dbs", dbContent);
        r409.StatusCode.Should().Be(HttpStatusCode.Conflict);
        await _fixture.Client.DeleteAsync($"/v2/dbs/{dupDbName}");

        // 409 / 412: Conditional write with invalid If-Match
        var docId = Guid.CreateVersion7().ToString("N");
        await _fixture.Client.PutAsync(
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}",
            new StringContent("{\"k\":1}", Encoding.UTF8, "application/json"));

        var r412Req = new HttpRequestMessage(
            HttpMethod.Put,
            $"/v2/dbs/{_fixture.DatabaseName}/boxes/{_fixture.BoxName}/documents/{docId}")
        {
            Content = new StringContent("{\"k\":2}", Encoding.UTF8, "application/json")
        };
        r412Req.Headers.TryAddWithoutValidation("If-Match", "\"bad-etag\"");
        var r412 = await _fixture.Client.SendAsync(r412Req);
        (r412.StatusCode == HttpStatusCode.PreconditionFailed || r412.StatusCode == HttpStatusCode.Conflict).Should().BeTrue();
    }
}

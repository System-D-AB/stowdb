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
using ClientIndexKind = Stow.Client.IndexKind;
using ClientIndexState = Stow.Client.IndexState;
using ClientStowId = Stow.Client.StowId;

namespace Stow.Http.Conformance.Suites;

/// <summary>
/// Spec 008 R6: the client and the server declare the types that cross the wire separately, each its own copy, and
/// the wire is the only contract between them. These tests hold the client's copies to what a running server sends
/// and accepts, value by value, so a value one side has and the other lacks fails here and names the value.
///
/// The server's answers are read as raw JSON, never through the client's parsing, because the client turns a value
/// it does not recognise into a default and would hide exactly the drift these tests exist to find.
/// </summary>
public class ClientTypeAgreementTests : IClassFixture<ScratchBoxFixture>
{
    private readonly ScratchBoxFixture _fixture;

    public ClientTypeAgreementTests(ScratchBoxFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task The_id_rule_is_the_same_on_both_sides()
    {
        var db = _fixture.DatabaseName;
        var box = "agree_id_" + Suffix();
        (await PostJson($"/v2/dbs/{db}/boxes", new { name = box })).StatusCode.Should().Be(HttpStatusCode.Created);

        // An id the server makes is one the client accepts, in the same canonical form.
        var created = await PostJson($"/v2/dbs/{db}/boxes/{box}/documents", new { v = 1 });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        using var reply = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var serverId = reply.RootElement.GetProperty("id").GetString()!;
        ClientStowId.TryParse(serverId, out var parsed).Should().BeTrue("the server's id must be a UUIDv7 the client reads");
        parsed.ToString().Should().Be(serverId);

        // An id that is not a UUIDv7 is refused by both.
        var v4 = Guid.NewGuid();
        ClientStowId.TryParse(v4.ToString(), out _).Should().BeFalse();
        (await PutJson($"/v2/dbs/{db}/boxes/{box}/documents/{v4:N}", new { v = 1 })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "the server refuses what the client refuses");
    }

    [Fact]
    public async Task IndexKind_and_state_parse()
    {
        var db = _fixture.DatabaseName;
        var box = "agree_ix_" + Suffix();
        (await PostJson($"/v2/dbs/{db}/boxes", new { name = box })).StatusCode
            .Should().Be(HttpStatusCode.Created);
        for (var i = 0; i < 3; i++)
        {
            (await PostJson($"/v2/dbs/{db}/boxes/{box}/documents",
                new { status = "s" + i, total = i, code = "c" + i, tags = new[] { "a", "b" + i } })).IsSuccessStatusCode
                .Should().BeTrue();
        }

        var declared = new Dictionary<string, ClientIndexKind>();
        foreach (var kind in Enum.GetValues<ClientIndexKind>())
        {
            var name = "ix_" + kind.ToString().ToLowerInvariant();
            object body = kind switch
            {
                ClientIndexKind.Range => new { name, kind = "range", fields = new[] { new { path = "total", type = "number" } } },
                ClientIndexKind.Unique => new { name, kind = "unique", fields = new[] { new { path = "code", type = "string" } } },
                ClientIndexKind.Compound => new
                {
                    name,
                    kind = "compound",
                    fields = new[] { new { path = "status", type = "string" }, new { path = "total", type = "number" } },
                },
                ClientIndexKind.Multikey => new { name, kind = "multikey", fields = new[] { new { path = "tags[]", type = "string" } } },
                _ => new { name, kind = kind.ToString().ToLowerInvariant(), fields = new[] { new { path = "status", type = "string" } } },
            };
            var response = await PostJson($"/v2/dbs/{db}/boxes/{box}/indexes?wait=true", body);
            response.IsSuccessStatusCode.Should().BeTrue(
                $"the client's IndexKind.{kind} must be declarable: {await response.Content.ReadAsStringAsync()}");
            declared[name] = kind;
        }

        using var doc = JsonDocument.Parse(await _fixture.Client.GetStringAsync($"/v2/dbs/{db}/boxes/{box}/indexes"));
        var definitions = doc.RootElement.GetProperty("indexes").EnumerateArray().ToList();
        foreach (var definition in definitions)
        {
            var name = definition.GetProperty("name").GetString();
            var kind = definition.GetProperty("kind").GetString();
            var state = definition.GetProperty("state").GetString();

            Enum.TryParse<ClientIndexKind>(kind, ignoreCase: true, out var parsedKind).Should().BeTrue(
                $"index '{name}' has kind '{kind}', which the client's IndexKind must name");
            Enum.TryParse<ClientIndexState>(state, ignoreCase: true, out _).Should().BeTrue(
                $"index '{name}' has state '{state}', which the client's IndexState must name");
            if (declared.TryGetValue(name!, out var expected))
            {
                parsedKind.Should().Be(expected, $"index '{name}' was declared as {expected} and must be reported as such");
            }
        }
        definitions.Select(d => d.GetProperty("name").GetString()).Should().Contain(declared.Keys);
    }

    [Fact]
    public async Task StowId_spellings()
    {
        var db = _fixture.DatabaseName;

        var guidBox = "agree_guid_" + Suffix();
        (await PostJson($"/v2/dbs/{db}/boxes", new { name = guidBox })).StatusCode
            .Should().Be(HttpStatusCode.Created);
        var guid = Guid.CreateVersion7();
        (await PutJson($"/v2/dbs/{db}/boxes/{guidBox}/documents/{guid:D}", new { v = 1 })).IsSuccessStatusCode
            .Should().BeTrue();
        var canonical = ClientStowId.From(guid).ToString();
        foreach (var spelling in new[] { guid.ToString("D"), guid.ToString("N"), guid.ToString("B"), guid.ToString("D").ToUpperInvariant() })
        {
            var id = await ReadId($"/v2/dbs/{db}/boxes/{guidBox}/documents/{Uri.EscapeDataString(spelling)}");
            id.Should().Be(canonical, $"the spelling '{spelling}' names the same document, in the client's canonical form");
            ClientStowId.Parse(spelling).ToString().Should().Be(canonical, $"the client reads '{spelling}' as the same id");
        }
    }

    private async Task<string> ReadId(string path)
    {
        var response = await _fixture.Client.GetAsync(path);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {path}");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var body = doc.RootElement.TryGetProperty("document", out var inner) ? inner : doc.RootElement;
        var idElement = body.TryGetProperty("Id", out var upper) ? upper : body.GetProperty("id");
        return idElement.ValueKind == JsonValueKind.Number ? idElement.GetRawText() : idElement.GetString()!;
    }

    private Task<HttpResponseMessage> PostJson(string path, object body) =>
        _fixture.Client.PostAsync(path, Json(body));

    private Task<HttpResponseMessage> PutJson(string path, object body) =>
        _fixture.Client.PutAsync(path, Json(body));

    private static StringContent Json(object body) =>
        new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Index.Conformance.Fixture;
using Stow.Index.Conformance.Generators;
using Xunit;

namespace Stow.Index.Conformance.Suites;

/// <summary>
/// 038 Group C — the declaration input space lands in exactly two buckets (R1.2): accepted and
/// observable, or refused by name with a remedy. No third bucket (R1.3): no 5xx, no accepted
/// declaration the product cannot honour, no refusal without a remedy. Refusals that name a
/// corrective action are retried with it applied (R1.4), and no refusal leaks engine internals
/// (R1.5).
/// </summary>
[Collection("IndexConformance")]
[Trait("Dimension", "Declaration")]
public sealed class DeclarationMatrixTests : IAsyncLifetime
{
    private readonly IndexFixture _fixture;
    private readonly List<string> _createdIndexes = new();
    private const string Coll = "decl_matrix";

    public DeclarationMatrixTests(IndexFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        await ScratchBox.CreateAsync(_fixture.Client, IndexFixture.DatabaseName, Coll);
    }

    public async Task DisposeAsync()
    {
        foreach (var name in _createdIndexes)
        {
            await _fixture.Client.DeleteAsync(
                $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{Coll}/indexes/{name}");
        }
        await ScratchBox.DropAsync(_fixture.Client, IndexFixture.DatabaseName, Coll);
    }

    private async Task<HttpResponseMessage> DeclareAsync(string json)
        => await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{Coll}/indexes",
            new StringContent(json, Encoding.UTF8, "application/json"));

    // The floor (R2.4 applied to the declaration dimension): a generator that silently produces
    // fewer cases turns the suite green by testing less.
    [Fact]
    public void Generator_Floor()
    {
        DeclarationSpace.AllCases.Count.Should().BeGreaterOrEqualTo(28,
            "the declaration space must not shrink silently (038 R2.4)");
    }

    [Fact]
    public async Task DeclarationSpace_TwoBuckets_NoThird()
    {
        foreach (var c in DeclarationSpace.AllCases)
        {
            var reply = await DeclareAsync(c.Json);
            var body = await reply.Content.ReadAsStringAsync();

            ((int)reply.StatusCode).Should().BeLessThan(500,
                $"case '{c.Id}': a declaration is client input — never 5xx (038 R1.3): {body}");

            if (c.Expected.Kind == ExpectedKind.Accepted)
            {
                reply.StatusCode.Should().Be(HttpStatusCode.Created,
                    $"case '{c.Id}' must be accepted: {body}");
                _createdIndexes.Add(ExtractName(c.Json));

                // R1.2 — an accepted declaration is observable, describing what was declared.
                var get = await _fixture.Client.GetAsync(
                    $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{Coll}/indexes/{ExtractName(c.Json)}");
                get.StatusCode.Should().Be(HttpStatusCode.OK, $"case '{c.Id}': GET /indexes/{{name}}");

                // C6 / R5.3 — slot is never published, in any state. A slot is reassignable
                // (V33.2); a client that persisted one would be silently wrong.
                var getBody = await get.Content.ReadAsStringAsync();
                getBody.Should().NotContain("\"slot\"", $"case '{c.Id}': slot must never reach the wire");
            }
            else
            {
                ((int)reply.StatusCode).Should().BeGreaterOrEqualTo(400).And.BeLessThan(500,
                    $"case '{c.Id}'");

                using var doc = JsonDocument.Parse(body);
                var code = doc.RootElement.TryGetProperty("code", out var codeEl) ? codeEl.GetString() : null;
                var message = doc.RootElement.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : null;
                var field = doc.RootElement.TryGetProperty("field", out var fEl) ? fEl.GetString() : null;
                var remedy = doc.RootElement.TryGetProperty("remedy", out var rEl) ? rEl.GetString() : null;

                code.Should().Be(c.Expected.ErrorCode, $"case '{c.Id}': refusal code");
                message.Should().NotBeNullOrWhiteSpace($"case '{c.Id}': refusal must name the problem");
                remedy.Should().NotBeNullOrWhiteSpace($"case '{c.Id}': refusal must carry a remedy (R1.3)");

                if (c.Expected.NamedElement != null)
                {
                    field.Should().Contain(c.Expected.NamedElement, $"case '{c.Id}': refusal must name the element");
                }

                // R1.5 — no storage-engine text, constraint names, physical tables, statements or hex keys.
                body.Should().NotContain("Crystal").And.NotContain("INTEG_").And.NotContain("RDB$")
                    .And.NotContain("unsuccessful metadata update").And.NotContain("x'",
                        because: $"case '{c.Id}': refusals name fields and remedies, not internals");
            }
        }
    }

    // R1.4 — the remedy is executed: apply the corrective action the refusal names and re-declare;
    // the retry must succeed. Three refusal classes with machine-shaped remedies.
    [Fact]
    public async Task Remedies_WhenExecuted_FixTheDeclaration()
    {
        // 1. Missing name → the remedy says to send a "name"; add one and retry.
        var noName = await DeclareAsync("""{"fields":[{"path":"rem_x","type":"string"}]}""");
        noName.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var noNameBody = await noName.Content.ReadAsStringAsync();
        noNameBody.Should().Contain("name");
        var fixedName = await DeclareAsync("""{"name":"ix_rem_name","fields":[{"path":"rem_x","type":"string"}]}""");
        fixedName.StatusCode.Should().Be(HttpStatusCode.Created, "executing the remedy (add a name) must fix the declaration");
        _createdIndexes.Add("ix_rem_name");

        // 2. type "banana" → the remedy lists the accepted types; take one and retry.
        var banana = await DeclareAsync("""{"name":"ix_rem_type","fields":[{"path":"rem_y","type":"banana"}]}""");
        banana.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var bananaBody = await banana.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(bananaBody))
        {
            doc.RootElement.GetProperty("remedy").GetString().Should().Contain("string",
                "the remedy must list the accepted types");
        }
        var fixedType = await DeclareAsync("""{"name":"ix_rem_type","fields":[{"path":"rem_y","type":"string"}]}""");
        fixedType.StatusCode.Should().Be(HttpStatusCode.Created, "executing the remedy (a listed type) must fix the declaration");
        _createdIndexes.Add("ix_rem_type");

        // 3. direction "sideways" → the remedy names asc/desc; parse one out and retry.
        var sideways = await DeclareAsync("""{"name":"ix_rem_dir","direction":"sideways","fields":[{"path":"rem_z","type":"string"}]}""");
        sideways.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var sidewaysBody = await sideways.Content.ReadAsStringAsync();
        using var sDoc = JsonDocument.Parse(sidewaysBody);
        var remedy = sDoc.RootElement.GetProperty("remedy").GetString();
        var dirMatch = Regex.Match(remedy, "\"(asc|desc)\"", RegexOptions.IgnoreCase);
        dirMatch.Success.Should().BeTrue("the direction remedy must name a valid direction");
        var fixedDir = await DeclareAsync($$"""{"name":"ix_rem_dir","direction":"{{dirMatch.Groups[1].Value}}","fields":[{"path":"rem_z","type":"string"}]}""");
        fixedDir.StatusCode.Should().Be(HttpStatusCode.Created, "executing the remedy (a named direction) must fix the declaration");
        _createdIndexes.Add("ix_rem_dir");
    }

    // R3.6 over the wire: mixed_types is reachable through the declaration surface (037 C7 at
    // engine level; here the HTTP shape of the refusal).
    [Fact]
    public async Task MixedTypes_Refused422_OverTheWire()
    {
        var first = await DeclareAsync("""{"name":"ix_mix_a","fields":[{"path":"mix_p","type":"string"}]}""");
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        _createdIndexes.Add("ix_mix_a");

        var second = await DeclareAsync("""{"name":"ix_mix_b","fields":[{"path":"mix_p","type":"number"}]}""");
        second.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var body = await second.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("code").GetString().Should().Be("mixed_types");
        doc.RootElement.GetProperty("field").GetString().Should().Be("mix_p");
        doc.RootElement.GetProperty("remedy").GetString().Should().NotBeNullOrWhiteSpace();
    }

    private static string ExtractName(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("name").GetString();
    }
}

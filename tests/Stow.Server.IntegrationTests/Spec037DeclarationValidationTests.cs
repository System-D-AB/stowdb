using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 037 Group C — malformed index declarations refuse by name (R3), with a remedy (R1.4
/// heritage), no storage text on the wire (R3.8), and no half-declared index left behind (R3/C1).
/// </summary>
public sealed class Spec037DeclarationValidationTests
{
    private static async Task<(StowLocal Stow, HttpClient Client)> NewServerAsync()
    {
        var stow = await StowLocal.StartAsync();
        var client = stow.CreateClient();
        var box = await client.PostAsync("/v2/dbs/default/boxes",
            new StringContent("""{"name":"c"}""", Encoding.UTF8, "application/json"));
        box.IsSuccessStatusCode.Should().BeTrue(await box.Content.ReadAsStringAsync());
        return (stow, client);
    }

    private static Task<HttpResponseMessage> DeclareAsync(HttpClient client, string json)
        => client.PostAsync("/v2/dbs/default/boxes/c/indexes",
            new StringContent(json, Encoding.UTF8, "application/json"));

    private static async Task<(string Code, string Field, string Remedy, string Body)> ReadErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;
        var field = doc.RootElement.TryGetProperty("field", out var f) ? f.GetString() : null;
        var remedy = doc.RootElement.TryGetProperty("remedy", out var r) ? r.GetString() : null;
        return (code, field, remedy, body);
    }

    // R3.1 — missing name (was HTTP 500, defect D-3).
    [Fact]
    public async Task C2_MissingName_Refuses400_NamingName_WithRemedy()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        var response = await DeclareAsync(client, """{"fields":[{"path":"status","type":"string"}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (code, field, remedy, _) = await ReadErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("name");
        remedy.Should().NotBeNullOrWhiteSpace();
    }

    // R3.2 — field without a path (was HTTP 500, defect D-4).
    [Fact]
    public async Task C3_MissingPath_Refuses400_NamingPath_WithRemedy()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        var response = await DeclareAsync(client, """{"name":"ix_x","fields":[{"type":"string"}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (code, field, remedy, _) = await ReadErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Contain("path");
        remedy.Should().NotBeNullOrWhiteSpace();
    }

    // R3.3 — "banana" used to be accepted and republished on _queryable (defect D-5).
    [Fact]
    public async Task C4_TypeBanana_Refuses400_ListingAcceptedTypes()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        var response = await DeclareAsync(client, """{"name":"ix_x","fields":[{"path":"x","type":"banana"}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (code, _, remedy, body) = await ReadErrorAsync(response);
        code.Should().Be("invalid_parameter");
        body.Should().Contain("string").And.Contain("number").And.Contain("boolean").And.Contain("timestamp");
        remedy.Should().NotBeNullOrWhiteSpace();
    }

    // R3.3b — synonyms stay accepted and are normalised to the canonical family on _queryable (R4.2).
    [Fact]
    public async Task C4b_TypeSynonyms_Refused_ByName()
    {
        // Spec 011 R3.2 reverses 037 R4.2: a declared type has one name. A synonym is refused, naming the accepted ones.
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        foreach (var (name, path, type) in new[] { ("ix_a", "a", "decimal"), ("ix_b", "b", "bool"), ("ix_c", "c", "datetime") })
        {
            var response = await DeclareAsync(client, $$"""{"name":"{{name}}","fields":[{"path":"{{path}}","type":"{{type}}"}]}""");
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var (code, field, remedy, _) = await ReadErrorAsync(response);
            code.Should().Be("invalid_parameter");
            field.Should().Be(path);
            remedy.Should().Contain("string, number, boolean, timestamp, guid");
        }
    }

    // R3.4 — "sideways" used to be accepted and silently ascending (defect D-6).
    [Fact]
    public async Task C5_DirectionSideways_Refuses400_ListingDirections()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        var response = await DeclareAsync(client, """{"name":"ix_x","direction":"sideways","fields":[{"path":"x","type":"string"}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (code, _, remedy, body) = await ReadErrorAsync(response);
        code.Should().Be("invalid_parameter");
        body.Should().Contain("asc").And.Contain("desc");
        remedy.Should().NotBeNullOrWhiteSpace();

        (await DeclareAsync(client, """{"name":"ix_ok","direction":"DESC","fields":[{"path":"x","type":"string"}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.Created, "direction parsing stays case-insensitive");
    }

    // R3.5 — (x, x) is a duplicate column and would emit a duplicate side-table row.
    [Fact]
    public async Task C6_DuplicatePathInCompound_Refuses400()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        var response = await DeclareAsync(client,
            """{"name":"ix_dup","fields":[{"path":"x","type":"string"},{"path":"x","type":"string"}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (code, field, remedy, _) = await ReadErrorAsync(response);
        code.Should().Be("invalid_parameter");
        field.Should().Be("x");
        remedy.Should().NotBeNullOrWhiteSpace();
    }

    // R3.6 — mixed_types used to exist as a code with no path to reach it.
    [Fact]
    public async Task C7_MixedTypes_AcrossIndexes_Refuses422()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        (await DeclareAsync(client, """{"name":"ix_str","fields":[{"path":"x","type":"string"}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await DeclareAsync(client, """{"name":"ix_num","fields":[{"path":"x","type":"number"}]}""");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var (code, field, remedy, _) = await ReadErrorAsync(response);
        code.Should().Be("mixed_types");
        field.Should().Be("x");
        remedy.Should().NotBeNullOrWhiteSpace();

        // The same type on a second index is not mixed.
        (await DeclareAsync(client, """{"name":"ix_dec","fields":[{"path":"y","type":"number"}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        (await DeclareAsync(client, """{"name":"ix_dec2","fields":[{"path":"y","type":"number"}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // R3.8 — a unique violation must not leak storage names, exception types or hex keys (D-11).
    [Fact]
    public async Task C8_UniqueViolation_LeaksNoStorageText()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        (await DeclareAsync(client, """{"name":"ix_u","unique":true,"fields":[{"path":"u","type":"string"}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.Created);

        (await client.PostAsync("/v2/dbs/default/boxes/c/documents",
            new StringContent("""{"u":"x"}""", Encoding.UTF8, "application/json")))
            .IsSuccessStatusCode.Should().BeTrue();

        var dup = await client.PostAsync("/v2/dbs/default/boxes/c/documents",
            new StringContent("""{"u":"x"}""", Encoding.UTF8, "application/json"));

        dup.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await dup.Content.ReadAsStringAsync();
        body.Should().NotContain("Crystal").And.NotContain("Exception")
            .And.NotContain("C1_").And.NotContain("x'",
                "the refusal names the problem, never the engine's internals (037 R3.8)");
    }

    // C1 — a refusal leaves no half-declared index behind (parsing runs before DDL).
    [Fact]
    public async Task C1_RefusedDeclaration_LeavesNothingBehind()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        await DeclareAsync(client, """{"fields":[{"path":"status","type":"string"}]}""");      // 400 no name
        await DeclareAsync(client, """{"name":"ix_bad","fields":[{"path":"x","type":"banana"}]}"""); // 400 type

        var list = await client.GetStringAsync("/v2/dbs/default/boxes/c/indexes");
        using var doc = JsonDocument.Parse(list);
        var arr = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement
            : doc.RootElement.GetProperty("indexes");
        arr.GetArrayLength().Should().Be(0, "a refused declaration must not leave a half-declared index (037 C1)");
    }

    // C10 / decision D-E — an isArray path crossing a JSON array without the [] marker refuses
    // at the write instead of silently extracting nothing.
    [Fact]
    public async Task C10_NestedArrayTraversal_WriteRefusesByname()
    {
        var server = await NewServerAsync();
        await using var stow = server.Stow;
        using var client = server.Client;

        // Declaration is schemaless, so it is accepted...
        (await DeclareAsync(client, """{"name":"ix_items_tags","fields":[{"path":"items.tags","type":"string","isArray":true}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.Created);

        // ...but a document where the path actually crosses an array refuses by name.
        var response = await client.PostAsync("/v2/dbs/default/boxes/c/documents",
            new StringContent("""{"items":[{"tags":["x"]}]}""", Encoding.UTF8, "application/json"));
        ((int)response.StatusCode).Should().BeGreaterOrEqualTo(400).And.BeLessThan(500);
        var (code, _, remedy, _) = await ReadErrorAsync(response);
        code.Should().NotBeNullOrWhiteSpace();
        remedy.Should().NotBeNullOrWhiteSpace();

        // The legitimate shape — object path into an array — keeps working.
        (await DeclareAsync(client, """{"name":"ix_meta_tags","fields":[{"path":"meta.tags","type":"string","isArray":true}]}"""))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var ok = await client.PostAsync("/v2/dbs/default/boxes/c/documents",
            new StringContent("""{"meta":{"tags":["x"]}}""", Encoding.UTF8, "application/json"));
        ok.IsSuccessStatusCode.Should().BeTrue(await ok.Content.ReadAsStringAsync());
    }
}

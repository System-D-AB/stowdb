using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Validates: v2-006 C3, R4.4, and V24.**
///
/// The distinction these assert — `null` means present-and-null, `remove` means absent — is
/// invisible in the document body alone, because both look like "no useful value". It is
/// visible in *index membership*, which is why V24 exists and why these tests check the
/// document shape rather than a status code.
///
/// **This is deliberately unlike RFC 7386 JSON Merge Patch**, where `null` deletes. Merge Patch
/// is the convention most developers carry, so someone will send `{"set":{"status":null}}`
/// expecting removal and instead *add* the document to the status index — with no error.
/// </summary>
public sealed class PatchSemanticsTests
{
    private static StringContent Json(string body)
        => new(body, Encoding.UTF8, "application/json");

    // Test keys as UUIDv7 ids (spec 010; see TestIds).
    private static readonly string One = TestIds.Of("1");
    private static readonly string Missing = TestIds.Of("999");
    private static readonly string Two = TestIds.Of("2");

    private static async Task<(StowLocal Stow, HttpClient Client, string Path)> SetupAsync(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient(), $"/v2/dbs/default/boxes/{box}/documents");
    }

    [Fact]
    public async Task Set_with_null_leaves_the_field_present_and_null()
    {
        var (stow, client, path) = await SetupAsync("patch_null");
        await using var _ = stow;
        using var __ = client;

        await client.PutAsync($"{path}/{One}", Json("""{"status":"active","total":10}"""));

        using var patch = await client.PatchAsync($"{path}/{One}", Json("""{"set":{"status":null}}"""));
        patch.StatusCode.Should().Be(HttpStatusCode.OK);

        var after = await (await client.GetAsync($"{path}/{One}")).Content.ReadAsStringAsync();

        after.Should().Contain("\"status\":null",
            "V24: a null in 'set' means present-and-null, so the field keeps its index entry");
        after.Should().Contain("\"total\":10", "untouched fields survive a patch");
    }

    [Fact]
    public async Task Remove_makes_the_field_absent_entirely()
    {
        var (stow, client, path) = await SetupAsync("patch_remove");
        await using var _ = stow;
        using var __ = client;

        await client.PutAsync($"{path}/{One}", Json("""{"status":"active","total":10}"""));

        using var patch = await client.PatchAsync($"{path}/{One}", Json("""{"remove":["status"]}"""));
        patch.StatusCode.Should().Be(HttpStatusCode.OK);

        var after = await (await client.GetAsync($"{path}/{One}")).Content.ReadAsStringAsync();

        after.Should().NotContain("status",
            "'remove' means absent — not null — so the field leaves the index entirely");
        after.Should().Contain("\"total\":10");
    }

    /// <summary>
    /// The two are different operations producing different documents. Asserting them together
    /// is the point: read separately, each looks like "the value went away".
    /// </summary>
    [Fact]
    public async Task Null_and_remove_produce_different_documents()
    {
        var (stow, client, path) = await SetupAsync("patch_contrast");
        await using var _ = stow;
        using var __ = client;

        await client.PutAsync($"{path}/{One}", Json("""{"status":"active"}"""));
        await client.PutAsync($"{path}/{Two}", Json("""{"status":"active"}"""));

        await client.PatchAsync($"{path}/{One}", Json("""{"set":{"status":null}}"""));
        await client.PatchAsync($"{path}/{Two}", Json("""{"remove":["status"]}"""));

        var nulled = await (await client.GetAsync($"{path}/{One}")).Content.ReadAsStringAsync();
        var removed = await (await client.GetAsync($"{path}/{Two}")).Content.ReadAsStringAsync();

        nulled.Should().NotBe(removed,
            "if these produced the same document, V24's distinction would not exist and every "
            + "query on 'status' would answer differently than the protocol promises");
    }

    [Fact]
    public async Task Set_adds_a_field_that_was_absent()
    {
        var (stow, client, path) = await SetupAsync("patch_add");
        await using var _ = stow;
        using var __ = client;

        await client.PutAsync($"{path}/{One}", Json("""{"total":10}"""));
        await client.PatchAsync($"{path}/{One}", Json("""{"set":{"status":"new"}}"""));

        var after = await (await client.GetAsync($"{path}/{One}")).Content.ReadAsStringAsync();
        after.Should().Contain("\"status\":\"new\"").And.Contain("\"total\":10");
    }

    [Fact]
    public async Task Patching_a_missing_document_is_404()
    {
        var (stow, client, path) = await SetupAsync("patch_404");
        await using var _ = stow;
        using var __ = client;

        using var response = await client.PatchAsync($"{path}/{TestIds.Of("99")}", Json("""{"set":{"a":1}}"""));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}

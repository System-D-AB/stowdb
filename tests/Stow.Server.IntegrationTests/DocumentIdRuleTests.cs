using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Every document id is a UUIDv7** (spec 010 R1). Any standard UUID spelling names the same document and is stored in
/// the 32-hex form; anything else, including a UUID of another version, is refused rather than stored under a key nobody
/// could address the same way twice.
/// </summary>
public sealed class DocumentIdRuleTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Client, string Path)> SetupAsync(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient(), $"/v2/dbs/default/boxes/{box}/documents");
    }

    /// <summary>Braces, casing and hyphenation all resolve to one document rather than several.</summary>
    [Fact]
    public async Task Ids_are_canonicalised_across_wire_formats()
    {
        var (stow, client, path) = await SetupAsync("guid_canon");
        await using var _ = stow;
        using var __ = client;

        const string lower = "0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b";
        const string upper = "0193A1B2-C3D4-7E5F-8A9B-0C1D2E3F4A5B";
        const string unhyphenated = "0193a1b2c3d47e5f8a9b0c1d2e3f4a5b";

        await client.PutAsync($"{path}/{lower}", Json("""{"v":1}"""));

        using var readUpper = await client.GetAsync($"{path}/{upper}");
        readUpper.StatusCode.Should().Be(HttpStatusCode.OK);
        using var readBraced = await client.GetAsync($"{path}/{Uri.EscapeDataString("{" + lower + "}")}");
        readBraced.StatusCode.Should().Be(HttpStatusCode.OK);
        using var readUnhyphenated = await client.GetAsync($"{path}/{unhyphenated}");
        readUnhyphenated.StatusCode.Should().Be(HttpStatusCode.OK);

        (await readUnhyphenated.Content.ReadAsStringAsync()).Should().Contain($"\"id\":\"{unhyphenated}\"");
    }

    [Fact]
    public async Task An_id_that_is_not_a_uuid_is_refused()
    {
        var (stow, client, path) = await SetupAsync("not_uuid");
        await using var _ = stow;
        using var __ = client;

        using var response = await client.PutAsync($"{path}/SKU-001", Json("""{"v":1}"""));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("invalid_parameter");
        body.Should().Contain("UUIDv7", "the refusal must say what a valid id looks like");
    }

    [Fact]
    public async Task A_uuid_of_another_version_is_refused()
    {
        var (stow, client, path) = await SetupAsync("v4_ids");
        await using var _ = stow;
        using var __ = client;

        using var put = await client.PutAsync($"{path}/{Guid.NewGuid():N}", Json("""{"v":1}"""));
        put.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await put.Content.ReadAsStringAsync()).Should().Contain("not version 7").And.Contain("Guid.CreateVersion7()");

        using var post = await client.PostAsync(path, Json($$"""{"id":"{{Guid.NewGuid()}}","v":1}"""));
        post.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_stow_box_is_created_with_a_name_only()
    {
        var (stow, client, _) = await SetupAsync("unused");
        await using var _s = stow;
        using var __ = client;

        using var withType = await client.PostAsync("/v2/dbs/default/boxes", Json("""{"name":"typed","idType":"Long"}"""));
        withType.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await withType.Content.ReadAsStringAsync()).Should().Contain("idType");

        using var named = await client.PostAsync("/v2/dbs/default/boxes", Json("""{"name":"named"}"""));
        named.StatusCode.Should().Be(HttpStatusCode.Created);
        (await named.Content.ReadAsStringAsync()).Should().NotContain("idType");
    }
}

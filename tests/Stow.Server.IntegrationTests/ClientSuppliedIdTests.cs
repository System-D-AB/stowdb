using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Client-supplied ids on insert are accepted, and a duplicate is refused loudly.**
///
/// That second half is what makes the first half safe: a `POST` carrying an id the stow_box
/// already holds must fail rather than overwrite, or a retried request after a timeout silently
/// destroys the original document.
/// </summary>
public sealed class ClientSuppliedIdTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Client, string Path)> SetupAsync(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient(), $"/v2/dbs/default/boxes/{box}/documents");
    }

    /// <summary>A JavaScript client generating its own UUID is a first-class case, not a fallback.</summary>
    [Fact]
    public async Task An_insert_carrying_a_client_generated_id_is_accepted()
    {
        var (stow, client, path) = await SetupAsync("client_ids");
        await using var _ = stow;
        using var __ = client;

        const string id = "0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b";

        using var created = await client.PostAsync(path, Json($$"""{"id":"{{id}}","name":"Widget"}"""));
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Headers.Location!.ToString().Should().EndWith(Guid.Parse(id).ToString("N"));

        (await (await client.GetAsync($"{path}/{id}")).Content.ReadAsStringAsync())
            .Should().Contain("Widget");
    }

    /// <summary>
    /// The property that makes client ids safe — and the reason a retried request cannot
    /// destroy the document it was retrying.
    /// </summary>
    [Fact]
    public async Task Inserting_the_same_id_twice_is_refused_and_does_not_overwrite()
    {
        var (stow, client, path) = await SetupAsync("dupe_ids");
        await using var _ = stow;
        using var __ = client;
        var id = Guid.CreateVersion7().ToString("N");

        await client.PostAsync(path, Json($$"""{"id":"{{id}}","name":"original"}"""));

        using var second = await client.PostAsync(path, Json($$"""{"id":"{{id}}","name":"replacement"}"""));

        second.IsSuccessStatusCode.Should().BeFalse(
            "a second insert of an existing id must fail — a retried POST after a timeout would "
            + "otherwise silently replace the document it was retrying");

        (await (await client.GetAsync($"{path}/{id}")).Content.ReadAsStringAsync())
            .Should().Contain("original").And.NotContain("replacement");
    }
}

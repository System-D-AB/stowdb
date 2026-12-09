using System;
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
/// **`id` is a rule, not a convention.** Every stored document carries its own id, equal to the
/// key it lives under, whether the client supplied it or the server generated it.
///
/// The failure this prevents is quiet and total: with the id only in the key, a document read
/// back cannot say what it is, so a client deserialising into `record Product(Guid Id, …)` gets
/// `Guid.Empty` for every row — in lists, in exports, and in any cache keyed by the document.
///
/// Since spec 010 every id is a UUIDv7 written as a string named exactly `id`.
/// </summary>
public sealed class DocumentIdentityTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<(StowLocal Stow, HttpClient Client, string Path)> SetupAsync(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient(), $"/v2/dbs/default/boxes/{box}/documents");
    }

    private static string NewId() => Guid.CreateVersion7().ToString("N");

    [Fact]
    public async Task A_server_generated_id_is_written_into_the_document()
    {
        var (stow, client, path) = await SetupAsync("gen_ids");
        await using var _ = stow;
        using var __ = client;

        using var created = await client.PostAsync(path, Json("""{"name":"Widget"}"""));
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        var location = created.Headers.Location!.ToString();
        var body = await (await client.GetAsync(location)).Content.ReadAsStringAsync();

        using var doc = JsonDocument.Parse(body);
        doc.RootElement.TryGetProperty("id", out var id).Should().BeTrue(
            "a document the server gave an id to must carry that id — otherwise the client that "
            + "just created it cannot tell which document it got back");
        doc.RootElement.TryGetProperty("Id", out var pascal).Should().BeFalse("the id has one spelling, 'id' (spec 010 R1.3)");
        location.Should().EndWith(id.GetString());
        Guid.Parse(id.GetString()!).Version.Should().Be(7);
    }

    [Fact]
    public async Task An_id_from_the_address_is_written_into_the_document()
    {
        var (stow, client, path) = await SetupAsync("put_ids");
        await using var _ = stow;
        using var __ = client;
        var id = NewId();

        using var put = await client.PutAsync($"{path}/{id}", Json("""{"name":"Widget"}"""));
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await (await client.GetAsync($"{path}/{id}")).Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("id").GetString().Should().Be(id);
    }

    [Fact]
    public async Task A_body_with_a_mismatched_id_is_refused_and_the_store_is_unchanged()
    {
        var (stow, client, path) = await SetupAsync("mismatch_ids");
        await using var _ = stow;
        using var __ = client;
        var (address, other) = (NewId(), NewId());

        using var put = await client.PutAsync($"{path}/{address}", Json($$"""{"id":"{{other}}","name":"Widget"}"""));
        put.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await (await client.GetAsync($"{path}/{address}")).Content.ReadAsStringAsync())
            .Should().Contain("not_found");
        (await (await client.GetAsync($"{path}/{other}")).Content.ReadAsStringAsync())
            .Should().Contain("not_found");
    }

    [Fact]
    public async Task A_body_with_a_matching_id_is_accepted_and_canonicalised()
    {
        var (stow, client, path) = await SetupAsync("matching_ids");
        await using var _ = stow;
        using var __ = client;
        var guid = Guid.CreateVersion7();

        using var put = await client.PutAsync($"{path}/{guid:N}", Json($$"""{"id":"{{guid.ToString("D").ToUpperInvariant()}}","name":"Widget"}"""));
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await (await client.GetAsync($"{path}/{guid:N}")).Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("id").GetString().Should().Be(guid.ToString("N"));
    }

    [Fact]
    public async Task An_id_that_is_not_a_string_is_refused_not_coerced()
    {
        var (stow, client, path) = await SetupAsync("wrong_type_ids");
        await using var _ = stow;
        using var __ = client;

        using var post = await client.PostAsync(path, Json("""{"id":42,"name":"Widget"}"""));
        post.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await post.Content.ReadAsStringAsync()).Should().Contain("invalid_parameter");
    }

    [Theory]
    [InlineData("Id")]
    [InlineData("ID")]
    public async Task Another_spelling_of_the_id_is_refused(string spelling)
    {
        var (stow, client, path) = await SetupAsync("spelled_ids");
        await using var _ = stow;
        using var __ = client;

        using var post = await client.PostAsync(path, Json($$"""{"{{spelling}}":"{{NewId()}}","name":"Widget"}"""));
        post.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await post.Content.ReadAsStringAsync();
        body.Should().Contain("invalid_parameter").And.Contain($"\"field\":\"{spelling}\"");
    }
}

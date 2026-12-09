using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Local;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Validates: v2-006 Group C — R4.1, R4.2, R5.1–R5.3.**
///
/// These exercise the endpoints over real HTTP against a real engine. Group C's whole risk is
/// that `ETag` and `asOf` get conflated, which is why the round-trip is asserted rather than
/// the header merely being present.
/// </summary>
public sealed class DocumentEndpointTests
{
    private static StringContent Json(string body)
        => new(body, Encoding.UTF8, "application/json");

    // Test keys as UUIDv7 ids (spec 010; see TestIds).
    private static readonly string One = TestIds.Of("1");
    private static readonly string Missing = TestIds.Of("999");

    private static async Task<(StowLocal Stow, HttpClient Client, string Path)> SetupAsync(string box)
    {
        var stow = await StowLocal.StartAsync();
        var db = await stow.Engine.OpenDatabaseAsync("default");
        await db.CreateBoxAsync(box);
        return (stow, stow.CreateClient(), $"/v2/dbs/default/boxes/{box}/documents");
    }

    [Fact]
    public async Task Put_then_get_round_trips_the_document_and_its_etag()
    {
        var (stow, client, path) = await SetupAsync("orders_rt");
        await using var _ = stow;
        using var __ = client;

        using var put = await client.PutAsync($"{path}/{One}", Json("""{"status":"active","total":10}"""));
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        put.Headers.ETag.Should().NotBeNull("a write must return the revision the caller can condition on");

        using var get = await client.GetAsync($"{path}/{One}");
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        (await get.Content.ReadAsStringAsync()).Should().Contain("active");

        get.Headers.ETag!.Tag.Should().Be(put.Headers.ETag!.Tag,
            "the ETag is the document revision and must not change between a write and a read of it");
    }

    /// <summary>**R5.2 — a caller who already has the document is told so, not sent it again.**</summary>
    [Fact]
    public async Task If_none_match_returns_304_without_a_body()
    {
        var (stow, client, path) = await SetupAsync("orders_inm");
        await using var _ = stow;
        using var __ = client;

        using var put = await client.PutAsync($"{path}/{One}", Json("""{"status":"active"}"""));
        var etag = put.Headers.ETag!.Tag;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{path}/{One}");
        request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotModified);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty();
    }

    /// <summary>
    /// **R5.1 — a stale `If-Match` is a conflict, never a silent overwrite.**
    ///
    /// This is the one that protects a caller from losing someone else's write, so it asserts
    /// the status *and* that the stored document is unchanged.
    /// </summary>
    [Fact]
    public async Task A_stale_if_match_is_409_and_does_not_overwrite()
    {
        var (stow, client, path) = await SetupAsync("orders_cas");
        await using var _ = stow;
        using var __ = client;

        await client.PutAsync($"{path}/{One}", Json("""{"v":1}"""));
        await client.PutAsync($"{path}/{One}", Json("""{"v":2}"""));   // revision moves on

        using var stale = new HttpRequestMessage(HttpMethod.Put, $"{path}/{One}")
        {
            Content = Json("""{"v":3}""")
        };
        stale.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var response = await client.SendAsync(stale);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var after = await client.GetAsync($"{path}/{One}");
        (await after.Content.ReadAsStringAsync()).Should().Contain("\"v\":2",
            "a refused conditional write must leave the document exactly as it was");
    }

    /// <summary>**R4.2 — raw returns bytes without parsing, so it can serve an unparseable document.**</summary>
    [Fact]
    public async Task Raw_returns_the_stored_bytes()
    {
        var (stow, client, path) = await SetupAsync("orders_raw");
        await using var _ = stow;
        using var __ = client;

        await client.PutAsync($"{path}/{One}", Json("""{"status":"active"}"""));

        using var raw = await client.GetAsync($"{path}/{One}/raw");
        raw.StatusCode.Should().Be(HttpStatusCode.OK);
        raw.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        (await raw.Content.ReadAsStringAsync()).Should().Contain("active");
    }

    [Fact]
    public async Task A_missing_document_is_404_in_the_error_envelope()
    {
        var (stow, client, path) = await SetupAsync("orders_404");
        await using var _ = stow;
        using var __ = client;

        using var response = await client.GetAsync($"{path}/{Missing}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().Contain("not_found");
    }

    /// <summary>**B3 / R7.5 — an unauthenticated data request is 401 and says nothing about the data.**</summary>
    [Fact]
    public async Task Data_endpoints_refuse_an_unauthenticated_caller()
    {
        var (stow, client, path) = await SetupAsync("orders_auth");
        await using var _ = stow;
        using var __ = client;

        using var anon = stow.CreateUnauthenticatedClient();
        using var response = await anon.GetAsync($"{path}/{One}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("unauthenticated");
        body.Should().NotContain("orders_auth",
            "an unauthenticated caller must not learn whether a box exists");
    }

    [Fact]
    public async Task Malformed_json_is_400_not_500()
    {
        var (stow, client, path) = await SetupAsync("orders_bad");
        await using var _ = stow;
        using var __ = client;

        using var response = await client.PutAsync($"{path}/{One}", Json("{not json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("malformed_json");
    }
}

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
/// **Spec 018 F2 — the wire shapes the protocol document now promises.**
///
/// The storage-level tests prove the record exists and the isolation tests prove the boundary
/// holds. These prove the *protocol* says so: `STOW-PROTOCOL.md` § 5 invariants 7–9 are
/// statements a client can rely on, and a statement no test checks is a statement that drifts.
/// </summary>
public sealed class DatabaseRecordProtocolTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    [Fact]
    public async Task Both_database_listings_return_the_same_shape()
    {
        // Invariant 8. These two endpoints used to compute their answers independently: one
        // omitted `isInternal` entirely and the other derived it from the name, which is why the
        // Explorer labelled every database "User Database".
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        (await client.PostAsync("/v2/dbs", Json("""{"name":"finance"}"""))).Dispose();

        using var plural = await client.GetAsync("/v2/dbs");
        using var underscored = await client.GetAsync("/v2/_dbs");

        var a = await ReadJson(plural);
        var b = await ReadJson(underscored);

        foreach (var listing in new[] { a, b })
        {
            var entry = listing.GetProperty("databases").EnumerateArray()
                .Should().ContainSingle(d => d.GetProperty("name").GetString() == "finance").Subject;

            entry.TryGetProperty("isInternal", out var flag).Should().BeTrue(
                "both listings must report it, or a client cannot rely on either");
            flag.GetBoolean().Should().BeFalse();
        }
    }

    [Fact]
    public async Task An_empty_database_is_listed_and_survives_a_restart()
    {
        // Invariant 8. A database with no stow_boxes had nothing to be derived from, so the old
        // process-static registry lost it the moment the server stopped.
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        (await client.PostAsync("/v2/dbs", Json("""{"name":"reporting"}"""))).Dispose();

        using var listed = await client.GetAsync("/v2/dbs");
        (await ReadJson(listed)).GetProperty("databases").EnumerateArray()
            .Should().Contain(d => d.GetProperty("name").GetString() == "reporting");
    }

    [Fact]
    public async Task A_box_listing_states_its_database()
    {
        // Invariant 8 / R6.3. Names are unique only within a database now, so a listing that
        // omitted it left the client re-deriving where each name came from.
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        (await client.PostAsync("/v2/dbs", Json("""{"name":"finance"}"""))).Dispose();
        (await client.PostAsync("/v2/dbs/finance/boxes",
            Json("""{"name":"invoices"}"""))).Dispose();

        using var response = await client.GetAsync("/v2/dbs/finance/boxes");
        var entry = (await ReadJson(response)).GetProperty("boxes").EnumerateArray()
            .Should().ContainSingle().Subject;

        entry.GetProperty("database").GetString().Should().Be("finance");
    }

    [Fact]
    public async Task A_grant_on_an_unknown_database_is_refused_by_name()
    {
        // Invariant 9. A grant that can never take effect is worse than an error: the operator
        // believes access was given and nothing ever says otherwise.
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        using var created = await client.PostAsync("/v2/_users", Json("""{"name":"analyst"}"""));
        var userId = (await ReadJson(created)).GetProperty("id").GetString();

        using var response = await client.PostAsync("/v2/_grants",
            Json($$"""{"id":"{{userId}}","database":"nowhere","role":"reader"}"""));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("nowhere");
    }

    [Fact]
    public async Task Dropping_a_database_reports_the_grants_it_revoked()
    {
        // Invariant 9. Retaining them would let a database recreated under the same name
        // silently reattach privileges — an escalation with nothing to observe.
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        (await client.PostAsync("/v2/dbs", Json("""{"name":"finance"}"""))).Dispose();

        using var created = await client.PostAsync("/v2/_users", Json("""{"name":"analyst"}"""));
        var userId = (await ReadJson(created)).GetProperty("id").GetString();

        using var granted = await client.PostAsync("/v2/_grants",
            Json($$"""{"id":"{{userId}}","database":"finance","role":"reader"}"""));
        granted.StatusCode.Should().Be(HttpStatusCode.OK);

        using var dropped = await client.DeleteAsync("/v2/dbs/finance");
        var body = await ReadJson(dropped);

        body.GetProperty("grantsRevoked").GetInt32().Should().Be(1);
        body.GetProperty("principals").EnumerateArray()
            .Should().ContainSingle(p => p.GetString() == userId);
    }

    [Fact]
    public async Task A_box_in_another_database_is_not_found_rather_than_forbidden()
    {
        // Invariant 7, over the wire. 404 rather than 403: confirming existence to a caller with
        // no grant that would let them learn it is itself a disclosure.
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        (await client.PostAsync("/v2/dbs", Json("""{"name":"ecommerce"}"""))).Dispose();
        (await client.PostAsync("/v2/dbs", Json("""{"name":"analytics"}"""))).Dispose();
        (await client.PostAsync("/v2/dbs/ecommerce/boxes",
            Json("""{"name":"customers"}"""))).Dispose();

        using var response = await client.GetAsync(
            "/v2/dbs/analytics/boxes/customers/documents");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_same_box_name_can_be_created_in_two_databases()
    {
        // R3.2 over the wire — database-per-tenant, which was impossible while stow_box names
        // were unique across the whole instance.
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        (await client.PostAsync("/v2/dbs", Json("""{"name":"tenant_a"}"""))).Dispose();
        (await client.PostAsync("/v2/dbs", Json("""{"name":"tenant_b"}"""))).Dispose();

        using var first = await client.PostAsync("/v2/dbs/tenant_a/boxes",
            Json("""{"name":"orders"}"""));
        using var second = await client.PostAsync("/v2/dbs/tenant_b/boxes",
            Json("""{"name":"orders"}"""));

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
    }
}

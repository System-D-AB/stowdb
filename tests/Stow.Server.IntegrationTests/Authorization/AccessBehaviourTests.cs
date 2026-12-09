using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using static Stow.Server.IntegrationTests.Authorization.AuthorizationFixture;

namespace Stow.Server.IntegrationTests.Authorization;

/// <summary>
/// Spec 231 R2.1, R2.3, R3.3, R4: an ungranted database is invisible; lists show only the caller's databases; a batch
/// needs writer only when it writes; grants act on the next request; the last admin cannot be removed. Each test has
/// its own server, because several change grants.
/// </summary>
public sealed class AccessBehaviourTests : IAsyncLifetime
{
    private readonly AuthorizationFixture _fixture = new();

    public Task InitializeAsync() => _fixture.InitializeAsync();

    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task An_ungranted_database_answers_exactly_like_a_missing_one()
    {
        using var reader = _fixture.As("reader");
        var ungranted = await reader.GetAsync($"/v2/dbs/{Other}/boxes");
        var missing = await _fixture.Admin.GetAsync($"/v2/dbs/{Other}-missing/boxes");

        ungranted.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ungranted.Content.ReadAsStringAsync()).Should().Be(
            (await missing.Content.ReadAsStringAsync()).Replace($"{Other}-missing", Other),
            "nothing in the answer may tell the caller the database exists");
    }

    [Fact]
    public async Task Lists_show_only_the_callers_databases()
    {
        using var reader = _fixture.As("reader");
        var mine = await reader.GetStringAsync("/v2/dbs");
        mine.Should().Contain($"\"{Shop}\"").And.NotContain($"\"{Other}\"");

        using var nobody = _fixture.As("nobody");
        (await nobody.GetStringAsync("/v2/dbs")).Should().NotContain($"\"{Shop}\"").And.NotContain($"\"{Other}\"");

        var all = await _fixture.Admin.GetStringAsync("/v2/dbs");
        all.Should().Contain($"\"{Shop}\"").And.Contain($"\"{Other}\"");
    }

    [Fact]
    public async Task A_batch_of_gets_needs_reader_and_a_batch_that_writes_needs_writer_and_writes_nothing_when_refused()
    {
        var batch = $"/v2/dbs/{Shop}/boxes/{Box}/documents/_batch";
        using var reader = _fixture.As("reader");
        (await reader.PostAsync(batch, Json($$"""{"get":["{{_fixture.ShopDocumentId}}"]}"""))).StatusCode.Should().Be(HttpStatusCode.OK);

        var refused = await reader.PostAsync(batch, Json($$"""{"get":["{{_fixture.ShopDocumentId}}"],"save":[{"status":"sneaky"}]}"""));
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var count = await _fixture.Admin.PostAsync($"/v2/dbs/{Shop}/boxes/{Box}/_count", Json("""{"where":{"status":"sneaky"}}"""));
        (await count.Content.ReadAsStringAsync()).Should().Contain("\"count\":0", "a refused batch applies nothing");

        using var writer = _fixture.As("writer");
        (await writer.PostAsync(batch, Json("""{"save":[{"status":"ok"}]}"""))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_new_user_reaches_nothing_until_granted_and_a_revocation_acts_on_the_next_request()
    {
        await Must(_fixture.Admin.PostAsync("/v2/_users", Json("""{"name":"late","secret":"late-secret"}""")));
        using var late = _fixture.Server.CreateUnauthenticatedClient();
        late.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "stow_late_late-secret");
        var query = $"/v2/dbs/{Shop}/boxes/{Box}/_query";

        (await late.PostAsync(query, Json("{}"))).StatusCode.Should().Be(HttpStatusCode.NotFound, "a new user has no grants (V56)");

        await Must(_fixture.Admin.PostAsync("/v2/_grants", Json("""{"id":"late","database":"shop","role":"reader"}""")));
        (await late.PostAsync(query, Json("{}"))).StatusCode.Should().Be(HttpStatusCode.OK, "a grant acts on the next request");

        await Must(_fixture.Admin.DeleteAsync("/v2/_grants/late/shop"));
        (await late.PostAsync(query, Json("{}"))).StatusCode.Should().Be(HttpStatusCode.NotFound, "a revocation acts on the next request");

        await Must(_fixture.Admin.PostAsync("/v2/_grants", Json("""{"id":"late","database":"shop","role":"reader"}""")));
        await Must(_fixture.Admin.DeleteAsync("/v2/_users/late"));
        (await late.PostAsync(query, Json("{}"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a deleted user's token stops working at once");
    }

    [Theory]
    [InlineData("""{"id":"reader","database":"*","role":"reader"}""", "role")]
    [InlineData("""{"id":"reader","database":"shop","role":"admin"}""", "database")]
    [InlineData("""{"id":"reader","database":"shop","role":"superuser"}""", null)]
    public async Task Invalid_grants_are_refused(string body, string field)
    {
        var response = await _fixture.Admin.PostAsync("/v2/_grants", Json(body));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        if (field is not null)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            json.RootElement.GetProperty("field").GetString().Should().Be(field);
        }
    }

    [Fact]
    public async Task The_last_server_admin_cannot_be_revoked_or_deleted()
    {
        var admins = _fixture.Server.AuthCatalog.ListCredentials();
        foreach (var credential in admins)
        {
            if (credential.ToPrincipal().IsAdmin && credential.Id != "admin")
            {
                await Must(_fixture.Admin.DeleteAsync($"/v2/_grants/{credential.Id}/*"));
            }
        }

        (await _fixture.Admin.DeleteAsync("/v2/_grants/admin/*")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await _fixture.Admin.DeleteAsync("/v2/_users/admin")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await Must(_fixture.Admin.PostAsync("/v2/_grants", Json("""{"id":"owner","database":"*","role":"admin"}""")));
        (await _fixture.Admin.DeleteAsync("/v2/_grants/admin/*")).StatusCode.Should().Be(HttpStatusCode.OK, "with another admin, it can");
    }
}

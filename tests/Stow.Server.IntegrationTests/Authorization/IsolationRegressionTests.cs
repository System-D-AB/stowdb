using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using static Stow.Server.IntegrationTests.Authorization.AuthorizationFixture;

namespace Stow.Server.IntegrationTests.Authorization;

/// <summary>
/// Spec 231 R7.3. The seven attempts measured on 2026-10-07, when no request path authorized: a <c>reader</c> on
/// <c>shop</c> got <c>2xx</c> for every one. Each is its own test on its own server, so a failure here cannot damage
/// another test. Written red before enforcement.
/// </summary>
public sealed class IsolationRegressionTests : IAsyncLifetime
{
    private readonly AuthorizationFixture _fixture = new();

    public Task InitializeAsync() => _fixture.InitializeAsync();

    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_reader_cannot_write_a_document()
    {
        using var reader = _fixture.As("reader");
        (await StatusAsync(reader.PostAsync($"/v2/dbs/{Shop}/boxes/{Box}/documents", Json("""{"status":"x"}""")))).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_reader_cannot_create_a_box()
    {
        using var reader = _fixture.As("reader");
        (await StatusAsync(reader.PostAsync($"/v2/dbs/{Shop}/boxes", Json("""{"name":"evil"}""")))).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_user_cannot_read_a_database_it_has_no_grant_on()
    {
        using var reader = _fixture.As("reader");
        (await StatusAsync(reader.PostAsync($"/v2/dbs/{Other}/boxes/{Box}/_query", Json("{}")))).Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_user_cannot_write_a_database_it_has_no_grant_on()
    {
        using var reader = _fixture.As("reader");
        (await StatusAsync(reader.PostAsync($"/v2/dbs/{Other}/boxes/{Box}/documents", Json("""{"status":"x"}""")))).Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_user_cannot_drop_a_database()
    {
        using var reader = _fixture.As("reader");
        (await StatusAsync(reader.DeleteAsync($"/v2/dbs/{Other}"))).Should().Be(HttpStatusCode.Forbidden);
        (await StatusAsync(_fixture.Admin.GetAsync($"/v2/dbs/{Other}/boxes"))).Should().Be(HttpStatusCode.OK, "the database must still exist");
    }

    [Fact]
    public async Task A_user_cannot_grant_itself_admin()
    {
        using var reader = _fixture.As("reader");
        (await StatusAsync(reader.PostAsync("/v2/_grants", Json("""{"id":"reader","database":"*","role":"admin"}""")))).Should().Be(HttpStatusCode.Forbidden);
        (await StatusAsync(reader.DeleteAsync($"/v2/dbs/{Other}"))).Should().Be(HttpStatusCode.Forbidden, "the grant must not have taken");
    }

    [Fact]
    public async Task A_user_cannot_create_users()
    {
        using var reader = _fixture.As("reader");
        (await StatusAsync(reader.PostAsync("/v2/_users", Json("""{"name":"eve","secret":"pw"}""")))).Should().Be(HttpStatusCode.Forbidden);
    }
}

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
/// Validates: v2-006 Group F — R8.1–R8.6, F1–F7 (Admin endpoints).
/// </summary>
public sealed class AdminEndpointTests
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Database_and_box_lifecycle_admin_endpoints()
    {
        var stow = await StowLocal.StartAsync();
        await using var _ = stow;
        using var client = stow.CreateClient();

        using var createDbResp = await client.PostAsync("/v2/dbs", Json("""{"name":"finance"}"""));
        createDbResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 2. List databases
        using var listDbResp = await client.GetAsync("/v2/dbs");
        listDbResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dbBody = await listDbResp.Content.ReadAsStringAsync();
        dbBody.Should().Contain("finance");

        // 3. Create stow_box
        using var createCollResp = await client.PostAsync("/v2/dbs/finance/boxes", Json("""{"name":"invoices"}"""));
        createCollResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 4. List stow_boxes
        using var listCollResp = await client.GetAsync("/v2/dbs/finance/boxes");
        listCollResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var boxBody = await listCollResp.Content.ReadAsStringAsync();
        boxBody.Should().Contain("invoices");

        // 5. Create index
        var idxPayload = """
        {
            "name": "idx_amount",
            "kind": "equality",
            "fields": [{ "path": "amount", "type": "number" }]
        }
        """;
        using var createIdxResp = await client.PostAsync("/v2/dbs/finance/boxes/invoices/indexes", Json(idxPayload));
        createIdxResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // 6. Refuse more than one array field per index (F4)
        var badIdxPayload = """
        {
            "name": "idx_bad_arrays",
            "kind": "Multikey",
            "fields": [
                { "path": "tags", "type": "string", "isArray": true },
                { "path": "categories", "type": "string", "isArray": true }
            ]
        }
        """;
        using var badIdxResp = await client.PostAsync("/v2/dbs/finance/boxes/invoices/indexes", Json(badIdxPayload));
        badIdxResp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 7. Users & Grants (F6)
        using var createUserResp = await client.PostAsync("/v2/_users", Json("""{"name":"reporter"}"""));
        createUserResp.StatusCode.Should().Be(HttpStatusCode.Created);

        using var listUsersResp = await client.GetAsync("/v2/_users");
        listUsersResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var usersBody = await listUsersResp.Content.ReadAsStringAsync();
        usersBody.Should().Contain("reporter");

        // 8. Backup (F7, spec 005): this server has no backup root, so physical backup refuses by name.
        using var backupResp = await client.PostAsync("/v2/_backups", Json("{}"));
        backupResp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "no backup root is configured");
        (await backupResp.Content.ReadAsStringAsync()).Should().Contain("backup_not_configured");
    }
}

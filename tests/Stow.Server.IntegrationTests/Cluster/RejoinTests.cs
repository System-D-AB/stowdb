using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Storage.Crystal;
using SystemD.Crystal;
using Xunit;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>
/// Spec 003 R12.1 scenarios 4 and 9, tasks B3 and D4: a primary cut off without closing its connections is replaced
/// within about W; when it returns it yields, keeps what it wrote alone in quarantine, and rejoins as a standby.
/// Credentials changed on the primary take effect on a standby.
/// </summary>
[Collection("Cluster")]
public sealed class RejoinTests
{
    [Fact]
    public async Task Scenarios_4_and_9_a_cut_off_primary_is_replaced_within_W_then_quarantines_its_own_writes_and_rejoins()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        var epoch = cluster["a"].Replication.Epoch;
        using var a = cluster["a"].Direct();
        (await a.PostAsJsonAsync("/v2/dbs", new { name = "shop" })).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync("/v2/dbs/shop/boxes", new { name = "orders" })).EnsureSuccessStatusCode();
        await FailoverTests.CaughtUpAsync(cluster["b"], "shop");

        // A pulled cable: a runs on, and a client beside it still writes there (the partition window, V41).
        cluster["a"].CutOff();
        var lone = Guid.CreateVersion7().ToString();
        (await a.PutAsJsonAsync($"/v2/dbs/shop/boxes/orders/documents/{lone}", new { id = lone, note = "written alone" }))
            .EnsureSuccessStatusCode();

        // Scenario 9: SystemD.Crystal still thinks the link is up (about 35 s); StowDB's own contact says it is not.
        var clock = Stopwatch.StartNew();
        var answer = await FailoverTests.ElectUntilAsync(cluster["b"], epoch, "promoted");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15), "the peer contact counts, not only SystemD.Crystal's link");
        answer.GetProperty("epoch").GetInt64().Should().BeGreaterThan(epoch);

        // Scenario 4: the cable is back. a sees the higher epoch, stands down, quarantines and follows b.
        cluster["a"].Reconnect();
        await cluster["a"].WaitForRoleAsync("standby");
        (await cluster["b"].RoleAsync()).Should().Be("primary");

        var quarantine = await a.GetFromJsonAsync<JsonElement>("/v2/_cluster/quarantine");
        var set = quarantine.GetProperty("sets").EnumerateArray().Single();
        set.GetProperty("label").GetString().Should().Be($"quarantine-e{epoch}-a");
        set.GetProperty("databases").EnumerateArray().Select(d => d.GetString()).Should().Contain("shop");

        // The new primary never had the lone write; the quarantine set, restored as a copy, holds it.
        using var b = cluster["b"].Direct();
        (await b.GetAsync($"/v2/dbs/shop/boxes/orders/documents/{lone}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var copy = Path.Combine(Path.GetTempPath(), "stow-quarantine-copy-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var store = CrystalStore.Open(copy, new CrystalOptions()))
            {
                await store.RestoreAsync(Path.Combine(cluster.QuarantineRoot, "sets"), set.GetProperty("setId").GetString(),
                    new RestoreOptions { NewIdentity = true });
            }

            await using var engine = CrystalEngine.Open(copy);
            var shop = await engine.OpenDatabaseAsync("shop");
            (await shop.GetDocumentAsync("orders", lone)).Body.Should().Contain("written alone");
        }
        finally
        {
            try { Directory.Delete(copy, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task A_credential_made_or_deleted_on_the_primary_takes_effect_on_a_standby()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var a = cluster["a"].Direct();
        using var created = await a.PostAsJsonAsync("/v2/_users", new { name = "reporter" });
        created.EnsureSuccessStatusCode();
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();

        using var standby = new HttpClient { BaseAddress = cluster["b"].Local.ApiUri };
        standby.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await EngineReplicationTests.Eventually(async () => (await standby.GetAsync("/v2/_whoami")).StatusCode == HttpStatusCode.OK);

        (await a.DeleteAsync("/v2/_users/reporter")).EnsureSuccessStatusCode();
        await EngineReplicationTests.Eventually(async () => (await standby.GetAsync("/v2/_whoami")).StatusCode == HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_rejoin_without_a_quarantine_root_is_refused_and_the_node_stays_fenced()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        var epoch = cluster["a"].Replication.Epoch;
        await cluster["a"].StopAsync();
        await FailoverTests.ElectUntilAsync(cluster["b"], epoch, "promoted");

        // a comes back with no quarantine root: it cannot keep what it might have written alone.
        await cluster["a"].StartAsync(quarantineRoot: null);
        await cluster["a"].WaitForRoleAsync("fenced");

        using var a = cluster["a"].Direct();
        using var refused = await a.PostAsJsonAsync("/v2/_cluster/_rejoin", new { });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("quarantine_not_configured");

        using var discarded = await a.PostAsJsonAsync("/v2/_cluster/_rejoin", new { discardDivergent = true });
        discarded.StatusCode.Should().Be(HttpStatusCode.OK, await discarded.Content.ReadAsStringAsync());
        await cluster["a"].WaitForRoleAsync("standby");
    }
}

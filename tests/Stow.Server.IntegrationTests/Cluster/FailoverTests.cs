using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>
/// Spec 003 groups C and D, R12.1 scenarios 1, 2, 3, 5, 6 and 7, by the protocol: a client's <c>_elect</c>, the fence
/// backstop, a manual takeover, and goodbye. (The client's own walk is in the client tests.)
/// </summary>
[Collection("Cluster")]
public sealed class FailoverTests
{
    [Fact]
    public async Task Scenario_1_the_primary_is_lost_and_the_next_in_line_promotes_when_a_client_asks()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        var epoch = cluster["a"].Replication.Epoch;
        using (var a = cluster["a"].Direct())
        {
            (await a.PostAsJsonAsync("/v2/dbs", new { name = "shop" })).EnsureSuccessStatusCode();
            (await a.PostAsJsonAsync("/v2/dbs/shop/boxes", new { name = "orders" })).EnsureSuccessStatusCode();
        }

        await CaughtUpAsync(cluster["b"], "shop");
        await cluster["a"].StopAsync();

        var answer = await ElectUntilAsync(cluster["b"], epoch, "promoted");
        answer.GetProperty("epoch").GetInt64().Should().BeGreaterThan(epoch);
        answer.GetProperty("primary").GetString().Should().Be(cluster["b"].ApiUrl);
        (await cluster["b"].RoleAsync()).Should().Be("primary");

        // B3: the new primary writes at once to a stow_box made on the old primary just before it was lost.
        using var b = cluster["b"].Direct();
        var id = Guid.CreateVersion7().ToString();
        (await b.PutAsJsonAsync($"/v2/dbs/shop/boxes/orders/documents/{id}", new { id, total = 3 })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task An_election_from_a_client_ahead_of_the_node_is_unwilling()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        await cluster["a"].StopAsync();

        var answer = await ElectAsync(cluster["b"], cluster["b"].Replication.Epoch + 10);
        answer.GetProperty("answer").GetString().Should().Be("unwilling");
        answer.GetProperty("reason").GetString().Should().Contain("behind");
    }

    [Fact]
    public async Task A_node_that_has_never_caught_up_is_never_elected()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);

        // b comes back without its record of having caught up, and cannot reach its primary: it stays syncing.
        // (A new, empty node is refused sooner: it knows no credential to elect it with.)
        await cluster["b"].StopAsync();
        System.IO.File.Delete(System.IO.Path.Combine(cluster["b"].DataDir, "cluster-node.json"));
        cluster["a"].ReplicationRelay.Silence();
        await cluster["b"].StartAsync();
        await Task.Delay(ClusterFixture.WillingAfter * 3);
        (await cluster["b"].RoleAsync()).Should().Be("syncing");

        var epoch = cluster["a"].Replication.Epoch;
        await cluster["a"].StopAsync();
        await Task.Delay(ClusterFixture.WillingAfter * 2);
        var answer = await ElectAsync(cluster["b"], epoch);
        answer.GetProperty("answer").GetString().Should().Be("unwilling");
        answer.GetProperty("reason").GetString().Should().Contain("syncing");
    }

    [Fact]
    public async Task Two_clients_electing_at_once_promote_one_node_once()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        var epoch = cluster["a"].Replication.Epoch;
        await cluster["a"].StopAsync();
        await EngineReplicationTests.Eventually(async () =>
            (await cluster["b"].ClusterAsync()).GetProperty("wouldBeWilling").GetBoolean());

        var answers = await Task.WhenAll(ElectAsync(cluster["b"], epoch), ElectAsync(cluster["b"], epoch));

        // One promotes. The other waited for it: it finds the primary, or, if the promotion outlasted its wait, is told
        // the node is changing its role, and its next walk finds the primary.
        var promoted = answers.Where(a => a.GetProperty("answer").GetString() == "promoted").ToList();
        promoted.Should().ContainSingle();
        answers.Except(promoted).Single().GetProperty("answer").GetString().Should().BeOneOf("primary", "unwilling");
        var after = await ElectAsync(cluster["b"], epoch);
        after.GetProperty("answer").GetString().Should().Be("primary");
        after.GetProperty("epoch").GetInt64().Should().Be(promoted[0].GetProperty("epoch").GetInt64(), "one promotion, one epoch");
    }

    [Fact]
    public async Task Scenario_2_an_election_and_a_takeover_are_refused_while_the_primary_is_available()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);

        var answer = await ElectAsync(cluster["b"], cluster["a"].Replication.Epoch);
        answer.GetProperty("answer").GetString().Should().Be("follow");
        answer.GetProperty("primary").GetString().Should().Be(cluster["a"].ApiUrl);

        using var b = cluster["b"].Direct();
        using var takeover = await b.PostAsync("/v2/_cluster/_takeover", null);
        takeover.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await takeover.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("primary_available");
        (await cluster["a"].RoleAsync()).Should().Be("primary");
    }

    [Fact]
    public async Task Scenario_3_the_next_in_line_promotes_and_a_lower_one_defers_until_it_is_gone_too()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 3);
        var epoch = cluster["a"].Replication.Epoch;
        await cluster["a"].StopAsync();
        await Task.Delay(ClusterFixture.WillingAfter * 2);

        var c = await ElectAsync(cluster["c"], epoch);
        c.GetProperty("answer").GetString().Should().Be("unwilling", "b, ahead of c, is alive");
        c.GetProperty("reason").GetString().Should().Contain("'b'");

        var promoted = await ElectUntilAsync(cluster["b"], epoch, "promoted");
        await EngineReplicationTests.Eventually(async () =>
            (await cluster["c"].ClusterAsync()).GetProperty("primary") is { ValueKind: JsonValueKind.Object } p && p.GetProperty("name").GetString() == "b");
        await cluster["c"].WaitForRoleAsync("standby");

        // b is lost too: c promotes once b has been silent for W.
        var second = promoted.GetProperty("epoch").GetInt64();
        await cluster["b"].StopAsync();
        var last = await ElectUntilAsync(cluster["c"], second, "promoted");
        last.GetProperty("epoch").GetInt64().Should().BeGreaterThan(second);
    }

    [Fact]
    public async Task Scenario_5_of_two_primaries_at_one_epoch_the_lower_priority_yields()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        foreach (var node in cluster.Nodes)
        {
            node.CutOff();
        }

        // Made by hand: both nodes take the same epoch while they cannot see each other.
        var floor = cluster["a"].Replication.Epoch + 1;
        cluster["b"].Replication.StopFollowing();
        cluster["b"].Replication.Promote("test: split", floor).Should().Be(floor);
        cluster["a"].Replication.Promote("test: split", floor).Should().Be(floor);
        foreach (var node in cluster.Nodes)
        {
            node.Reconnect();
        }

        await cluster["b"].WaitForRoleAsync("standby");
        (await cluster["a"].RoleAsync()).Should().Be("primary");
        (await cluster["b"].ClusterAsync()).GetProperty("primary").GetProperty("name").GetString().Should().Be("a");
    }

    [Fact]
    public async Task Scenario_6_an_isolated_primary_fences_and_unfences_on_contact_and_an_idle_cluster_does_not_fence()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);

        await Task.Delay(ClusterFixture.FenceAfter * 2);
        (await cluster["a"].RoleAsync()).Should().Be("primary", "the standby's status calls are peer contact");

        await cluster["b"].StopAsync();
        await cluster["a"].WaitForRoleAsync("fenced", seconds: 15);

        await cluster["b"].StartAsync();
        await cluster["a"].WaitForRoleAsync("primary", seconds: 15);
        await cluster["b"].WaitForRoleAsync("standby");
    }

    [Fact]
    public async Task Scenario_7_goodbye_hands_over_with_nothing_lost()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using (var a = cluster["a"].Direct())
        {
            (await a.PostAsJsonAsync("/v2/dbs", new { name = "shop" })).EnsureSuccessStatusCode();
            using var goodbye = await a.PostAsJsonAsync("/v2/_cluster/_goodbye", new { timeoutSeconds = 20 });
            goodbye.StatusCode.Should().Be(HttpStatusCode.OK, await goodbye.Content.ReadAsStringAsync());
            (await goodbye.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("to").GetString().Should().Be("b");
        }

        (await cluster["b"].RoleAsync()).Should().Be("primary");
        (await cluster["b"].Local.Engine.ListDatabasesAsync()).Select(d => d.Name).Should().Contain("shop");
        await cluster["a"].WaitForRoleAsync("standby");
    }

    [Fact]
    public async Task Scenario_7_a_goodbye_to_a_successor_that_cannot_catch_up_is_refused_and_the_primary_stays()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        cluster["a"].ReplicationRelay.Silence();
        using var a = cluster["a"].Direct();
        (await a.PostAsJsonAsync("/v2/dbs", new { name = "shop" })).EnsureSuccessStatusCode();

        using var goodbye = await a.PostAsJsonAsync("/v2/_cluster/_goodbye", new { timeoutSeconds = 2 });
        goodbye.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await goodbye.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("successor_behind");
        (await cluster["a"].RoleAsync()).Should().Be("primary");
        (await a.PostAsJsonAsync("/v2/dbs", new { name = "after" })).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_manual_takeover_reports_the_loss_then_promotes_on_confirmation()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        await cluster["a"].StopAsync();
        await Task.Delay(ClusterFixture.WillingAfter * 2);
        using var b = cluster["b"].Direct();

        using var report = await b.PostAsync("/v2/_cluster/_takeover", null);
        report.StatusCode.Should().Be(HttpStatusCode.OK, await report.Content.ReadAsStringAsync());
        var loss = await report.Content.ReadFromJsonAsync<JsonElement>();
        loss.GetProperty("databases").GetArrayLength().Should().BeGreaterThan(0);
        var token = loss.GetProperty("confirm").GetString();

        using var confirmed = await b.PostAsJsonAsync("/v2/_cluster/_takeover", new { confirm = token });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        (await cluster["b"].RoleAsync()).Should().Be("primary");
    }

    [Fact]
    public async Task Node_to_node_calls_need_the_cluster_secret()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var anonymous = new HttpClient { BaseAddress = cluster["a"].Local.ApiUri };
        var now = DateTimeOffset.UtcNow;
        const string path = "/v2/_cluster/_peer/status";

        foreach (var header in new[]
        {
            Stow.Server.Cluster.ClusterAuth.Sign("wrong secret", "b", "GET", path, [], now),
            Stow.Server.Cluster.ClusterAuth.Sign(ClusterFixture.Secret, "stranger", "GET", path, [], now),
            Stow.Server.Cluster.ClusterAuth.Sign(ClusterFixture.Secret, "b", "GET", path, [], now.AddMinutes(-5)),
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation(Stow.Server.Cluster.ClusterAuth.Header, header);
            (await anonymous.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        using var signed = new HttpRequestMessage(HttpMethod.Get, path);
        signed.Headers.TryAddWithoutValidation(Stow.Server.Cluster.ClusterAuth.Header,
            Stow.Server.Cluster.ClusterAuth.Sign(ClusterFixture.Secret, "b", "GET", path, [], now));
        (await anonymous.SendAsync(signed)).StatusCode.Should().Be(HttpStatusCode.OK);

        // A user's admin credential is not a node's.
        using var admin = cluster["a"].Direct();
        (await admin.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>Waits until <paramref name="node"/> follows <paramref name="database"/> and every database it follows is at lag 0.</summary>
    internal static Task CaughtUpAsync(ClusterFixture.Node node, string database) =>
        EngineReplicationTests.Eventually(async () =>
        {
            var followed = (await node.ClusterAsync()).GetProperty("followed").EnumerateArray().ToList();
            return followed.Any(f => f.GetProperty("name").GetString() == database) && followed.All(f => f.GetProperty("lag").GetInt64() == 0);
        });

    internal static async Task<JsonElement> ElectAsync(ClusterFixture.Node node, long epoch)
    {
        using var client = new HttpClient { BaseAddress = new Uri(node.ApiUrl), Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", StowLocal.WellKnownDevToken);
        using var response = await client.PostAsJsonAsync("/v2/_cluster/_elect", new { lost = "a", epoch });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>A client's walk, reduced to one node: asks until it gets <paramref name="expected"/>.</summary>
    internal static async Task<JsonElement> ElectUntilAsync(ClusterFixture.Node node, long epoch, string expected, int seconds = 30)
    {
        JsonElement last = default;
        await EngineReplicationTests.Eventually(async () =>
        {
            last = await ElectAsync(node, epoch);
            return last.GetProperty("answer").GetString() == expected;
        }, seconds);
        return last;
    }
}

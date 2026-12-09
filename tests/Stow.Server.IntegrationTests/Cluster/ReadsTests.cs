using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>
/// Spec 004 R11.1: reads that scale out. A standby or a read-only node answers reads within their bound, says how far
/// behind it is, refuses past the bound, is current in what it describes and whom it admits, and the client spreads its
/// reads and follows the policy.
/// </summary>
[Collection("Cluster")]
public sealed class ReadsTests
{
    public sealed class Order
    {
        public Guid Id { get; set; }

        public string Status { get; set; }
    }

    [Fact]
    public async Task An_any_read_is_served_by_a_standby_and_says_so_and_a_write_there_is_not_primary()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        var id = await SetUpAsync(cluster);
        using var b = cluster["b"].Direct();

        using var any = new HttpRequestMessage(HttpMethod.Get, $"/v2/dbs/shop/boxes/orders/documents/{id}");
        any.Headers.Add("Stow-Read-From", "any");
        using var served = await b.SendAsync(any);
        served.StatusCode.Should().Be(HttpStatusCode.OK, await served.Content.ReadAsStringAsync());
        served.Headers.GetValues("Stow-Node").Single().Should().Be("b");
        long.Parse(served.Headers.GetValues("Stow-Lag").Single()).Should().BeLessThan(5_000);

        // R1.2a: a plain read, with no header, chose this node and is answered here.
        using var plain = await b.GetAsync($"/v2/dbs/shop/boxes/orders/documents/{id}");
        plain.StatusCode.Should().Be(HttpStatusCode.OK);
        plain.Headers.Contains("Stow-Lag").Should().BeTrue();

        using var primaryOnly = new HttpRequestMessage(HttpMethod.Get, $"/v2/dbs/shop/boxes/orders/documents/{id}");
        primaryOnly.Headers.Add("Stow-Read-From", "primary");
        (await b.SendAsync(primaryOnly)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

        using var write = await b.PutAsJsonAsync($"/v2/dbs/shop/boxes/orders/documents/{id}", new { id, status = "new" });
        write.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await write.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("not_primary");

        // A get-only _batch is a read; one that saves is a write.
        using var gets = await b.PostAsJsonAsync("/v2/dbs/shop/boxes/orders/documents/_batch", new { get = new[] { id } });
        gets.StatusCode.Should().Be(HttpStatusCode.OK, await gets.Content.ReadAsStringAsync());
        using var saves = await b.PostAsJsonAsync("/v2/dbs/shop/boxes/orders/documents/_batch",
            new { save = new[] { new { id = Guid.CreateVersion7(), status = "x" } } });
        saves.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task A_reader_held_behind_refuses_past_the_bound_and_the_client_reads_from_the_primary()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        var id = await SetUpAsync(cluster);
        await HoldBehindAsync(cluster, "b");

        using var b = cluster["b"].Direct();
        using var bounded = new HttpRequestMessage(HttpMethod.Get, $"/v2/dbs/shop/boxes/orders/documents/{id}");
        bounded.Headers.Add("Stow-Max-Lag", "200ms");
        using var stale = await b.SendAsync(bounded);
        stale.StatusCode.Should().Be((HttpStatusCode)422);
        var error = await stale.Content.ReadFromJsonAsync<JsonElement>();
        error.GetProperty("code").GetString().Should().Be("stale_read");
        error.GetProperty("primary").GetString().Should().Be(cluster["a"].ApiUrl);

        using var client = Connect(cluster, "ReadFrom=Any;MaxLag=200");
        var read = await client.GetDatabase("shop").Box<Order>("orders").GetAsync(id);
        read.IsSuccess.Should().BeTrue();
        read.Node.Should().Be("a", "the reader was behind, so the read went to the primary");
    }

    [Fact]
    public async Task With_no_reader_within_the_bound_reads_go_to_the_primary_until_one_catches_up()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        await SetUpAsync(cluster);
        using var a = cluster["a"].Direct();
        (await a.PutAsJsonAsync("/v2/_cluster/_read-policy", new { maxLagMs = 1000 })).EnsureSuccessStatusCode();
        await EngineReplicationTests.Eventually(async () => await ModeAsync(a) == "any");

        await HoldBehindAsync(cluster, "b");
        await EngineReplicationTests.Eventually(async () => await ModeAsync(a) == "primary");

        cluster["b"].Replication.Follow($"127.0.0.1:{cluster["a"].ReplicationRelay.Port}");
        await EngineReplicationTests.Eventually(async () => await ModeAsync(a) == "any");

        // The operator's primary is never overridden.
        (await a.PutAsJsonAsync("/v2/_cluster/_read-policy", new { mode = "primary" })).EnsureSuccessStatusCode();
        await Task.Delay(TimeSpan.FromSeconds(2));
        (await ModeAsync(a)).Should().Be("primary");
    }

    [Fact]
    public async Task A_stow_box_and_an_index_made_on_the_primary_are_queryable_on_a_reader_once_replicated()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        await SetUpAsync(cluster);
        using var a = cluster["a"].Direct();
        (await a.PostAsJsonAsync("/v2/dbs/shop/boxes", new { name = "invoices" })).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync("/v2/dbs/shop/boxes/invoices/indexes?wait=true",
            new { name = "ix_status", fields = new[] { new { path = "status", type = "string" } } })).EnsureSuccessStatusCode();
        var id = Guid.CreateVersion7();
        (await a.PutAsJsonAsync($"/v2/dbs/shop/boxes/invoices/documents/{id}", new { id, status = "due" })).EnsureSuccessStatusCode();

        using var b = cluster["b"].Direct();
        await EngineReplicationTests.Eventually(async () =>
        {
            using var query = await b.PostAsJsonAsync("/v2/dbs/shop/boxes/invoices/_query",
                new { where = new { field = "status", @operator = "eq", value = "due" } });
            return query.StatusCode == HttpStatusCode.OK && (await query.Content.ReadAsStringAsync()).Contains(id.ToString("N"));
        });
    }

    [Fact]
    public async Task A_grant_revoked_on_the_primary_is_refused_on_a_reader_once_replicated()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        var id = await SetUpAsync(cluster);
        using var a = cluster["a"].Direct();
        using var created = await a.PostAsJsonAsync("/v2/_users", new { name = "reporter" });
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        (await a.PostAsJsonAsync("/v2/_grants", new { id = "reporter", database = "shop", role = "reader" })).EnsureSuccessStatusCode();

        using var reader = new HttpClient { BaseAddress = cluster["b"].Local.ApiUri };
        reader.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await EngineReplicationTests.Eventually(async () =>
            (await reader.GetAsync($"/v2/dbs/shop/boxes/orders/documents/{id}")).StatusCode == HttpStatusCode.OK);

        (await a.DeleteAsync("/v2/_grants/reporter/shop")).EnsureSuccessStatusCode();
        await EngineReplicationTests.Eventually(async () =>
            (await reader.GetAsync($"/v2/dbs/shop/boxes/orders/documents/{id}")).StatusCode == HttpStatusCode.NotFound, seconds: 10);
    }

    [Fact]
    public async Task A_read_only_node_serves_reads_and_is_never_elected()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 3, priorities: [1, 2, 0]);
        var id = await SetUpAsync(cluster);
        await FailoverTests.CaughtUpAsync(cluster["c"], "shop");
        var epoch = cluster["a"].Replication.Epoch;
        await cluster["a"].StopAsync();
        await Task.Delay(ClusterFixture.WillingAfter * 2);

        var c = await FailoverTests.ElectAsync(cluster["c"], epoch);
        c.GetProperty("answer").GetString().Should().Be("unwilling");
        c.GetProperty("reason").GetString().Should().Contain("read-only");
        await FailoverTests.ElectUntilAsync(cluster["b"], epoch, "promoted");

        using var direct = cluster["c"].Direct();
        using var read = await direct.GetAsync($"/v2/dbs/shop/boxes/orders/documents/{id}");
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        read.Headers.GetValues("Stow-Node").Single().Should().Be("c");
    }

    [Fact]
    public async Task One_clients_any_reads_reach_every_readable_node_and_it_follows_a_policy_change()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 3);
        var id = await SetUpAsync(cluster);
        await FailoverTests.CaughtUpAsync(cluster["c"], "shop");
        using var client = Connect(cluster, "ReadFrom=Any");
        var orders = client.GetDatabase("shop").Box<Order>("orders");

        var served = new HashSet<string>();
        await EngineReplicationTests.Eventually(async () =>
        {
            var read = await orders.GetAsync(id);
            read.IsSuccess.Should().BeTrue();
            served.Add(read.Node);
            return served.Count == 3;
        });

        // R6.4: the client learns of the operator's primary from Stow-Read-Map on its next answers. Readers learn the
        // map's version from the primary within a second, so any node's answer soon carries it.
        using var a = cluster["a"].Direct();
        (await a.PutAsJsonAsync("/v2/_cluster/_read-policy", new { mode = "primary" })).EnsureSuccessStatusCode();
        await Task.Delay(TimeSpan.FromSeconds(2));
        await orders.GetAsync(id);
        for (var i = 0; i < 10; i++)
        {
            (await orders.GetAsync(id)).Node.Should().Be("a");
        }

        // A read scoped to the primary goes there whatever the connection says.
        (await a.PutAsJsonAsync("/v2/_cluster/_read-policy", new { mode = "any" })).EnsureSuccessStatusCode();
        using (client.ReadingFrom(StowReadFrom.Primary))
        {
            (await orders.GetAsync(id)).Node.Should().Be("a");
        }
    }

    [Fact]
    public async Task A_read_only_client_reads_from_its_standbys_refuses_writes_unsent_and_reads_on_through_a_failover()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 3);
        var id = await SetUpAsync(cluster);
        await FailoverTests.CaughtUpAsync(cluster["c"], "shop");
        using var client = StowClient.FromConnectionString(
            $"Server={cluster["b"].ApiUrl},{cluster["c"].ApiUrl};Token={StowLocal.WellKnownDevToken};ReadOnly=true;Timeout=10");
        var orders = client.GetDatabase("shop").Box<Order>("orders");

        var served = new HashSet<string>();
        await EngineReplicationTests.Eventually(async () =>
        {
            served.Add((await orders.GetAsync(id)).Node);
            return served.SetEquals(["b", "c"]);
        });

        var write = () => orders.InsertAsync(new Order { Id = Guid.CreateVersion7(), Status = "new" });
        await write.Should().ThrowAsync<StowReadOnlyClientException>();

        // The primary is lost: the read-only client never elects, and goes on reading from its standbys.
        await cluster["a"].StopAsync();
        for (var i = 0; i < 5; i++)
        {
            (await orders.GetAsync(id)).IsSuccess.Should().BeTrue();
        }

        await Task.Delay(ClusterFixture.WillingAfter * 3);
        (await cluster["b"].RoleAsync()).Should().Be("standby", "a read-only client never asks a node to take over");
        (await cluster["c"].RoleAsync()).Should().Be("standby");
    }

    private static StowClient Connect(ClusterFixture cluster, string extra) =>
        StowClient.FromConnectionString($"Server={cluster.Servers};Token={StowLocal.WellKnownDevToken};HealthTimeout=1;Timeout=10;{extra}");

    /// <summary>shop/orders with one document, replicated to every node.</summary>
    private static async Task<Guid> SetUpAsync(ClusterFixture cluster)
    {
        using var a = cluster["a"].Direct();
        (await a.PostAsJsonAsync("/v2/dbs", new { name = "shop" })).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync("/v2/dbs/shop/boxes", new { name = "orders" })).EnsureSuccessStatusCode();
        var id = Guid.CreateVersion7();
        (await a.PutAsJsonAsync($"/v2/dbs/shop/boxes/orders/documents/{id}", new { id, status = "new" })).EnsureSuccessStatusCode();
        await FailoverTests.CaughtUpAsync(cluster["b"], "shop");
        return id;
    }

    /// <summary>The reader stops applying, and the primary writes on, so the reader falls behind.</summary>
    private static async Task HoldBehindAsync(ClusterFixture cluster, string reader)
    {
        cluster[reader].Replication.StopFollowing();
        using var a = cluster["a"].Direct();
        for (var i = 0; i < 3; i++)
        {
            var id = Guid.CreateVersion7();
            (await a.PutAsJsonAsync($"/v2/dbs/shop/boxes/orders/documents/{id}", new { id, status = "later" })).EnsureSuccessStatusCode();
        }

        await Task.Delay(TimeSpan.FromSeconds(1.5));
    }

    private static async Task<string> ModeAsync(HttpClient primary) =>
        (await primary.GetFromJsonAsync<JsonElement>("/v2/_cluster/_read-map")).GetProperty("mode").GetString();
}

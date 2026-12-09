using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>
/// Spec 003 group E and R12.1 scenario 8: the .NET client against a cluster. It walks to the next primary, follows a
/// redirect without walking, reports each write's fate, never sends a write twice, and refuses a health timeout above W.
/// </summary>
[Collection("Cluster")]
public sealed class ClientFailoverTests
{
    public sealed class Order
    {
        public Guid Id { get; set; }

        public int Total { get; set; }
    }

    [Fact]
    public async Task Scenario_8_a_write_to_a_lost_primary_is_not_applied_the_client_walks_and_the_next_write_lands_on_the_new_primary()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        await SetUpAsync(cluster);
        using var client = Connect(cluster);
        var changes = new List<StowPrimaryChangedEventArgs>();
        client.PrimaryChanged += (_, e) => changes.Add(e);
        var orders = client.GetDatabase("shop").Box<Order>("orders");
        var first = new Order { Id = Guid.CreateVersion7(), Total = 1 };
        (await orders.InsertAsync(first)).IsSuccess.Should().BeTrue();
        await FailoverTests.CaughtUpAsync(cluster["b"], "shop");

        await cluster["a"].StopAsync();
        var lost = new Order { Id = Guid.CreateVersion7(), Total = 2 };
        var refused = await FluentActions.Awaiting(() => orders.InsertAsync(lost)).Should().ThrowAsync<StowNotAppliedException>();
        refused.Which.Node.Should().StartWith(cluster["a"].ApiUrl);
        refused.Which.Primary.Should().StartWith(cluster["b"].ApiUrl, "the walk found b before the write was reported");

        changes.Should().ContainSingle().Which.Current.Should().StartWith(cluster["b"].ApiUrl);
        client.Transport.CurrentNode.Should().StartWith(cluster["b"].ApiUrl);
        (await orders.InsertAsync(lost)).IsSuccess.Should().BeTrue("the application sends it again, and it reaches b");
        (await orders.GetAsync(first.Id)).IsSuccess.Should().BeTrue("a read reaches b, which received the first write");
    }

    [Fact]
    public async Task Scenario_8_a_write_cut_off_after_it_was_sent_is_of_unknown_outcome_and_is_not_sent_again()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        await SetUpAsync(cluster);
        using var client = Connect(cluster, timeoutSeconds: 5);
        var orders = client.GetDatabase("shop").Box<Order>("orders");
        (await orders.InsertAsync(new Order { Id = Guid.CreateVersion7(), Total = 1 })).IsSuccess.Should().BeTrue();
        await FailoverTests.CaughtUpAsync(cluster["b"], "shop");

        cluster["a"].CutOff();
        var unknown = new Order { Id = Guid.CreateVersion7(), Total = 2 };
        var cut = await FluentActions.Awaiting(() => orders.InsertAsync(unknown)).Should().ThrowAsync<StowOutcomeUnknownException>();
        cut.Which.Node.Should().StartWith(cluster["a"].ApiUrl);

        // The client did not send it again: the new primary never saw it.
        await EngineReplicationTests.Eventually(async () => await cluster["b"].RoleAsync() == "primary");
        using var b = cluster["b"].Direct();
        (await b.GetAsync($"/v2/dbs/shop/boxes/orders/documents/{unknown.Id}")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_not_primary_that_names_the_primary_is_followed_without_a_walk()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        await SetUpAsync(cluster);
        await FailoverTests.CaughtUpAsync(cluster["b"], "shop");

        // The roster lists b first, so the client starts at the standby.
        using var client = StowClient.FromConnectionString(
            $"Server={cluster["b"].ApiUrl},{cluster["a"].ApiUrl};Token={StowLocal.WellKnownDevToken};HealthTimeout=1;Timeout=10");
        var orders = client.GetDatabase("shop").Box<Order>("orders");

        var read = await orders.GetAsync(Guid.CreateVersion7());
        read.Error!.Code.Should().Be("not_found", "the read was refused by b, naming a, and answered by a");
        client.Transport.CurrentNode.Should().StartWith(cluster["a"].ApiUrl);
        (await cluster["b"].RoleAsync()).Should().Be("standby", "nobody walked, so nobody was elected");
    }

    [Fact]
    public async Task A_health_timeout_above_W_is_refused()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var client = StowClient.FromConnectionString($"Server={cluster.Servers};Token={StowLocal.WellKnownDevToken};HealthTimeout=3");

        var act = () => client.GetDatabase("default").Box<Order>("orders").GetAsync(Guid.CreateVersion7());
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("W");
    }

    private static StowClient Connect(ClusterFixture cluster, int timeoutSeconds = 15) =>
        StowClient.FromConnectionString(
            $"Server={cluster.Servers};Token={StowLocal.WellKnownDevToken};HealthTimeout=1;Timeout={timeoutSeconds}");

    private static async Task SetUpAsync(ClusterFixture cluster)
    {
        using var a = cluster["a"].Direct();
        (await a.PostAsJsonAsync("/v2/dbs", new { name = "shop" })).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync("/v2/dbs/shop/boxes", new { name = "orders" })).EnsureSuccessStatusCode();
    }
}

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>Spec 003 tasks B1 and B2: roles at start, and what a node that is not primary refuses and serves.</summary>
[Collection("Cluster")]
public sealed class RolesAndRequestPathTests
{
    [Fact]
    public async Task A_new_priority_1_node_starts_primary_and_a_priority_2_node_follows_it_until_caught_up()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);

        (await cluster["a"].RoleAsync()).Should().Be("primary");
        (await cluster["b"].RoleAsync()).Should().Be("standby", "it has caught up with a once");
        cluster["b"].Replication.HasSystemDatabase.Should().BeTrue("-sys- arrived from a");
    }

    [Fact]
    public async Task A_standby_refuses_writes_declarations_and_reads_asked_of_the_primary_naming_the_primary()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var standby = cluster["b"].Direct();

        foreach (var request in new Func<Task<HttpResponseMessage>>[]
        {
            // Spec 004: a read is served by a standby unless it asks for the primary.
            () => standby.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/v2/dbs/default/boxes") { Headers = { { "Stow-Read-From", "primary" } } }),
            () => standby.PostAsJsonAsync("/v2/dbs", new { name = "shop" }),
            () => standby.PostAsJsonAsync("/v2/dbs/default/boxes", new { name = "orders" }),
            () => standby.GetAsync("/v2/_users"),
        })
        {
            using var response = await request();
            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            var error = await response.Content.ReadFromJsonAsync<JsonElement>();
            error.GetProperty("code").GetString().Should().Be("not_primary");
            error.GetProperty("primary").GetString().Should().Be(cluster["a"].ApiUrl);
            error.GetProperty("epoch").GetInt64().Should().BeGreaterThan(0);
        }
    }

    [Fact]
    public async Task A_standby_serves_health_capabilities_whoami_and_the_cluster_endpoints()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var standby = cluster["b"].Direct();

        (await standby.GetAsync("/health/live")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await standby.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "only the primary is ready");
        using (var primary = cluster["a"].Direct())
        {
            (await primary.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var whoami = await standby.GetAsync("/v2/_whoami");
        whoami.StatusCode.Should().Be(HttpStatusCode.OK, "the primary's credential has replicated");

        var capabilities = await standby.GetFromJsonAsync<JsonElement>("/v2/_capabilities");
        capabilities.GetProperty("cluster").GetProperty("role").GetString().Should().Be("standby");
        capabilities.GetProperty("unsupportedFeatures").EnumerateArray().Select(f => f.GetString()).Should().NotContain("replication");

        var state = await cluster["b"].ClusterAsync();
        state.GetProperty("node").GetProperty("role").GetString().Should().Be("standby");
        state.GetProperty("primary").GetProperty("name").GetString().Should().Be("a");
        state.GetProperty("wouldBeWilling").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Every_response_carries_the_epoch_and_the_primary()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var standby = cluster["b"].Direct();

        using var response = await standby.GetAsync("/v2/_capabilities");
        response.Headers.GetValues("Stow-Epoch").Single().Should().Be(cluster["a"].Replication.Epoch.ToString());
        response.Headers.GetValues("Stow-Primary").Single().Should().Be(cluster["a"].ApiUrl);
    }

    [Fact]
    public async Task A_request_that_has_seen_a_higher_epoch_is_refused()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var primary = cluster["a"].Direct();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v2/dbs/default/boxes");
        request.Headers.Add("Stow-Epoch", (cluster["a"].Replication.Epoch + 5).ToString());

        using var response = await primary.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("not_primary");
    }

    [Fact]
    public async Task Writes_on_the_primary_reach_the_standby()
    {
        await using var cluster = await ClusterFixture.StartAsync(nodes: 2);
        using var primary = cluster["a"].Direct();
        (await primary.PostAsJsonAsync("/v2/dbs", new { name = "shop" })).EnsureSuccessStatusCode();
        (await primary.PostAsJsonAsync("/v2/dbs/shop/boxes", new { name = "orders" })).EnsureSuccessStatusCode();

        await EngineReplicationTests.Eventually(async () =>
            (await cluster["b"].Local.Engine.ListDatabasesAsync()).Any(d => d.Name == "shop"));
    }
}

[CollectionDefinition("Cluster", DisableParallelization = true)]
public sealed class ClusterCollection;

using Stow.Hosting;
using System;
using System.Collections.Generic;
using FluentAssertions;
using Stow.Server.Hosting;
using Xunit;

namespace Stow.Server.Tests;

/// <summary>Spec 003 task A1 (R1.2, R1.3): a cluster that cannot run is refused at start, naming what is wrong.</summary>
public sealed class ClusterOptionsTests
{
    private static ClusterOptions Valid() => new()
    {
        Name = "a",
        Secret = "s",
        ReplicationEndpoint = "127.0.0.1:7401",
        Nodes =
        [
            new ClusterNode { Name = "a", Api = "http://127.0.0.1:6101", Replication = "127.0.0.1:7401", Priority = 1 },
            new ClusterNode { Name = "b", Api = "http://127.0.0.1:6102", Replication = "127.0.0.1:7402", Priority = 2 },
            new ClusterNode { Name = "r", Api = "http://127.0.0.1:6103", Replication = "127.0.0.1:7403", Priority = 0 },
            new ClusterNode { Name = "s", Api = "http://127.0.0.1:6104", Replication = "127.0.0.1:7404", Priority = 0 },
        ],
    };

    [Fact]
    public void A_valid_cluster_starts_with_W_7_s_and_fenceAfter_10_s()
    {
        var options = Valid();
        options.Validate();
        options.WillingAfter.Should().Be(TimeSpan.FromSeconds(7));
        options.FenceAfter.Should().Be(TimeSpan.FromSeconds(10));
    }

    public static IEnumerable<object[]> Wrong()
    {
        yield return [(Action<ClusterOptions>)(o => o.Name = "x"), "this node 'x' is not in cluster.nodes"];
        yield return [(Action<ClusterOptions>)(o => o.Secret = ""), "the cluster secret is missing"];
        yield return [(Action<ClusterOptions>)(o => o.ReplicationEndpoint = "nowhere"), "is not host:port"];
        yield return [(Action<ClusterOptions>)(o => o.Nodes[1].Priority = 1), "share priority 1"];
        yield return [(Action<ClusterOptions>)(o => o.Nodes[1].Name = "a"), "listed more than once"];
        yield return [(Action<ClusterOptions>)(o => o.Nodes[1].Api = "ftp://b"), "is not an http or https URL"];
        yield return [(Action<ClusterOptions>)(o => o.WillingAfter = o.FenceAfter), "must be above 0 and below cluster.fenceAfter"];
    }

    [Theory]
    [MemberData(nameof(Wrong))]
    public void A_cluster_that_cannot_run_is_refused_by_name(Action<ClusterOptions> spoil, string named)
    {
        var options = Valid();
        spoil(options);

        options.Invoking(o => o.Validate()).Should().Throw<ConfigurationValidationException>().Which.Message.Should().Contain(named);
    }

    [Fact]
    public void The_roster_is_a_known_configuration_key()
    {
        using var configuration = System.Text.Json.JsonDocument.Parse(
            """{ "cluster": { "name": "a", "willingAfter": "00:00:07", "nodes": [ { "name": "a", "priority": 1 } ] } }""");

        FluentActions.Invoking(() => ConfigurationValidator.Validate(configuration.RootElement, "stowdb.json")).Should().NotThrow();

        using var typo = System.Text.Json.JsonDocument.Parse("""{ "cluster": { "nodes": [ { "priorty": 1 } ] } }""");
        FluentActions.Invoking(() => ConfigurationValidator.Validate(typo.RootElement, "stowdb.json"))
            .Should().Throw<ConfigurationValidationException>().Which.Message.Should().Contain("cluster.nodes.0.priorty");
    }
}

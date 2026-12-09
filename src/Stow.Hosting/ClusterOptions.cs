#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;

namespace Stow.Hosting;

/// <summary>One node of the roster (spec 003 R1.1): the same list on every node.</summary>
public sealed class ClusterNode
{
    public string Name { get; set; }

    /// <summary>The node's API base URL, as clients and peers reach it.</summary>
    public string Api { get; set; }

    /// <summary>The <c>host:port</c> its SystemD.Crystal replication listens on, as peers reach it.</summary>
    public string Replication { get; set; }

    /// <summary>1 is first. 0 is a read-only node (<c>004-reads-that-scale-out</c>), never elected.</summary>
    public int Priority { get; set; }
}

/// <summary>TLS for the replication port (spec 003 R1.1): a certificate on every node, or on none.</summary>
public sealed class ClusterTlsOptions
{
    public X509Certificate2 Certificate { get; set; }

    public X509Certificate2Collection TrustedPeers { get; set; }

    public bool RequireClientCertificate { get; set; }
}

/// <summary>
/// Spec 003 R1: the cluster this node belongs to. Unset, the server runs alone, exactly as before (R1.4). The
/// composition root sets it (<c>StowLocalOptions.Cluster</c>; 002's host maps its configuration file onto it).
/// </summary>
public sealed class ClusterOptions
{
    public static readonly TimeSpan DefaultWillingAfter = TimeSpan.FromSeconds(7);
    public static readonly TimeSpan DefaultFenceAfter = TimeSpan.FromSeconds(10);

    /// <summary>This node's name in <see cref="Nodes"/>.</summary>
    public string Name { get; set; }

    /// <summary>The <c>host:port</c> SystemD.Crystal listens on here; port 0 takes a free one.</summary>
    public string ReplicationEndpoint { get; set; }

    /// <summary>The shared secret: node-to-node calls and SystemD.Crystal's connections are proven with it.</summary>
    public string Secret { get; set; }

    /// <remarks>Certificates are given in code by a composition root; they are not configuration keys.</remarks>
    [JsonIgnore]
    public ClusterTlsOptions Tls { get; set; }

    /// <summary>Where a rejoining node keeps the backup set of what it wrote beyond its successor (R8).</summary>
    public string QuarantineRoot { get; set; }

    /// <summary><b>W</b>: how long a standby must have lost its primary before it can be willing (R1.3).</summary>
    public TimeSpan WillingAfter { get; set; } = DefaultWillingAfter;

    /// <summary>How long a primary may go with no client request and no peer contact before it fences (R5.6).</summary>
    public TimeSpan FenceAfter { get; set; } = DefaultFenceAfter;

    /// <summary>A node that was primary follows its successor on its own, after quarantine (R8.1).</summary>
    public bool AutoRejoin { get; set; } = true;

    public List<ClusterNode> Nodes { get; set; } = new();

    /// <summary>This node's roster entry.</summary>
    [JsonIgnore]
    public ClusterNode Self => Nodes.FirstOrDefault(n => string.Equals(n.Name, Name, StringComparison.Ordinal));

    /// <summary>The other nodes, by priority (read-only nodes last).</summary>
    [JsonIgnore]
    public IEnumerable<ClusterNode> Peers =>
        Nodes.Where(n => !string.Equals(n.Name, Name, StringComparison.Ordinal)).OrderBy(n => n.Priority == 0 ? int.MaxValue : n.Priority);

    /// <summary>R1.2, R1.3: refuses a cluster that cannot run, naming what is wrong.</summary>
    public void Validate()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            problems.Add("cluster.name is missing");
        }
        else if (Self is null)
        {
            problems.Add($"this node '{Name}' is not in cluster.nodes");
        }

        if (string.IsNullOrWhiteSpace(Secret))
        {
            problems.Add("the cluster secret is missing");
        }

        if (!IsHostPort(ReplicationEndpoint))
        {
            problems.Add($"cluster.replicationEndpoint '{ReplicationEndpoint}' is not host:port");
        }

        if (WillingAfter <= TimeSpan.Zero || WillingAfter >= FenceAfter)
        {
            problems.Add($"cluster.willingAfter ({WillingAfter}) must be above 0 and below cluster.fenceAfter ({FenceAfter})");
        }

        foreach (var node in Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Name))
            {
                problems.Add("a node in cluster.nodes has no name");
                continue;
            }

            if (!Uri.TryCreate(node.Api, UriKind.Absolute, out var api) || api.Scheme is not ("http" or "https"))
            {
                problems.Add($"node '{node.Name}': api '{node.Api}' is not an http or https URL");
            }

            if (!IsHostPort(node.Replication))
            {
                problems.Add($"node '{node.Name}': replication '{node.Replication}' is not host:port");
            }

            if (node.Priority < 0)
            {
                problems.Add($"node '{node.Name}': priority {node.Priority} is below 0");
            }
        }

        foreach (var name in Nodes.GroupBy(n => n.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            problems.Add($"node '{name}' is listed more than once");
        }

        foreach (var group in Nodes.Where(n => n.Priority > 0).GroupBy(n => n.Priority).Where(g => g.Count() > 1))
        {
            problems.Add($"nodes {string.Join(" and ", group.Select(n => $"'{n.Name}'"))} share priority {group.Key}");
        }

        if (problems.Count > 0)
        {
            throw new ConfigurationValidationException($"The cluster cannot start: {string.Join("; ", problems)}.");
        }
    }

    private static bool IsHostPort(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var colon = value.LastIndexOf(':');
        return colon > 0 && int.TryParse(value[(colon + 1)..], out var port) && port is >= 0 and <= 65535;
    }
}

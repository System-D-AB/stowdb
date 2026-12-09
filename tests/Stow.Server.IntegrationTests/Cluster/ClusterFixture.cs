using Stow.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Stow.Engine;
using Stow.Server.Hosting;
using Stow.Server.Local;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>
/// Spec 003 design § 14: two or three <see cref="StowLocal"/> nodes on loopback, each with its own data directory and a
/// relay in front of its API and its replication port. The roster names the relays, so a test can stop a node (as a
/// crash), restart it on its directory, or cut it off silently (as a pulled cable). Short timings: W = 1 s, fenceAfter = 2 s.
/// </summary>
internal sealed class ClusterFixture : IAsyncDisposable
{
    public const string Secret = "cluster-fixture-secret";
    public static readonly TimeSpan WillingAfter = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan FenceAfter = TimeSpan.FromSeconds(2);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stow-cluster-" + Guid.NewGuid().ToString("N"));

    private ClusterFixture(int nodes, int[] priorities)
    {
        Directory.CreateDirectory(_root);
        Nodes = Enumerable.Range(0, nodes).Select(i => new Node(this, ((char)('a' + i)).ToString(), priorities?[i] ?? i + 1)).ToList();
    }

    public IReadOnlyList<Node> Nodes { get; }

    public Node this[string name] => Nodes.Single(n => n.Name == name);

    public string QuarantineRoot => Path.Combine(_root, "quarantine");

    /// <summary>The roster's API URLs, by priority: what a client's connection string lists.</summary>
    public string Servers => string.Join(",", Nodes.Select(n => n.ApiUrl));

    public static async Task<ClusterFixture> StartAsync(int nodes = 2, bool waitForStandbys = true, int[] priorities = null)
    {
        var fixture = new ClusterFixture(nodes, priorities);
        foreach (var node in fixture.Nodes)
        {
            await node.StartAsync();
        }

        if (waitForStandbys)
        {
            foreach (var node in fixture.Nodes.Skip(1))
            {
                await node.WaitForRoleAsync("standby");
            }
        }

        return fixture;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var node in Nodes)
        {
            await node.StopAsync();
            await node.ApiRelay.DisposeAsync();
            await node.ReplicationRelay.DisposeAsync();
        }

        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private List<ClusterNode> Roster() => Nodes.Select(n => new ClusterNode
    {
        Name = n.Name,
        Api = n.ApiUrl,
        Replication = $"127.0.0.1:{n.ReplicationRelay.Port}",
        Priority = n.Priority,
    }).ToList();

    public sealed class Node
    {
        private readonly ClusterFixture _fixture;

        public Node(ClusterFixture fixture, string name, int priority)
        {
            _fixture = fixture;
            Name = name;
            Priority = priority;
            DataDir = Path.Combine(fixture._root, name);
        }

        public string Name { get; }

        public int Priority { get; }

        public string DataDir { get; }

        public TcpRelay ApiRelay { get; } = new();

        public TcpRelay ReplicationRelay { get; } = new();

        public string ApiUrl => $"http://127.0.0.1:{ApiRelay.Port}";

        public StowLocal Local { get; private set; }

        public bool IsRunning => Local is not null;

        public IStowReplication Replication => (IStowReplication)Local.Engine;

        public async Task StartAsync(bool autoRejoin = true, string quarantineRoot = "")
        {
            Local = await StowLocal.StartAsync(new StowLocalOptions
            {
                DataDir = DataDir,
                Port = 0,
                Cluster = new ClusterOptions
                {
                    Name = Name,
                    ReplicationEndpoint = "127.0.0.1:0",
                    Secret = Secret,
                    QuarantineRoot = quarantineRoot == "" ? _fixture.QuarantineRoot : quarantineRoot,
                    WillingAfter = WillingAfter,
                    FenceAfter = FenceAfter,
                    AutoRejoin = autoRejoin,
                    Nodes = _fixture.Roster(),
                },
            });
            ApiRelay.Target = Local.ApiUri.Port;
            var listener = Replication.Status().ListenerEndpoint;
            ReplicationRelay.Target = int.Parse(listener[(listener.LastIndexOf(':') + 1)..]);
            ApiRelay.Restore();
            ReplicationRelay.Restore();
        }

        /// <summary>A crash: the process is gone, its connections closed, its ports refused.</summary>
        public async Task StopAsync()
        {
            ApiRelay.Stop();
            ReplicationRelay.Stop();
            if (Local is not null)
            {
                await Local.DisposeAsync();
                Local = null;
            }
        }

        /// <summary>A pulled cable: the node runs on, and nothing reaches it or leaves it.</summary>
        public void CutOff()
        {
            ApiRelay.Silence();
            ReplicationRelay.Silence();
        }

        public void Reconnect()
        {
            ApiRelay.Restore();
            ReplicationRelay.Restore();
        }

        /// <summary>An admin client straight to the node, past its relay.</summary>
        public HttpClient Direct()
        {
            var client = new HttpClient { BaseAddress = Local.ApiUri, Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", StowLocal.WellKnownDevToken);
            return client;
        }

        public async Task<JsonElement> ClusterAsync()
        {
            using var client = Direct();
            return await client.GetFromJsonAsync<JsonElement>("/v2/_cluster");
        }

        public async Task<string> RoleAsync()
        {
            using var client = Direct();
            var capabilities = await client.GetFromJsonAsync<JsonElement>("/v2/_capabilities");
            return capabilities.GetProperty("cluster").GetProperty("role").GetString();
        }

        public async Task WaitForRoleAsync(string role, int seconds = 60) =>
            await EngineReplicationTests.Eventually(async () => await RoleAsync() == role, seconds);
    }
}

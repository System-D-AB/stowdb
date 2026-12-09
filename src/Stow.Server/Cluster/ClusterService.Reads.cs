using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Stow.Engine;

namespace Stow.Server.Cluster;

/// <summary>Spec 004 R6.2: where an <c>any</c> read may go, and how stale it may be.</summary>
public sealed record ReadPolicy(string Mode, long MaxLagMs)
{
    public const string Any = "any";
    public const string PrimaryOnly = "primary";

    /// <summary>The maintainer's answer: <c>any</c>, within 5 s.</summary>
    public static readonly ReadPolicy Default = new(Any, 5_000);

    public TimeSpan MaxLag => TimeSpan.FromMilliseconds(MaxLagMs);
}

/// <summary>One node of the read map (spec 004 R6.1).</summary>
public sealed record ReadMapNode(
    string Name,
    string Api,
    string Role,
    int Priority,
    IReadOnlyDictionary<string, bool> Readable,
    IReadOnlyDictionary<string, long> LagMs,
    int Load);

/// <summary>
/// Spec 004 R6: the primary's view of who can serve reads. <see cref="Mode"/> is the published mode: the operator's, or
/// <c>primary</c> while no reader qualifies (R6.3). On a reader, <see cref="From"/> is <c>reader</c> and the nodes are
/// not known; a client asks the primary.
/// </summary>
public sealed record ReadMap(
    long Version,
    string Mode,
    long MaxLagMs,
    string OperatorMode,
    IReadOnlyList<ReadMapNode> Nodes,
    string From);

/// <summary>Spec 004 R2.2: this node is past the read's lag bound. Mapped to <c>422 stale_read</c>, with the lag and the primary.</summary>
public sealed class StaleReadException : StowException
{
    public StaleReadException(TimeSpan? lag, TimeSpan bound, string primary)
        : base(lag is { } known
            ? $"This node is {known.TotalMilliseconds:0} ms behind its primary, past the read's bound of {bound.TotalMilliseconds:0} ms."
            : $"This node cannot tell how far behind its primary it is, so it cannot honour the read's bound of {bound.TotalMilliseconds:0} ms.")
    {
        Lag = lag;
        Primary = primary;
    }

    /// <summary>The node's lag, or null when it cannot estimate it.</summary>
    public TimeSpan? Lag { get; }

    public string Primary { get; }
}

public sealed partial class ClusterService
{
    /// <summary>A caught-up standby's last reply is at most SystemD.Crystal's long poll (5 s) plus a round trip old.</summary>
    private static readonly TimeSpan CaughtUpReply = TimeSpan.FromSeconds(6);

    private static readonly TimeSpan StatusCache = TimeSpan.FromMilliseconds(100);

    /// <summary>R10.2: reads a node that is not primary served, and refused as past their bound.</summary>
    private static readonly System.Diagnostics.Metrics.Counter<long> ReadsServed = Stow.Server.Observability.StowMeter.Meter.CreateCounter<long>(
        "stow.read.served", "{read}", "Reads served by a node that is not the primary, by node and policy.");

    private static readonly System.Diagnostics.Metrics.Counter<long> ReadsStale = Stow.Server.Observability.StowMeter.Meter.CreateCounter<long>(
        "stow.read.stale_refused", "{read}", "Reads refused as stale_read, by node and policy.");

    private long _readsServed;
    private long _readsStale;

    private readonly ConcurrentDictionary<string, double> _commitRates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Position, long At)> _positions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _securityStamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _credentials = new(1, 1);
    private volatile ReadPolicy _policy = ReadPolicy.Default;
    private volatile ReadMap _map = new(0, ReadPolicy.Any, ReadPolicy.Default.MaxLagMs, ReadPolicy.Any, [], "primary");
    private volatile string _mapSignature;
    private volatile string _publishedMode = ReadPolicy.Any;
    private long _mapVersion;
    private int _inFlight;
    private volatile ReplicaStatus _status;
    private long _statusAt = -1;

    /// <summary>The operator's policy (on a reader, as learned from the primary).</summary>
    public ReadPolicy Policy => _policy;

    /// <summary>The policy reads are judged by now: the operator's bound, and the published mode.</summary>
    public ReadPolicy PublishedPolicy => _policy with { Mode = _publishedMode };

    /// <summary>The read map's version: the primary's own, or on a reader the last it learned (R6.4).</summary>
    public long MapVersion => Interlocked.Read(ref _mapVersion);

    public ReadMap Map => Role == NodeRole.Primary
        ? _map
        : new ReadMap(MapVersion, _publishedMode, _policy.MaxLagMs, _policy.Mode, [], "reader");

    public int InFlight => Volatile.Read(ref _inFlight);

    public void Entered() => Interlocked.Increment(ref _inFlight);

    /// <summary>R10: a read this node served, or refused as stale, while not the primary.</summary>
    public void CountRead(bool served, string policy)
    {
        var tags = new[] { new KeyValuePair<string, object>("node", Self.Name), new KeyValuePair<string, object>("policy", policy ?? "none") };
        if (served)
        {
            Interlocked.Increment(ref _readsServed);
            ReadsServed.Add(1, tags);
        }
        else
        {
            Interlocked.Increment(ref _readsStale);
            ReadsStale.Add(1, tags);
        }
    }

    /// <summary>R10.1: this node's reads, its lag per database, the policy and the map's version.</summary>
    public object DescribeReads()
    {
        var lag = Role == NodeRole.Primary
            ? new Dictionary<string, long?>()
            : CachedStatus().Followed.ToDictionary(f => f.Name, f => LagFor(f.Name) is { } l ? (long?)(long)l.TotalMilliseconds : null);
        return new
        {
            served = Interlocked.Read(ref _readsServed),
            staleRefused = Interlocked.Read(ref _readsStale),
            lagMs = lag,
            mode = _publishedMode,
            operatorMode = _policy.Mode,
            maxLagMs = _policy.MaxLagMs,
            mapVersion = MapVersion,
        };
    }

    public void Left() => Interlocked.Decrement(ref _inFlight);

    /// <summary>
    /// Spec 004 R3: this node's lag for <paramref name="database"/> (every database it follows when null), erring high.
    /// Null when it cannot tell: a database it does not follow yet, no reply from a primary, or a positive lag with no
    /// commit rate to turn it into time.
    /// </summary>
    public TimeSpan? LagFor(string database)
    {
        if (Role == NodeRole.Primary)
        {
            return TimeSpan.Zero;
        }

        var status = CachedStatus();
        var followed = database is null
            ? status.Followed
            : status.Followed.Where(f => string.Equals(f.Name, database, StringComparison.OrdinalIgnoreCase)).ToList();
        if ((database is not null && followed.Count == 0) || status.LastReplyFromPrimary is not { } reply)
        {
            return null;
        }

        var age = DateTimeOffset.UtcNow - reply;
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        if (followed.All(f => f.Lag == 0))
        {
            return status.ConnectedToPrimary && age < CaughtUpReply ? TimeSpan.Zero : age;
        }

        var behind = TimeSpan.Zero;
        foreach (var f in followed.Where(f => f.Lag > 0))
        {
            if (!_commitRates.TryGetValue(f.Name, out var rate) || rate <= 0)
            {
                return null;
            }

            var time = TimeSpan.FromSeconds(f.Lag / rate);
            if (time > behind)
            {
                behind = time;
            }
        }

        return age + behind;
    }

    private ReplicaStatus CachedStatus()
    {
        var at = Interlocked.Read(ref _statusAt);
        if (_status is { } cached && at >= 0 && Since(at) < StatusCache)
        {
            return cached;
        }

        var fresh = _replication.Status();
        _status = fresh;
        Interlocked.Exchange(ref _statusAt, Now);
        return fresh;
    }

    /// <summary>
    /// Spec 004 R5.2: on a node that is not primary, users and grants change beneath memory by replication. One read of
    /// the stamps of <c>-sys-</c> and of <paramref name="database"/>; when they moved, the credentials are read again
    /// before the request is authorized.
    /// </summary>
    public async Task EnsureCredentialsCurrentAsync(string database, CancellationToken cancellationToken)
    {
        if (_security is null || Role == NodeRole.Primary)
        {
            return;
        }

        var key = database ?? "";
        var stamp = await _security.SecurityStampAsync(key, cancellationToken).ConfigureAwait(false);
        if (_securityStamps.TryGetValue(key, out var loaded) && loaded == stamp)
        {
            return;
        }

        await _credentials.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_securityStamps.TryGetValue(key, out loaded) && loaded == stamp)
            {
                return;
            }

            await _catalog.ReloadAsync(cancellationToken).ConfigureAwait(false);
            _securityStamps[key] = stamp;
        }
        finally
        {
            _credentials.Release();
        }
    }

    /// <summary>R6.2: the operator sets the policy on the primary; it is kept in <c>-sys-</c>, which replicates.</summary>
    public async Task<ReadPolicy> SetPolicyAsync(string mode, long? maxLagMs, CancellationToken cancellationToken)
    {
        if (Role != NodeRole.Primary)
        {
            throw new NotPrimaryException("The read policy is set on the primary.", KnownPrimary?.Api, Epoch);
        }

        mode ??= _policy.Mode;
        if (mode is not (ReadPolicy.Any or ReadPolicy.PrimaryOnly))
        {
            throw new InvalidParameterException($"The read policy's mode is '{mode}'; it is 'any' or 'primary'.", field: "mode");
        }

        if (maxLagMs is <= 0)
        {
            throw new InvalidParameterException("The read policy's maxLag is a duration above 0.", field: "maxLag");
        }

        var policy = new ReadPolicy(mode, maxLagMs ?? _policy.MaxLagMs);
        await _replication.WriteClusterSettingAsync("read-policy", JsonSerializer.Serialize(policy, Json), cancellationToken).ConfigureAwait(false);
        _policy = policy;
        _logger.LogInformation("The read policy is now {Mode} within {MaxLag} ms, set by the operator.", policy.Mode, policy.MaxLagMs);
        UpdateReadMap();
        return policy;
    }

    /// <summary>On becoming primary: the policy as the cluster last kept it.</summary>
    private async Task LoadPolicyAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await _replication.ReadClusterSettingAsync("read-policy", cancellationToken).ConfigureAwait(false) is { } stored
                && JsonSerializer.Deserialize<ReadPolicy>(stored, Json) is { } policy)
            {
                _policy = policy;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "The stored read policy could not be read; the default applies.");
        }
    }

    /// <summary>On the primary, every second: commit rates, then the map (R6.1, R6.3).</summary>
    private void SampleCommitRates()
    {
        var now = Now;
        foreach (var (database, position) in _replication.LatestPositions())
        {
            if (_positions.TryGetValue(database, out var last) && now > last.At)
            {
                var rate = (position - last.Position) * 1000.0 / (now - last.At);
                _commitRates[database] = _commitRates.TryGetValue(database, out var previous) ? (previous + rate) / 2 : rate;
            }

            _positions[database] = (position, now);
        }
    }

    private void UpdateReadMap()
    {
        var status = CachedStatus();
        var policy = _policy;
        var nodes = new List<ReadMapNode>
        {
            new(Self.Name, Self.Api, RoleName(NodeRole.Primary), Self.Priority,
                _replication.LatestPositions().Keys.ToDictionary(d => d, _ => true, StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, long>(), InFlight),
        };

        foreach (var peer in _peers.Values.OrderBy(p => Rank(p.Node)))
        {
            var report = peer.Last;
            var alive = report is not null && Since(peer.LastSuccess) < Fresh;
            var readable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var lag = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (alive)
            {
                foreach (var slot in status.Standbys.Where(s => s.StandbyNodeId == report.NodeId))
                {
                    lag[slot.Database] = (long)slot.LagTime.TotalMilliseconds;
                    readable[slot.Database] = report.Role == RoleName(NodeRole.Standby)
                        && slot.State == "active"
                        && slot.LagTime <= policy.MaxLag;
                }
            }

            nodes.Add(new ReadMapNode(peer.Node.Name, peer.Node.Api, alive ? report.Role : "unreachable", peer.Node.Priority,
                readable, lag, alive ? report.InFlight : 0));
        }

        // R6.3: a reader qualifies when it is within the bound on every database it follows; one behind on any of them
        // has stopped keeping up, though an idle database shows no lag.
        var anyReader = nodes.Skip(1).Any(n => n.Readable.Count > 0 && n.Readable.Values.All(r => r));
        var published = policy.Mode == ReadPolicy.PrimaryOnly || !anyReader ? ReadPolicy.PrimaryOnly : ReadPolicy.Any;
        if (published != _publishedMode && policy.Mode == ReadPolicy.Any)
        {
            if (published == ReadPolicy.PrimaryOnly)
            {
                _logger.LogWarning("Reads go to the primary only: no reader is within {MaxLag} ms.", policy.MaxLagMs);
            }
            else
            {
                _logger.LogInformation("Reads may go to any node again: a reader is within {MaxLag} ms.", policy.MaxLagMs);
            }
        }

        _publishedMode = published;

        // R5.1 of the design: the version moves on a role, readability, policy, or a lag or load bucket.
        var signature = string.Join(";",
            nodes.Select(n => $"{n.Name}:{n.Role}:{string.Join(",", n.Readable.Where(r => r.Value).Select(r => r.Key).OrderBy(k => k))}"
                + $":{string.Join(",", n.LagMs.OrderBy(l => l.Key).Select(l => $"{l.Key}={LagBucket(l.Value)}"))}:{LoadBucket(n.Load)}"))
            + $"|{published}|{policy.Mode}|{policy.MaxLagMs}";
        var version = MapVersion;
        if (signature != _mapSignature)
        {
            _mapSignature = signature;
            version = Interlocked.Increment(ref _mapVersion);
        }

        _map = new ReadMap(version, published, policy.MaxLagMs, policy.Mode, nodes, "primary");
    }

    /// <summary>On a reader: the policy, the published mode, the commit rates and the map's version, from the primary's status.</summary>
    private void LearnFromPrimary(PeerReport report)
    {
        if (report.Policy is { } policy)
        {
            _policy = policy;
        }

        if (report.PublishedMode is { } mode)
        {
            _publishedMode = mode;
        }

        foreach (var (database, rate) in report.CommitRates ?? new Dictionary<string, double>())
        {
            _commitRates[database] = rate;
        }

        var version = MapVersion;
        while (report.MapVersion > version)
        {
            var was = Interlocked.CompareExchange(ref _mapVersion, report.MapVersion, version);
            if (was == version)
            {
                break;
            }

            version = was;
        }
    }

    private static string LagBucket(long ms) => ms switch
    {
        0 => "0",
        <= 10 => "10ms",
        <= 100 => "100ms",
        <= 1_000 => "1s",
        _ => ">1s",
    };

    private static int LoadBucket(int load) => load <= 0 ? 0 : 1 << (int)Math.Ceiling(Math.Log2(load));

    /// <summary>Parses <c>Stow-Max-Lag</c>: milliseconds, or a number with <c>ms</c> or <c>s</c>.</summary>
    public static TimeSpan ParseMaxLag(string text)
    {
        var value = text.Trim();
        var (number, scale) = value.EndsWith("ms", StringComparison.OrdinalIgnoreCase) ? (value[..^2], 1.0)
            : value.EndsWith('s') || value.EndsWith('S') ? (value[..^1], 1000.0)
            : (value, 1.0);
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && amount >= 0
            ? TimeSpan.FromMilliseconds(amount * scale)
            : throw new InvalidParameterException(
                $"Stow-Max-Lag is '{text}'; it is a duration such as 500ms or 2s.", field: "Stow-Max-Lag");
    }
}

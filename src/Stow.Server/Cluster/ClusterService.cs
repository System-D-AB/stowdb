using Stow.Hosting;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Hosting;

namespace Stow.Server.Cluster;

/// <summary>StowDB's role for a node (spec 003 design § 4): SystemD.Crystal's, with a standby split by whether it has caught up.</summary>
public enum NodeRole
{
    Primary,
    Standby,
    Syncing,
    Fenced,
}

/// <summary>What a node says of itself to its peers (<c>_peer/status</c>).</summary>
/// <summary>
/// What a node says of itself to its peers (<c>_peer/status</c>). Spec 004 adds its reads in flight, and, from the
/// primary, the read policy, the published mode, the commit rate per database and the read map's version (design § 5.2).
/// </summary>
public sealed record PeerReport(
    string Name,
    string NodeId,
    string Role,
    long Epoch,
    string Primary,
    bool Connected,
    bool Willing,
    int InFlight = 0,
    long MapVersion = 0,
    ReadPolicy Policy = null,
    string PublishedMode = null,
    IReadOnlyDictionary<string, double> CommitRates = null);

/// <summary>A node's answer to a client's <c>_elect</c> (spec 003 R5.2).</summary>
public sealed record ElectAnswer(string Answer, long Epoch, string Primary = null, string Reason = null)
{
    public const string IsPrimary = "primary";
    public const string Promoted = "promoted";
    public const string Follow = "follow";
    public const string Unwilling = "unwilling";
}

/// <summary>A cluster operation refused, with the protocol's code (spec 003 design § 12).</summary>
public sealed class ClusterRefusedException : StowException
{
    public ClusterRefusedException(string code, int status, string message) : base(message)
    {
        Code = code;
        Status = status;
    }

    public string Code { get; }

    public int Status { get; }
}

/// <summary>
/// Spec 003: who leads. StowDB's policy over SystemD.Crystal's replication (V64, V65): the role view, the peer watcher,
/// <c>_elect</c>, the fence backstop, takeover, goodbye, rejoin and quarantine. Every role change runs under one gate,
/// one at a time; a timer never promotes, a client's <c>_elect</c> or an operator does.
/// </summary>
[OperationalHostedService]
public sealed partial class ClusterService : IHostedService, IAsyncDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(1);

    /// <summary>How recent an answer must be to count as what a peer is now: this pass or the one before.</summary>
    private static readonly TimeSpan Fresh = PollInterval + CallTimeout + CallTimeout;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>R11.3: every _elect answer, by answer.</summary>
    private static readonly System.Diagnostics.Metrics.Counter<long> Elections = Stow.Server.Observability.StowMeter.Meter.CreateCounter<long>(
        "stow.cluster.elections", "{election}", "The _elect requests this node answered, by answer.");

    private readonly ClusterOptions _options;
    private readonly IStowReplication _replication;
    private readonly IAuthCatalog _catalog;
    private readonly IStowSecurityStore _security;
    private bool _policyLoaded;
    private readonly ILogger _logger;
    private readonly HttpClient _http;
    private readonly string _stateFile;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private readonly ConcurrentDictionary<string, PeerView> _peers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _takeoverTokens = new(StringComparer.Ordinal);
    private readonly long _started = Now;
    private readonly CancellationTokenSource _stop = new();
    private Task _worker = Task.CompletedTask;
    private volatile bool _promoting;
    private volatile bool _rejoining;
    private volatile bool _caughtUp;
    private volatile bool _backstopFenced;
    private volatile string _primaryName;
    private volatile IReadOnlyList<string> _pendingResync = [];
    private long _lastClientContact = Now;
    private long _lastPeerContact = Now;

    public ClusterService(StowServerOptions server, IStowReplication replication, IAuthCatalog catalog, ILogger<ClusterService> logger)
    {
        ArgumentNullException.ThrowIfNull(server);
        _options = server.Cluster ?? throw new ArgumentException("The server has no cluster options.", nameof(server));
        _replication = replication;
        _catalog = catalog;
        _security = replication as IStowSecurityStore;
        _logger = logger;
        _stateFile = Path.Combine(server.DataDir, "cluster-node.json");
        _http = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = CallTimeout,
            PooledConnectionLifetime = TimeSpan.FromSeconds(30),
        })
        { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        foreach (var peer in _options.Peers)
        {
            _peers[peer.Name] = new PeerView(peer);
        }

        _caughtUp = ReadCaughtUp();
        _replication.Events += OnReplicationEvent;

        // R11.3: the role (0 primary, 1 standby, 2 syncing, 3 fenced) and the epoch, as gauges.
        Stow.Server.Observability.StowMeter.Meter.CreateObservableGauge(
            "stow.cluster.role", () => (int)Role, "{role}", "This node's role: 0 primary, 1 standby, 2 syncing, 3 fenced.");
        Stow.Server.Observability.StowMeter.Meter.CreateObservableGauge(
            "stow.cluster.epoch", () => Epoch, "{epoch}", "This node's epoch.");

        // Spec 004 R10.2.
        Stow.Server.Observability.StowMeter.Meter.CreateObservableGauge(
            "stow.cluster.read_mode", () => _publishedMode == ReadPolicy.Any ? 1 : 0, "{mode}", "1 when reads may go to any node, 0 when to the primary only.");
        Stow.Server.Observability.StowMeter.Meter.CreateObservableGauge(
            "stow.read.lag", () => Role == NodeRole.Primary
                ? []
                : SafeStatus()?.Followed.Select(f => new System.Diagnostics.Metrics.Measurement<double>(
                    LagFor(f.Name)?.TotalMilliseconds ?? double.NaN, new KeyValuePair<string, object>("database", f.Name))) ?? [],
            "ms", "This node's lag behind its primary, per database.");
    }

    public ClusterNode Self => _options.Self;

    public ClusterOptions Options => _options;

    public long Epoch => _replication.Epoch;

    /// <summary>The role clients and peers see. A node promoting or rejoining is not yet a primary.</summary>
    public NodeRole Role => _replication.Role switch
    {
        ReplicaRole.Primary when !_promoting && !_rejoining => NodeRole.Primary,
        ReplicaRole.Primary => NodeRole.Fenced,
        ReplicaRole.Fenced => NodeRole.Fenced,
        _ => _caughtUp ? NodeRole.Standby : NodeRole.Syncing,
    };

    /// <summary>The primary this node knows of, itself included.</summary>
    public ClusterNode KnownPrimary =>
        Role == NodeRole.Primary ? Self : _primaryName is { } name ? _options.Nodes.FirstOrDefault(n => n.Name == name) : null;

    public static string RoleName(NodeRole role) => role.ToString().ToLowerInvariant();

    public void NoteClientContact() => Interlocked.Exchange(ref _lastClientContact, Now);

    public void NotePeerContact() => Interlocked.Exchange(ref _lastPeerContact, Now);

    /// <summary>Asks the watcher to look at its peers now (R4.2, R7.2).</summary>
    public void Wake() => _wake.Release();

    // ---- lifetime ----

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // R2: every node listens; a node that is not primary follows the primary it last followed, or the one its peers
        // report (the watcher's first pass).
        _replication.Listen();
        if (_replication.Role != ReplicaRole.Primary && _replication.Status().FollowedPrimary is { } followed)
        {
            _primaryName = _options.Nodes.FirstOrDefault(n => n.Replication == followed)?.Name;
        }

        _logger.LogInformation(
            "Cluster node '{Node}' started as {Role} at epoch {Epoch}.", Self.Name, RoleName(Role), Epoch);
        // The loop starts here and yields at its first call to a peer; it holds no thread while it waits.
        _worker = RunAsync(_stop.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (!_stop.IsCancellationRequested)
        {
            await _stop.CancelAsync().ConfigureAwait(false);
        }

        try
        {
            await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _replication.Events -= OnReplicationEvent;
        _http.Dispose();
        _stop.Dispose();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await PollPeersAsync(stop).ConfigureAwait(false);
                await _gate.WaitAsync(stop).ConfigureAwait(false);
                try
                {
                    await StepAsync(stop).ConfigureAwait(false);
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The cluster watcher's pass failed; it runs again in a second.");
            }

            try
            {
                await _wake.WaitAsync(PollInterval, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // ---- the watcher (design § 7) ----

    private async Task PollPeersAsync(CancellationToken cancellationToken) =>
        await Task.WhenAll(_peers.Values.Select(p => AskStatusAsync(p, cancellationToken))).ConfigureAwait(false);

    private async Task<PeerReport> AskStatusAsync(PeerView peer, CancellationToken cancellationToken)
    {
        try
        {
            var report = await CallAsync<PeerReport>(peer.Node, HttpMethod.Get, "/v2/_cluster/_peer/status", null, CallTimeout, cancellationToken)
                .ConfigureAwait(false);
            peer.Succeeded(report);
            NotePeerContact();
            return report;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            peer.Failed(ex is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError });
            return null;
        }
    }

    private async Task StepAsync(CancellationToken cancellationToken)
    {
        switch (_replication.Role)
        {
            case ReplicaRole.Primary:
                if (!_policyLoaded && !_promoting)
                {
                    await LoadPolicyAsync(cancellationToken).ConfigureAwait(false);
                    _policyLoaded = true;
                }

                if (!_promoting && !_rejoining)
                {
                    // Spec 004 R6: the commit rates and the read map, every second.
                    SampleCommitRates();
                    UpdateReadMap();
                }

                if (LivePrimaryPeer(atLeastEpoch: Epoch) is { } other && Outranks(other))
                {
                    // R5.5: a higher epoch, or the same epoch at a higher priority: this node yields.
                    _logger.LogWarning(
                        "Node '{Node}' yields to primary '{Other}' at epoch {Epoch}.", Self.Name, other.Node.Name, other.Last.Epoch);
                    await YieldAsync(other.Node, cancellationToken).ConfigureAwait(false);
                    return;
                }

                // R5.6: the fence backstop. A single node has nothing to fail over to, and no backstop.
                if (_peers.Count > 0 && Since(_lastClientContact) >= _options.FenceAfter && Since(_lastPeerContact) >= _options.FenceAfter)
                {
                    _replication.Fence($"isolated: no client request and no peer contact for {_options.FenceAfter.TotalSeconds:0} s");
                    _backstopFenced = true;
                    _logger.LogWarning(
                        "Primary '{Node}' fenced itself at epoch {Epoch}: no client and no peer for {Seconds} s.",
                        Self.Name, Epoch, _options.FenceAfter.TotalSeconds);
                }

                return;

            case ReplicaRole.Fenced:
                if (LivePrimaryPeer(atLeastEpoch: Epoch) is { } successor && Outranks(successor))
                {
                    await YieldAsync(successor.Node, cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (_backstopFenced && (Since(_lastClientContact) < _options.FenceAfter || Since(_lastPeerContact) < _options.FenceAfter))
                {
                    try
                    {
                        _replication.Unfence("contact restored");
                        _backstopFenced = false;
                        _logger.LogWarning("Primary '{Node}' unfenced at epoch {Epoch}: contact restored.", Self.Name, Epoch);
                    }
                    catch (InvalidOperationException ex)
                    {
                        // Another node has been primary since: the watcher's next answer makes this node follow it.
                        _backstopFenced = false;
                        _logger.LogWarning("Node '{Node}' could not unfence: {Reason}", Self.Name, ex.Message);
                    }
                }

                return;

            default:
                await StandbyStepAsync(cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    private async Task StandbyStepAsync(CancellationToken cancellationToken)
    {
        // R7.3: a standby follows a primary seen at an epoch not below its own.
        if (LivePrimaryPeer(atLeastEpoch: Epoch) is { } primary && primary.Node.Name != _primaryName)
        {
            _replication.Follow(primary.Node.Replication);
            _logger.LogWarning(
                "Node '{Node}' follows primary '{Primary}' at epoch {Epoch}.", Self.Name, primary.Node.Name, primary.Last.Epoch);
            _primaryName = primary.Node.Name;
        }

        // Spec 004: what the primary publishes for reads; and the credentials, when their stamp moved.
        if (_primaryName is { } followed && _peers.TryGetValue(followed, out var view) && view.Last is { Role: "primary" } report)
        {
            LearnFromPrimary(report);
        }

        await EnsureCredentialsCurrentAsync(null, cancellationToken).ConfigureAwait(false);

        // R2.3: syncing until it has once applied everything its primary has.
        if (!_caughtUp && _replication.HasSystemDatabase)
        {
            var status = _replication.Status();
            if (status.ConnectedToPrimary && status.Followed.Count > 0 && status.Followed.All(f => f.Lag == 0))
            {
                SetCaughtUp(true);
                _logger.LogInformation("Node '{Node}' has caught up with its primary: it is a standby.", Self.Name);
            }
        }
    }

    /// <summary>A role change: every open view and every credential is read afresh (003 R3.2, 004 R4, R5).</summary>
    private async Task RefreshCredentialsAsync(CancellationToken cancellationToken)
    {
        await _replication.RefreshAsync(cancellationToken).ConfigureAwait(false);
        await _catalog.ReloadAsync(cancellationToken).ConfigureAwait(false);
        _securityStamps.Clear();
    }

    /// <summary>A peer that answered as primary within the last W, at an epoch not below <paramref name="atLeastEpoch"/>.</summary>
    private PeerView LivePrimaryPeer(long atLeastEpoch) => _peers.Values
        .Where(p => p.Last is { Role: "primary" } && p.Last.Epoch >= atLeastEpoch && Since(p.LastSuccess) < Fresh)
        .OrderByDescending(p => p.Last.Epoch)
        .ThenBy(p => p.Node.Priority)
        .FirstOrDefault();

    /// <summary>Whether <paramref name="peer"/>, a primary, leads this node: a higher epoch, or the same at a higher priority.</summary>
    private bool Outranks(PeerView peer) =>
        peer.Last.Epoch > Epoch || (peer.Last.Epoch == Epoch && Rank(peer.Node) < Rank(Self));

    private static int Rank(ClusterNode node) => node.Priority == 0 ? int.MaxValue : node.Priority;

    // ---- willingness (R5.3) ----

    /// <summary>R5.3 condition 2: this node has lost its primary for W, by SystemD.Crystal's link or by StowDB's own contact.</summary>
    private bool HasLostPrimary(out string why)
    {
        var status = _replication.Status();
        var w = _options.WillingAfter;
        var crystalSilent = !status.ConnectedToPrimary
            && (status.LastReplyFromPrimary is not { } reply || DateTimeOffset.UtcNow - reply >= w);
        var peerSilent = _primaryName is { } name && _peers.TryGetValue(name, out var view)
            ? Since(view.LastSuccess) >= w
            : Since(_started) >= w;
        why = crystalSilent ? "the replication link has been silent for W" : peerSilent ? "the primary has not answered for W" : null;
        return crystalSilent || peerSilent;
    }

    private PeerReport ReportSelf() => new(
        Self.Name,
        _replication.NodeId,
        RoleName(Role),
        Epoch,
        KnownPrimary?.Name,
        _replication.Role != ReplicaRole.Primary && SafeStatus()?.ConnectedToPrimary == true,
        Role == NodeRole.Standby && HasLostPrimary(out _),
        InFlight,
        MapVersion,
        Role == NodeRole.Primary ? _policy : null,
        Role == NodeRole.Primary ? _publishedMode : null,
        Role == NodeRole.Primary ? new Dictionary<string, double>(_commitRates) : null);

    private ReplicaStatus SafeStatus()
    {
        try
        {
            return _replication.Status();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public PeerReport Report() => ReportSelf();

    /// <summary>
    /// R5.3 conditions 2 to 4, asked now. Null when they hold; otherwise the answer to give. A higher-priority peer that
    /// answers as a standby, primary or willing node is alive and leads; one that cannot be reached counts as gone only
    /// when it refuses the connection or has been silent for W (a slow peer counts as alive).
    /// </summary>
    private async Task<ElectAnswer> CheckTakeOverAsync(CancellationToken cancellationToken)
    {
        if (!HasLostPrimary(out _))
        {
            return KnownPrimary is { } known
                ? new ElectAnswer(ElectAnswer.Follow, Epoch, known.Api, "the link to the primary is alive")
                : new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: "the link to the primary is alive");
        }

        if (_primaryName is { } name && _peers.TryGetValue(name, out var lost)
            && await AskStatusAsync(lost, cancellationToken).ConfigureAwait(false) is { Role: "primary" } answered)
        {
            return new ElectAnswer(ElectAnswer.Follow, answered.Epoch, lost.Node.Api, "the primary's API answers as primary");
        }

        foreach (var peer in _peers.Values.Where(p => p.Node.Priority > 0 && Rank(p.Node) < Rank(Self)).OrderBy(p => p.Node.Priority))
        {
            var report = await AskStatusAsync(peer, cancellationToken).ConfigureAwait(false);
            if (report is { Role: "primary" })
            {
                return new ElectAnswer(ElectAnswer.Follow, report.Epoch, peer.Node.Api, $"node '{peer.Node.Name}' is primary");
            }

            if (report is { Role: "standby" } || report is { Willing: true })
            {
                return new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: $"higher-priority node '{peer.Node.Name}' is alive");
            }

            if (report is null && !peer.Refused && Since(peer.LastSuccess) < _options.WillingAfter)
            {
                return new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: $"higher-priority node '{peer.Node.Name}' is not yet known to be gone");
            }
        }

        return null;
    }

    // ---- elections (design § 6.2) ----

    /// <summary>
    /// A client's <c>_elect</c>. It runs to its end even if the client stops waiting (its token is not the request's): a
    /// client asked, and its next walk finds the answer as <c>primary</c>.
    /// </summary>
    public async Task<ElectAnswer> ElectAsync(long clientEpoch, string principal, CancellationToken cancellationToken)
    {
        var answer = await DecideAsync(clientEpoch, principal, cancellationToken).ConfigureAwait(false);
        Elections.Add(1, new KeyValuePair<string, object>("answer", answer.Answer));
        _logger.LogDebug("_elect from '{Principal}' at epoch {Epoch}: {Answer} {Reason}", principal, clientEpoch, answer.Answer, answer.Reason);
        return answer;
    }

    private async Task<ElectAnswer> DecideAsync(long clientEpoch, string principal, CancellationToken cancellationToken)
    {
        if (Role == NodeRole.Primary)
        {
            NoteClientContact();
            return new ElectAnswer(ElectAnswer.IsPrimary, Epoch, Self.Api);
        }

        if (clientEpoch > Epoch)
        {
            Wake();
            return new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: "this node is behind the epoch the client has seen");
        }

        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false))
        {
            return new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: "this node is changing its role");
        }

        try
        {
            switch (Role)
            {
                case NodeRole.Primary:
                    return new ElectAnswer(ElectAnswer.IsPrimary, Epoch, Self.Api);
                case NodeRole.Syncing:
                    return new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: "this node is syncing: it has not caught up with a primary");
                case NodeRole.Fenced:
                    return new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: "this node is fenced");
            }

            if (Self.Priority == 0)
            {
                return new ElectAnswer(ElectAnswer.Unwilling, Epoch, Reason: "this node is read-only (priority 0)");
            }

            if (await CheckTakeOverAsync(cancellationToken).ConfigureAwait(false) is { } refusal)
            {
                return refusal;
            }

            var epoch = await PromoteUnderGateAsync($"elected by client '{principal}'", clientEpoch, cancellationToken).ConfigureAwait(false);
            return new ElectAnswer(ElectAnswer.Promoted, epoch, Self.Api);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>R5.4: promotion at one above every epoch this node has heard of, then the announcement to every peer.</summary>
    private async Task<long> PromoteUnderGateAsync(string reason, long clientEpoch, CancellationToken cancellationToken)
    {
        var floor = 1 + Math.Max(Math.Max(Epoch, clientEpoch), _peers.Values.Select(p => p.Last?.Epoch ?? 0).DefaultIfEmpty(0).Max());
        var previous = _primaryName;
        _promoting = true;
        long epoch;
        try
        {
            _replication.StopFollowing();
            epoch = _replication.Promote(reason, floor);
            await RefreshCredentialsAsync(cancellationToken).ConfigureAwait(false);
            await LoadPolicyAsync(cancellationToken).ConfigureAwait(false);
            _policyLoaded = true;
            _primaryName = Self.Name;
            SetCaughtUp(true);
            NoteClientContact();
            NotePeerContact();
        }
        finally
        {
            _promoting = false;
        }

        _logger.LogWarning(
            "Node '{Node}' is primary at epoch {Epoch} ({Reason}); the previous primary was '{Previous}'.",
            Self.Name, epoch, reason, previous ?? "unknown");
        if (_pendingResync.Count > 0)
        {
            _logger.LogWarning(
                "Node '{Node}' was promoted with databases still marked for a re-copy, served as they stand: {Databases}.",
                Self.Name, string.Join(", ", _pendingResync));
        }

        // Not awaited: the promotion is done; a peer the announcement misses learns of it from its watcher.
        _ = AnnounceAsync(epoch);
        return epoch;
    }

    private async Task AnnounceAsync(long epoch)
    {
        foreach (var peer in _peers.Values)
        {
            try
            {
                await CallAsync<JsonElement>(peer.Node, HttpMethod.Post, "/v2/_cluster/_peer/announce",
                    new { name = Self.Name, epoch }, CallTimeout, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // A peer that is not reached learns of this primary from its watcher.
            }
        }
    }

    /// <summary>A peer announced itself primary (R7.3): the watcher acts at once.</summary>
    public void OnAnnounce(string name, long epoch)
    {
        _logger.LogInformation("Node '{Node}' heard '{Primary}' announce itself primary at epoch {Epoch}.", Self.Name, name, epoch);
        if (_peers.TryGetValue(name, out var peer))
        {
            peer.Succeeded((peer.Last ?? new PeerReport(name, null, "primary", epoch, name, false, false)) with { Role = "primary", Epoch = epoch, Primary = name });
        }

        Wake();
    }

    // ---- yield and rejoin (R5.5, R8) ----

    private async Task YieldAsync(ClusterNode successor, CancellationToken cancellationToken)
    {
        if (!_options.AutoRejoin)
        {
            if (_replication.Role == ReplicaRole.Primary)
            {
                _replication.Fence($"yielded to '{successor.Name}'; autoRejoin is off");
            }

            _logger.LogWarning("Node '{Node}' fenced: '{Primary}' leads, and autoRejoin is off; rejoin by command.", Self.Name, successor.Name);
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.QuarantineRoot) && _replication.Role == ReplicaRole.Fenced)
        {
            // Refused and logged once already: the node stays fenced until the operator rejoins it (R8.2).
            return;
        }

        try
        {
            await RejoinUnderGateAsync(successor, discardDivergent: false, cancellationToken).ConfigureAwait(false);
        }
        catch (ClusterRefusedException)
        {
            // Logged where it was refused.
        }
    }

    /// <summary>R8.1: stand down with a report, quarantine what was written beyond the successor, then follow it.</summary>
    private async Task RejoinUnderGateAsync(ClusterNode successor, bool discardDivergent, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.QuarantineRoot) && !discardDivergent)
        {
            if (_replication.Role == ReplicaRole.Primary)
            {
                _replication.Fence("rejoin needs cluster.quarantineRoot");
            }

            _logger.LogError(
                "Node '{Node}' cannot rejoin '{Primary}': there is no cluster.quarantineRoot to keep its divergent writes; it stays fenced.",
                Self.Name, successor.Name);
            throw new ClusterRefusedException("quarantine_not_configured", 409,
                "A rejoin needs cluster.quarantineRoot to keep this node's divergent writes, or discardDivergent.");
        }

        _rejoining = true;
        try
        {
            if (_replication.Role == ReplicaRole.Fenced)
            {
                // A fenced node writes no report on demotion: lifted first (refused if another node has been primary
                // since, when there is nothing of its own to report).
                try
                {
                    _replication.Unfence("rejoining");
                }
                catch (InvalidOperationException)
                {
                }
            }

            var epoch = Epoch;
            string reportPath = null;
            if (_replication.Role == ReplicaRole.Primary)
            {
                _replication.Demote();
                reportPath = ReportPathOf(_replication.LastReconciliationReport);
            }

            if (!string.IsNullOrWhiteSpace(_options.QuarantineRoot))
            {
                await QuarantineAsync(epoch, reportPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _logger.LogWarning(
                    "Node '{Node}' rejoins '{Primary}' discarding its divergent writes, by request. Report: {Report}",
                    Self.Name, successor.Name, ReadReport(reportPath) ?? "none");
            }

            _replication.Follow(successor.Replication);
            _primaryName = successor.Name;
            _backstopFenced = false;
            SetCaughtUp(false);
            await RefreshCredentialsAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Node '{Node}' rejoined as a standby of '{Primary}'.", Self.Name, successor.Name);
        }
        finally
        {
            _rejoining = false;
        }
    }

    private async Task QuarantineAsync(long epoch, string reportPath, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(_options.QuarantineRoot);
        var label = $"quarantine-e{epoch}-{Self.Name}";
        var set = await _replication.QuarantineAsync(Path.Combine(root, "sets"), label, cancellationToken).ConfigureAwait(false);
        var reports = Directory.CreateDirectory(Path.Combine(root, "reports"));
        var record = new QuarantineRecord(set.SetId, label, Self.Name, epoch, set.Taken, set.Databases, ReadReport(reportPath));
        await File.WriteAllTextAsync(Path.Combine(reports.FullName, set.SetId + ".json"), JsonSerializer.Serialize(record, Json), cancellationToken)
            .ConfigureAwait(false);
        _logger.LogWarning("Node '{Node}' quarantined its store as backup set {Set} ({Label}).", Self.Name, set.SetId, label);
    }

    public sealed record QuarantineRecord(
        string SetId,
        string Label,
        string Node,
        long Epoch,
        DateTimeOffset Taken,
        IReadOnlyList<string> Databases,
        string Report);

    public IReadOnlyList<QuarantineRecord> Quarantines()
    {
        if (string.IsNullOrWhiteSpace(_options.QuarantineRoot))
        {
            return [];
        }

        var reports = Path.Combine(Path.GetFullPath(_options.QuarantineRoot), "reports");
        return Directory.Exists(reports)
            ? Directory.GetFiles(reports, "*.json")
                .Select(f => JsonSerializer.Deserialize<QuarantineRecord>(File.ReadAllText(f), Json))
                .OrderBy(r => r.Taken)
                .ToList()
            : [];
    }

    /// <summary>SystemD.Crystal names its report's file in the demotion's detail.</summary>
    private static string ReportPathOf(string report) => report;

    private static string ReadReport(string path)
    {
        try
        {
            return path is not null && File.Exists(path) ? File.ReadAllText(path) : path;
        }
        catch (IOException)
        {
            return path;
        }
    }

    // ---- operator commands (R6) ----

    public async Task<object> TakeoverAsync(string confirm, string principal, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_replication.Role != ReplicaRole.Standby)
            {
                throw new ClusterRefusedException("not_primary", 409, $"A takeover is made on a standby; this node is {RoleName(Role)}.");
            }

            if (await CheckTakeOverAsync(cancellationToken).ConfigureAwait(false) is { } refusal)
            {
                throw new ClusterRefusedException("primary_available", 409, $"Takeover refused: {refusal.Reason}.");
            }

            if (confirm is null)
            {
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                var expires = DateTimeOffset.UtcNow.AddMinutes(5);
                _takeoverTokens[token] = expires;
                var status = _replication.Status();
                return new
                {
                    databases = status.Followed.Select(f => new { name = f.Name, position = f.Position, primaryLatest = f.PrimaryLatest, lag = f.Lag }),
                    lastReplyFromPrimary = status.LastReplyFromPrimary,
                    pendingResync = _pendingResync,
            reads = DescribeReads(),
                    syncing = !_caughtUp,
                    confirm = token,
                    expires,
                };
            }

            if (!_takeoverTokens.TryRemove(confirm, out var until) || until < DateTimeOffset.UtcNow)
            {
                throw new ClusterRefusedException("invalid_parameter", 400, "The confirmation token is unknown, used or expired; ask for a new loss report.");
            }

            var epoch = await PromoteUnderGateAsync($"manual takeover by '{principal}'", 0, cancellationToken).ConfigureAwait(false);
            return new { promoted = true, epoch };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<object> GoodbyeAsync(string to, TimeSpan timeout, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Role != NodeRole.Primary)
            {
                throw new NotPrimaryException("A goodbye is made on the primary.", KnownPrimary?.Api, Epoch);
            }

            var candidates = _peers.Values.Where(p => p.Node.Priority > 0 && (to is null || p.Node.Name == to)).OrderBy(p => p.Node.Priority).ToList();
            if (to is not null && candidates.Count == 0)
            {
                throw new ClusterRefusedException("successor_unreachable", 409, $"There is no node '{to}' that can be primary in the roster.");
            }

            PeerView successor = null;
            foreach (var candidate in candidates)
            {
                if (await AskStatusAsync(candidate, cancellationToken).ConfigureAwait(false) is { Role: "standby" })
                {
                    successor = candidate;
                    break;
                }
            }

            if (successor is null)
            {
                throw new ClusterRefusedException("successor_unreachable", 409,
                    to is null ? "No standby that has caught up answers; this node stays primary." : $"Node '{to}' does not answer as a standby that has caught up; this node stays primary.");
            }

            IReadOnlyList<Stow.Engine.SteppedDownDatabase> stepped;
            try
            {
                stepped = await _replication.StepDownAsync(successor.Last.NodeId, timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                throw new ClusterRefusedException("successor_behind", 409,
                    $"Node '{successor.Node.Name}' did not catch up within {timeout.TotalSeconds:0} s; this node stays primary.");
            }

            long epoch;
            try
            {
                var answer = await CallAsync<JsonElement>(successor.Node, HttpMethod.Post, "/v2/_cluster/_peer/promote",
                    new { from = Self.Name, floor = Epoch + 1 }, TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
                epoch = answer.GetProperty("epoch").GetInt64();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
            {
                _logger.LogError(ex, "Goodbye: '{Successor}' did not promote after this node stood down.", successor.Node.Name);
                throw new ClusterRefusedException("handover_incomplete", 502,
                    $"This node stood down, and '{successor.Node.Name}' did not promote; the clients' next walk will elect it.");
            }

            _replication.Follow(successor.Node.Replication);
            _primaryName = successor.Node.Name;
            await RefreshCredentialsAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Node '{Node}' handed over to '{Successor}' at epoch {Epoch}: goodbye.", Self.Name, successor.Node.Name, epoch);
            return new { to = successor.Node.Name, epoch, databases = stepped.Select(s => new { name = s.Name, position = s.Position }) };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The successor's half of a goodbye: the old primary has stood down with nothing lost (R6.3).</summary>
    public async Task<long> PromoteForGoodbyeAsync(string from, long floor, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Role == NodeRole.Primary)
            {
                return Epoch;
            }

            if (Role != NodeRole.Standby)
            {
                throw new ClusterRefusedException("not_primary", 409, $"This node is {RoleName(Role)} and cannot take over.");
            }

            return await PromoteUnderGateAsync($"goodbye from '{from}'", floor - 1, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RejoinAsync(bool discardDivergent, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Role == NodeRole.Primary)
            {
                throw new ClusterRefusedException("conflict", 409, "This node is the primary; a rejoin is made on a node that is not.");
            }

            var primary = LivePrimaryPeer(atLeastEpoch: 0)
                ?? throw new ClusterRefusedException("not_primary", 409, "No primary answers; there is nothing to rejoin yet.");
            await RejoinUnderGateAsync(primary.Node, discardDivergent, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task FenceAsync(string reason, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _replication.Fence(reason ?? "fenced by the operator");
            _logger.LogWarning("Node '{Node}' fenced by the operator.", Self.Name);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UnfenceAsync(string reason, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                _replication.Unfence(reason ?? "unfenced by the operator");
            }
            catch (InvalidOperationException ex)
            {
                throw new ClusterRefusedException("conflict", 409, ex.Message);
            }

            _backstopFenced = false;
            _logger.LogWarning("Node '{Node}' unfenced by the operator.", Self.Name);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary><c>GET /v2/_cluster</c> (R6.1).</summary>
    public object Describe()
    {
        var status = _replication.Status();
        var willing = Role == NodeRole.Standby && Self.Priority > 0 && HasLostPrimary(out _);
        HasLostPrimary(out var lostWhy);
        return new
        {
            node = new { name = Self.Name, nodeId = _replication.NodeId, role = RoleName(Role), epoch = Epoch, priority = Self.Priority },
            primary = KnownPrimary is { } p ? new { name = p.Name, api = p.Api } : null,
            peers = _peers.Values.OrderBy(v => Rank(v.Node)).Select(v => new
            {
                name = v.Node.Name,
                priority = v.Node.Priority,
                reachable = Since(v.LastSuccess) < Fresh,
                role = v.Last?.Role,
                epoch = v.Last?.Epoch,
                lastContactSeconds = v.LastSuccess < 0 ? (double?)null : Math.Round(Since(v.LastSuccess).TotalSeconds, 1),
            }),
            standbys = status.Standbys.Select(s => new
            {
                nodeId = s.StandbyNodeId,
                database = s.Database,
                acknowledged = s.Acknowledged,
                lag = s.LagSequences,
                lagSeconds = s.LagTime.TotalSeconds,
                state = s.State,
            }),
            followed = status.Followed.Select(f => new { name = f.Name, position = f.Position, primaryLatest = f.PrimaryLatest, lag = f.Lag }),
            connectedToPrimary = status.ConnectedToPrimary,
            lastReplyFromPrimary = status.LastReplyFromPrimary,
            wouldBeWilling = willing,
            notWillingBecause = willing ? null
                : Role switch
                {
                    NodeRole.Primary => "this node is the primary",
                    NodeRole.Syncing => "this node is syncing",
                    NodeRole.Fenced => "this node is fenced",
                    _ when Self.Priority == 0 => "this node is read-only (priority 0)",
                    _ => lostWhy is null ? "the link to the primary is alive" : null,
                },
            pendingResync = _pendingResync,
            willingAfterSeconds = _options.WillingAfter.TotalSeconds,
            fenceAfterSeconds = _options.FenceAfter.TotalSeconds,
        };
    }

    // ---- events, state, calls ----

    private void OnReplicationEvent(object sender, ReplicaEvent e)
    {
        switch (e.Kind)
        {
            case ReplicaEventKind.Divergence:
            case ReplicaEventKind.Gap:
                // R2.3: a re-bootstrap makes the node syncing again.
                SetCaughtUp(false);
                break;
            case ReplicaEventKind.Conflict:
                _logger.LogCritical("Two primaries at epoch {Epoch}: {Detail}", e.Epoch, e.Detail);
                Wake();
                break;
            case ReplicaEventKind.PromotedWithPendingResync:
                _pendingResync = [e.Detail];
                break;
            case ReplicaEventKind.EpochChanged:
            case ReplicaEventKind.Demoted:
                Wake();
                break;
        }
    }

    private void SetCaughtUp(bool value)
    {
        if (_caughtUp == value)
        {
            return;
        }

        _caughtUp = value;
        try
        {
            File.WriteAllText(_stateFile + ".tmp", JsonSerializer.Serialize(new { caughtUp = value }));
            File.Move(_stateFile + ".tmp", _stateFile, overwrite: true);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "The node's cluster state could not be written; it is kept in memory.");
        }
    }

    private bool ReadCaughtUp()
    {
        try
        {
            return File.Exists(_stateFile)
                && JsonDocument.Parse(File.ReadAllText(_stateFile)).RootElement.GetProperty("caughtUp").GetBoolean();
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>A signed node-to-node call (R7.1).</summary>
    private async Task<T> CallAsync<T>(ClusterNode node, HttpMethod method, string path, object body, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var bytes = body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body, Json);
        using var request = new HttpRequestMessage(method, new Uri(new Uri(node.Api), path));
        if (body is not null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }

        request.Headers.TryAddWithoutValidation(ClusterAuth.Header,
            ClusterAuth.Sign(_options.Secret, Self.Name, method.Method, path, bytes, DateTimeOffset.UtcNow));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        using var response = await _http.SendAsync(request, deadline.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{method} {node.Api}{path} answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        return await response.Content.ReadFromJsonAsync<T>(Json, deadline.Token).ConfigureAwait(false);
    }

    private static long Now => Environment.TickCount64;

    private static TimeSpan Since(long then) => then < 0 ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(Now - then);

    /// <summary>What the watcher knows of one peer.</summary>
    private sealed class PeerView(ClusterNode node)
    {
        public ClusterNode Node { get; } = node;

        public PeerReport Last { get; private set; }

        /// <summary>When it last answered (<see cref="Environment.TickCount64"/>), or -1 if never.</summary>
        public long LastSuccess { get; private set; } = -1;

        /// <summary>Whether its last call was refused outright: no process listens, so it is gone.</summary>
        public bool Refused { get; private set; }

        public void Succeeded(PeerReport report)
        {
            Last = report;
            LastSuccess = Now;
            Refused = false;
        }

        public void Failed(bool refused) => Refused = refused;
    }
}

#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Engine;

/// <summary>A node's role as SystemD.Crystal keeps it (spec 003 design § 4); StowDB refines a standby as syncing or not.</summary>
public enum ReplicaRole
{
    Primary,
    Standby,
    Fenced,
}

/// <summary>What SystemD.Crystal reports, by kind (spec 003 R11.3).</summary>
public enum ReplicaEventKind
{
    Promoted,
    Demoted,
    Fenced,
    Unfenced,
    EpochChanged,
    SlotLagging,
    SlotDropped,
    Gap,
    Divergence,
    FormatRefused,
    Conflict,
    PromotedWithPendingResync,
}

/// <summary>One replication event: what happened, at which epoch, and the peer that caused it when one did.</summary>
public sealed record ReplicaEvent(
    ReplicaEventKind Kind,
    long Epoch,
    string Detail,
    string? PeerNodeId = null,
    string? PeerEndpoint = null,
    string? DatabaseUid = null);

/// <summary>A database a standby follows: its position, the primary's latest from the last reply, and the lag.</summary>
public sealed record FollowedDatabase(string Name, long Position, long PrimaryLatest, long Lag);

/// <summary>On a primary, one standby's progress on one database.</summary>
public sealed record StandbyProgress(
    string StandbyNodeId,
    string Database,
    long Acknowledged,
    long LagSequences,
    TimeSpan LagTime,
    string State,
    DateTimeOffset LastContact);

/// <summary>The node's replication as it stands (spec 003 R6.1).</summary>
public sealed record ReplicaStatus(
    ReplicaRole Role,
    long Epoch,
    string NodeId,
    string? FollowedPrimary,
    string? ListenerEndpoint,
    bool ConnectedToPrimary,
    DateTimeOffset? LastReplyFromPrimary,
    IReadOnlyList<FollowedDatabase> Followed,
    IReadOnlyList<StandbyProgress> Standbys);

/// <summary>A database a planned handover left at a position the successor had acknowledged.</summary>
public sealed record SteppedDownDatabase(string Name, long Position);

/// <summary>A quarantine: the backup set a rejoining node took of itself before it followed another (spec 003 R8.1).</summary>
public sealed record QuarantineSet(string Root, string SetId, string Label, DateTimeOffset Taken, IReadOnlyList<string> Databases);

/// <summary>
/// Spec 003 (V64): the engine's replication, for an engine that replicates. An engine opts in by implementing this
/// beside <see cref="IStowEngine"/>; the server asks with <c>engine as IStowReplication</c>. Every member but
/// <see cref="StepDownAsync"/>, <see cref="QuarantineAsync"/> and <see cref="RefreshAsync"/> is a synchronous storage
/// call, made inline (playbook § 6). StowDB decides who leads; the engine only carries out the decision, and its epoch
/// keeps a wrong decision an availability problem, never a correctness one.
/// </summary>
public interface IStowReplication
{
    /// <summary>Whether the store was opened with replication options; without them nothing here may be called.</summary>
    bool Enabled { get; }

    ReplicaRole Role { get; }

    long Epoch { get; }

    /// <summary>The store's own node id, which a planned handover names its successor by.</summary>
    string NodeId { get; }

    /// <summary>Whether the engine has its system database open: false on a new standby until replication brings it.</summary>
    bool HasSystemDatabase { get; }

    void Listen();

    void Follow(string replicationEndpoint);

    void StopFollowing();

    /// <summary>Takes the primary role at an epoch of at least <paramref name="minimumEpoch"/>; returns the epoch.</summary>
    long Promote(string reason, long minimumEpoch);

    /// <summary>Stands down to standby; the engine writes its reconciliation report (<see cref="LastReconciliationReport"/>).</summary>
    void Demote();

    string? LastReconciliationReport { get; }

    /// <summary>A planned handover: refuses writes, waits until the standby has everything, then demotes.</summary>
    Task<IReadOnlyList<SteppedDownDatabase>> StepDownAsync(string standbyNodeId, TimeSpan timeout, CancellationToken cancellationToken = default);

    void Fence(string reason);

    /// <summary>Lifts a fence at the same epoch; throws <see cref="InvalidOperationException"/> when another node has been primary since.</summary>
    void Unfence(string reason);

    /// <summary>Takes a backup set of the whole store into <paramref name="root"/>, labelled.</summary>
    Task<QuarantineSet> QuarantineAsync(string root, string label, CancellationToken cancellationToken = default);

    ReplicaStatus Status();

    /// <summary>Spec 004 R3: each replicated database's latest position on this node, by name.</summary>
    IReadOnlyDictionary<string, long> LatestPositions();

    /// <summary>Spec 004 R6.2: a cluster setting kept in <c>-sys-</c>, which replicates; null when unset or not yet replicated.</summary>
    Task<string?> ReadClusterSettingAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Writes a cluster setting; on the primary only.</summary>
    Task WriteClusterSettingAsync(string key, string value, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replication writes beneath the engine's memory: drops every open database view, so the next use reads what is
    /// stored, and on a primary makes the system databases that are missing. Called after a promotion and, on a node
    /// that is not primary, before credentials are read.
    /// </summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    event EventHandler<ReplicaEvent> Events;
}

/// <summary>This node does not take the request: it is not the primary (spec 003 R3.1). Mapped to <c>503 not_primary</c>.</summary>
public sealed class NotPrimaryException : StowException
{
    public NotPrimaryException(string message, string? primary = null, long? epoch = null, Exception? inner = null)
        : base(message, inner!)
    {
        Primary = primary;
        Epoch = epoch;
    }

    /// <summary>The primary's API URL, when this node knows it.</summary>
    public string? Primary { get; }

    public long? Epoch { get; }
}

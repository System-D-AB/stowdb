using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Engine;
using SystemD.Crystal;

namespace Stow.Storage.Crystal;

/// <summary>
/// Spec 003 design § 3: <see cref="IStowReplication"/> over SystemD.Crystal's <c>store.Replication</c>, field for field.
/// StowDB's cluster service decides; this only carries the decision out, inline (playbook § 6).
/// </summary>
public sealed partial class CrystalEngine : IStowReplication
{
    private bool _replicates;
    private EventHandler<ReplicaEvent>? _events;

    public bool Enabled => _replicates;

    public ReplicaRole Role => _replicates ? RoleOf(_store.Replication.Role) : ReplicaRole.Primary;

    public long Epoch => _replicates ? _store.Replication.Epoch : 0;

    public string NodeId => _store.NodeId;

    public bool HasSystemDatabase => _system is not null;

    public string? LastReconciliationReport => _store.Replication.LastReconciliationReport;

    /// <summary>A store that does not replicate is always primary.</summary>
    private bool IsPrimary => !_replicates || _store.Replication.Role == ReplicationRole.Primary;

    public event EventHandler<ReplicaEvent> Events
    {
        add
        {
            if (_events is null && _replicates)
            {
                _store.Replication.Events += OnReplicationEvent;
            }

            _events += value;
        }

        remove => _events -= value;
    }

    public void Listen() => Replicating().Listen();

    public void Follow(string replicationEndpoint) => Replicating().Follow(replicationEndpoint);

    public void StopFollowing() => Replicating().StopFollowing();

    public long Promote(string reason, long minimumEpoch) => Replicating().Promote(reason, minimumEpoch);

    public void Demote() => Replicating().Demote();

    public void Fence(string reason) => Replicating().Fence(reason);

    public void Unfence(string reason) => Replicating().Unfence(reason);

    public async Task<IReadOnlyList<Stow.Engine.SteppedDownDatabase>> StepDownAsync(
        string standbyNodeId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var stepped = await Replicating().StepDownAsync(standbyNodeId, timeout, cancellationToken).ConfigureAwait(false);
        return stepped.Select(s => new Stow.Engine.SteppedDownDatabase(s.Name, s.Position)).ToList();
    }

    public async Task<QuarantineSet> QuarantineAsync(string root, string label, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        EnsureOpen();
        var set = await _store.BackupAsync(root, new BackupOptions { Label = label }, cancellationToken).ConfigureAwait(false);
        return new QuarantineSet(root, set.SetId, label, set.Completed, set.Databases.Select(d => d.Name).ToList());
    }

    public ReplicaStatus Status()
    {
        var status = Replicating().Status();
        var names = _store.ListDatabases().ToDictionary(d => d.Uid, d => d.Name, StringComparer.Ordinal);
        return new ReplicaStatus(
            RoleOf(status.Role),
            status.Epoch,
            _store.NodeId,
            status.FollowedPrimary,
            status.ListenerEndpoint,
            status.ConnectedToPrimary,
            status.LastReplyFromPrimary,
            (status.Followed ?? []).Select(f => new Stow.Engine.FollowedDatabase(f.Name, f.Position, f.PrimaryLatest, f.Lag)).ToList(),
            (status.Slots ?? []).Select(s => new StandbyProgress(
                s.Standby,
                names.TryGetValue(s.DatabaseUid, out var name) ? name : s.DatabaseUid,
                s.Acknowledged,
                s.LagSequences,
                s.LagTime,
                s.State.ToString().ToLowerInvariant(),
                s.LastContact)).ToList());
    }

    public IReadOnlyDictionary<string, long> LatestPositions() =>
        _store.Status().Databases.ToDictionary(d => d.Name, d => d.LatestPosition, StringComparer.OrdinalIgnoreCase);

    public async Task<string?> ReadClusterSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        var system = await SystemViewAsync(cancellationToken).ConfigureAwait(false);
        return system is null ? null : await system.ReadMetaAsync(SettingKey(key), cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteClusterSettingAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        var system = await SystemViewAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This node has no system database yet.");
        await ExceptionMap.Guard(() => system.WriteMetaAsync(SettingKey(key), value, cancellationToken)).ConfigureAwait(false);
    }

    private static byte[] SettingKey(string key) => key switch
    {
        "read-policy" => Stow.Layout.Catalog.CatalogStore.ReadPolicyKey,
        _ => throw new ArgumentException($"'{key}' is not a cluster setting.", nameof(key)),
    };

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var database in _open.Values)
            {
                await database.CloseAsync().ConfigureAwait(false);
            }

            _open.Clear();
            _system = null!;
            await BootstrapAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private CrystalReplication Replicating()
    {
        EnsureOpen();
        return _replicates
            ? _store.Replication
            : throw new InvalidOperationException("This store was opened without replication options; it runs alone.");
    }

    private void OnReplicationEvent(object? sender, ReplicationEvent e) =>
        _events?.Invoke(this, new ReplicaEvent(
            Enum.Parse<ReplicaEventKind>(e.Kind.ToString()),
            e.Epoch,
            e.Detail,
            e.PeerNodeId,
            e.PeerEndpoint,
            e.Uid));

    private static ReplicaRole RoleOf(ReplicationRole role) => role switch
    {
        ReplicationRole.Primary => ReplicaRole.Primary,
        ReplicationRole.Standby => ReplicaRole.Standby,
        _ => ReplicaRole.Fenced,
    };

    private static ReplicationOptions? ReplicationOptionsOf(CrystalReplicationSettings? settings) => settings is null
        ? null
        : new ReplicationOptions
        {
            Secret = settings.Secret,
            ListenEndpoint = settings.ListenEndpoint,
            Certificate = settings.Certificate,
            TrustedCertificates = settings.TrustedCertificates,
            RequireClientCertificate = settings.RequireClientCertificate,
        };
}

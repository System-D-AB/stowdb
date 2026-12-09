using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Layout;
using Stow.Engine;
using SystemD.Crystal;
using CrystalDurability = SystemD.Crystal.DurabilityMode;
using DurabilityMode = Stow.Engine.DurabilityMode;
using DatabaseNotFoundException = Stow.Engine.DatabaseNotFoundException;

namespace Stow.Storage.Crystal;

/// <summary>The storage settings an engine opens with (235 R2.7). Defaults are SystemD.Crystal's.</summary>
public sealed record CrystalEngineOptions
{
    public long BlockCacheBytes { get; init; } = 256L << 20;

    public long WriteBufferBudgetBytes { get; init; } = 512L << 20;

    public int MaxOpenDatabases { get; init; } = 256;

    public int KeyLockStripes { get; init; } = 256;

    /// <summary>Spec 003: the store replicates when set; unset, it runs alone, exactly as before.</summary>
    public CrystalReplicationSettings? Replication { get; init; }
}

/// <summary>
/// Spec 003 design § 2: what SystemD.Crystal's replication opens with. The composition root builds it from the
/// cluster's options; the server never sees it.
/// </summary>
public sealed record CrystalReplicationSettings
{
    /// <summary>The cluster's shared secret; SystemD.Crystal proves both ends of every connection with it.</summary>
    public required string Secret { get; init; }

    /// <summary>The <c>host:port</c> SystemD.Crystal listens on; port 0 takes a free one.</summary>
    public required string ListenEndpoint { get; init; }

    public System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate { get; init; }

    public System.Security.Cryptography.X509Certificates.X509Certificate2Collection? TrustedCertificates { get; init; }

    public bool RequireClientCertificate { get; init; }

    /// <summary>
    /// A new store (no database yet) starts as a standby: SystemD.Crystal opens every new store as a primary at epoch
    /// 1, so such a node is demoted before it makes anything that would clash with the primary's databases.
    /// </summary>
    public bool NewStoreStartsStandby { get; init; }
}

/// <summary>
/// 229, 235 (V62). StowDB's engine on SystemD.Crystal. The data directory <b>is</b> one Crystal store (R2.1): Crystal's
/// format stamp, lock, registry and <c>db-{id}</c> folders. One StowDB database is one Crystal database; the store's
/// registry decides which exist (R2.2). The server database is <c>-sys-</c> (R2.4).
/// <para>
/// <b>Users and grants are stored</b> (V52): <c>-sys-</c>'s <c>-users-</c> stow_box, and an <c>-auth-</c>
/// stow_box in every database holding grants by user id. This engine implements <see cref="IStowSecurityStore"/>.
/// </para>
/// <para>
/// <b>Every Crystal call is synchronous native work.</b> The async methods complete inline (the playbook (§ 6), async rule
/// 3): async for composition and cancellation, buying no threads.
/// </para>
/// </summary>
public sealed partial class CrystalEngine : IStowEngine, IStowSecurityStore, IStowEngineMetrics
{
    public const string DefaultDatabase = "default";

    private readonly CrystalStore _store;
    private readonly Dictionary<string, CrystalDatabase> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _repairs = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _securityGate = new(1, 1);
    private CrystalDatabase _system = null!;
    private int _disposed;

    private CrystalEngine(string dataDirectory, DurabilityMode durability, int syncIntervalMs, CrystalStore store)
    {
        DataDirectory = dataDirectory;
        Durability = durability;
        SyncIntervalMs = syncIntervalMs;
        _store = store;
    }

    public string DataDirectory { get; }

    public bool IsOpen => Volatile.Read(ref _disposed) == 0;

    public DurabilityMode Durability { get; }

    public int SyncIntervalMs { get; }

    /// <summary>What 235 R5.4's recovery repaired since the engine opened, one line each.</summary>
    public IReadOnlyList<string> Repairs
    {
        get
        {
            lock (_repairs)
            {
                return [.. _repairs];
            }
        }
    }

    /// <summary>
    /// BOOTSTRAP: runs once, before the server serves (playbook § 6, rule 4). Opens the Crystal store, then makes
    /// <c>-sys-</c> with its <c>-users-</c>, and <c>default</c>, when they are missing.
    /// </summary>
    public static CrystalEngine Open(
        string dataDirectory,
        DurabilityMode durability = DurabilityMode.Buffered,
        int syncIntervalMs = 50,
        CrystalEngineOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        options ??= new CrystalEngineOptions();
        var path = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(path);
        var crystalOptions = StoreOptions(durability, syncIntervalMs, options);

        CrystalStore store;
        try
        {
            store = CrystalStore.Open(path, crystalOptions);
        }
        catch (StoreLockedException locked)
        {
            throw new StorageLockedException(path, locked);
        }
        catch (CrystalFormatException format)
        {
            throw new InvalidDataException(
                $"The data directory '{path}' is not a StowDB data directory this build reads: {format.Message} " +
                $"{format.WayForward} If it was written by an earlier StowDB engine, start with an empty directory: " +
                "StowDB has not released 1.0 and does not migrate earlier data.", format);
        }

        var engine = new CrystalEngine(path, durability, syncIntervalMs, store) { _replicates = options.Replication is not null };
        try
        {
            if (options.Replication is { NewStoreStartsStandby: true }
                && store.ListDatabases().Count == 0
                && store.Replication.Role == ReplicationRole.Primary)
            {
                // Spec 003 design § 4: an empty store is demoted before it makes -sys- or default, which would clash by
                // name with the primary's. Its report is empty: it has written nothing.
                store.Replication.Demote();
            }

            // BOOTSTRAP (playbook § 6, rule 4): runs inside Open, before the server serves.
            engine.BootstrapAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch
        {
            store.Dispose();
            throw;
        }

        return engine;
    }

    /// <summary>The storage kernel this build reads and writes with, for a host's or tool's <c>--version</c>.</summary>
    public static string StorageVersion
    {
        get
        {
            var assembly = typeof(CrystalStore).Assembly;
            var informational = (System.Reflection.AssemblyInformationalVersionAttribute?)Attribute.GetCustomAttribute(
                assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            return "SystemD.Crystal " + (informational?.InformationalVersion.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? "unknown");
        }
    }

    /// <summary>
    /// The storage line a data directory or a backup set must match (spec 002 R1.3, R7.5): the storage kernel this
    /// build reads and writes with, and StowDB's layout version, both from code. <c>stowdbs --version</c> and
    /// <c>stowdb --version</c> print it, so an operator or a script compares the two before touching data.
    /// SystemD.Crystal publishes its store format only on an open store, so the kernel is named by its version.
    /// </summary>
    public static string StorageFormat =>
        $"{StorageVersion} / layout {Stow.Layout.Catalog.CatalogStore.LayoutVersion}";

    /// <summary>
    /// The SystemD.Crystal options a StowDB store is opened with. One place, so a store opened without the engine (an
    /// offline restore into a new directory, spec 006) is opened exactly as the engine opens it.
    /// </summary>
    internal static CrystalOptions StoreOptions(DurabilityMode durability, int syncIntervalMs, CrystalEngineOptions options) => new()
    {
        Durability = durability switch
        {
            DurabilityMode.Strict => CrystalDurability.Strict,
            DurabilityMode.Interval => CrystalDurability.Interval,
            _ => CrystalDurability.Buffered,
        },
        SyncInterval = TimeSpan.FromMilliseconds(Math.Clamp(syncIntervalMs, 1, 10_000)),
        BlockCacheBytes = options.BlockCacheBytes,
        WriteBufferBudgetBytes = options.WriteBufferBudgetBytes,
        MaxOpenDatabases = options.MaxOpenDatabases,
        KeyLockStripes = options.KeyLockStripes,
        MaxKeyBytes = LayoutKeys.MaxKeyBytes,
        Replication = ReplicationOptionsOf(options.Replication),
    };

    public async Task CreateDatabaseAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        DatabaseNameRules.ValidateUserDatabaseName(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Find(name) is not null)
            {
                throw new DatabaseAlreadyExistsException(name);
            }

            await CreateUnderGateAsync(name, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DropDatabaseAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (DatabaseNameRules.IsSystem(name))
        {
            throw new SystemDatabaseProtectedException("dropped");
        }

        DatabaseNameRules.ValidateUserDatabaseName(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stored = Find(name) ?? throw new DatabaseNotFoundException(name);
            if (_open.Remove(stored.Name, out var open))
            {
                await open.CloseAsync().ConfigureAwait(false);
            }

            _store.DropDatabase(_store.OpenDatabase(stored.Name));
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<IReadOnlyList<Stow.Engine.DatabaseInfo>> ListDatabasesAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        cancellationToken.ThrowIfCancellationRequested();
        var list = new List<Stow.Engine.DatabaseInfo>();
        foreach (var database in _store.ListDatabases())
        {
            if (!DatabaseNameRules.IsSystem(database.Name))
            {
                list.Add(new Stow.Engine.DatabaseInfo(database.Name, FolderOf(database)));
            }
        }

        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return Task.FromResult<IReadOnlyList<Stow.Engine.DatabaseInfo>>(list);
    }

    public async Task<IStowDatabase> OpenDatabaseAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (!DatabaseNameRules.IsSystem(name))
        {
            DatabaseNameRules.ValidateUserDatabaseName(name);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await OpenUnderGateAsync(name, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- IStowSecurityStore (V52) ----

    public async Task<string> SecurityStampAsync(string database, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var system = await SystemViewAsync(cancellationToken).ConfigureAwait(false);
        if (system is null)
        {
            return "";
        }

        var users = await system.ReadMetaAsync(Stow.Layout.Catalog.CatalogStore.SecurityKey, cancellationToken).ConfigureAwait(false);
        string? grants = null;
        if (database is not null && !DatabaseNameRules.IsSystem(database) && Find(database) is not null)
        {
            var view = (CrystalDatabase)await OpenDatabaseAsync(database, cancellationToken).ConfigureAwait(false);
            grants = await view.ReadMetaAsync(Stow.Layout.Catalog.CatalogStore.SecurityKey, cancellationToken).ConfigureAwait(false);
        }

        return $"{users}|{grants}";
    }

    /// <summary>
    /// The view of -sys-, opened once replication has brought it, and opened again when a re-bootstrap replaced its
    /// SystemD.Crystal database (spec 004).
    /// </summary>
    private async Task<CrystalDatabase?> SystemViewAsync(CancellationToken cancellationToken)
    {
        if (_system is not null && (IsPrimary || await IsCurrentAsync(_system, cancellationToken).ConfigureAwait(false)))
        {
            return _system;
        }

        if (Find(DatabaseNameRules.System) is null)
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _open.Remove(DatabaseNameRules.System);
            _system = await OpenViewAsync(DatabaseNameRules.System, cancellationToken).ConfigureAwait(false);
            _open[DatabaseNameRules.System] = _system;
            return _system;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Spec 004 R4.2: on a node that is not primary, a view is brought up to date with what replication wrote beneath
    /// it. False when its SystemD.Crystal database is gone (a re-bootstrap installed a new one): it is opened again.
    /// </summary>
    private static async Task<bool> IsCurrentAsync(CrystalDatabase view, CancellationToken cancellationToken)
    {
        try
        {
            await view.EnsureCurrentAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SystemD.Crystal.DatabaseNotFoundException or SystemD.Crystal.DatabaseFailedException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<StoredPrincipal>> LoadPrincipalsAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        await _securityGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_system is null)
            {
                // Spec 003: a new standby before replication has brought -sys-: nobody is known yet.
                return [];
            }

            var users = new Dictionary<string, UserRow>(StringComparer.Ordinal);
            await foreach (var (id, body) in InternalBoxes.ScanAsync(_system, InternalBoxes.Users, cancellationToken).ConfigureAwait(false))
            {
                users[id] = UserRow.Parse(id, body);
            }

            var grants = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (var (id, user) in users)
            {
                grants[id] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (user.ServerRole is { } serverRole)
                {
                    grants[id]["*"] = serverRole;
                }
            }

            foreach (var database in await UserDatabasesAsync(cancellationToken).ConfigureAwait(false))
            {
                await foreach (var (userId, body) in InternalBoxes.ScanAsync(database, InternalBoxes.Auth, cancellationToken).ConfigureAwait(false))
                {
                    // A grant whose user is gone matches nobody (V52.2): skipped, never re-attached by name.
                    if (grants.TryGetValue(userId, out var userGrants))
                    {
                        using var json = JsonDocument.Parse(body);
                        userGrants[database.Name] = json.RootElement.GetProperty("role").GetString()!;
                    }
                }
            }

            var principals = new List<StoredPrincipal>(users.Count);
            foreach (var (id, user) in users)
            {
                principals.Add(new StoredPrincipal(user.Name, user.Kind, user.Salt, user.Hash, grants[id], user.Created, user.Scheme));
            }

            return principals;
        }
        finally
        {
            _securityGate.Release();
        }
    }

    public async Task SavePrincipalAsync(StoredPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        EnsureOpen();
        await _securityGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var id = await FindUserIdAsync(principal.Name, cancellationToken).ConfigureAwait(false)
                ?? Guid.CreateVersion7().ToString("N");
            principal.Grants.TryGetValue("*", out var serverRole);
            await InternalBoxes.PutAsync(_system, InternalBoxes.Users, id, InternalBoxes.Json(
            [
                ("id", id),
                ("name", principal.Name),
                ("kind", principal.Kind),
                ("salt", Convert.ToBase64String(principal.Salt)),
                ("hash", Convert.ToBase64String(principal.Hash)),
                ("scheme", principal.HashScheme),
                ("serverRole", serverRole),
                ("created", principal.CreatedAt.ToString("O", CultureInfo.InvariantCulture)),
            ]), cancellationToken).ConfigureAwait(false);

            // Every database's grant for this user is made to match. A database that no longer exists has
            // nowhere to keep a grant, so a grant naming it is skipped.
            foreach (var database in await UserDatabasesAsync(cancellationToken).ConfigureAwait(false))
            {
                if (principal.Grants.TryGetValue(database.Name, out var role))
                {
                    await InternalBoxes.PutAsync(database, InternalBoxes.Auth, id, InternalBoxes.Json(
                        [("id", id), ("name", principal.Name), ("role", role)]), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await InternalBoxes.DeleteAsync(database, InternalBoxes.Auth, id, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _securityGate.Release();
        }
    }

    public async Task<bool> DeletePrincipalAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        await _securityGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var id = await FindUserIdAsync(name, cancellationToken).ConfigureAwait(false);
            return id != null
                && await InternalBoxes.DeleteAsync(_system, InternalBoxes.Users, id, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _securityGate.Release();
        }
    }

    // ---- IStowEngineMetrics (229 H1, 235 R10) ----

    /// <summary>Crystal's status of the store, summed over its open databases (235 R10.1). StowDB reads no storage property itself.</summary>
    public Task<EngineMetrics> ReadMetricsAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        cancellationToken.ThrowIfCancellationRequested();
        var status = _store.Status();
        long sstTotal = 0, sstLive = 0, pending = 0, memtable = 0, delayed = 0, keys = 0;
        var stopped = false;
        var levels = new int[7];
        foreach (var database in status.Databases)
        {
            var storage = database.Storage;
            sstTotal += storage.SstSize;
            sstLive += storage.LiveDataSize;
            pending += storage.PendingCompactionBytes;
            memtable += storage.ActiveMemtableBytes;
            delayed = Math.Max(delayed, storage.DelayedWriteRate);
            keys += storage.EstimatedKeys;
            stopped |= storage.WriteStopped;
            if (storage.FilesPerLevel is { } perLevel)
            {
                for (var level = 0; level < levels.Length && level < perLevel.Count; level++)
                {
                    levels[level] += (int)perLevel[level];
                }
            }
        }

        return Task.FromResult(new EngineMetrics(
            status.BlockCacheUsage,
            status.BlockCacheCapacity,
            sstTotal,
            sstLive,
            pending,
            memtable,
            stopped,
            delayed,
            keys,
            levels));
    }

    // ---- lifetime ----

    public void Dispose()
    {
        // The one named exception to "never fake async" (the playbook (§ 6) rule 1): Dispose bridges to DisposeAsync.
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var database in _open.Values)
            {
                await database.CloseAsync().ConfigureAwait(false);
            }

            _open.Clear();
        }
        finally
        {
            _gate.Release();
        }

        // Closing the store syncs every WAL that holds unsynced commits, then closes each database (Crystal 006).
        _store.Dispose();
    }

    /// <summary>Removes <paramref name="database"/> from the open set if it is still the view held for its name.</summary>
    internal async ValueTask DetachAsync(CrystalDatabase database)
    {
        if (!IsOpen || ReferenceEquals(database, _system))
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_open.TryGetValue(database.Name, out var held) && ReferenceEquals(held, database))
            {
                _open.Remove(database.Name);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- internals ----

    private async Task BootstrapAsync(CancellationToken cancellationToken)
    {
        if (!IsPrimary)
        {
            // Spec 003: a node that is not primary makes nothing; it reads -sys- once replication has brought it.
            _system = Find(DatabaseNameRules.System) is null ? null! : await OpenViewAsync(DatabaseNameRules.System, cancellationToken).ConfigureAwait(false);
            if (_system is not null)
            {
                _open[DatabaseNameRules.System] = _system;
            }

            return;
        }

        if (Find(DatabaseNameRules.System) is null)
        {
            _store.CreateDatabase(DatabaseNameRules.System, replicated: true);
        }

        _system = await OpenViewAsync(DatabaseNameRules.System, cancellationToken).ConfigureAwait(false);
        _open[DatabaseNameRules.System] = _system;
        await InternalBoxes.EnsureAsync(_system, InternalBoxes.Users, cancellationToken).ConfigureAwait(false);

        if (Find(DefaultDatabase) is null)
        {
            await CreateUnderGateAsync(DefaultDatabase, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 235 R2.6: every database is created replicated (Crystal's default); without replication options that is inert.
    /// Its <c>-meta-</c> and <c>-auth-</c> are made at once. Under the gate.
    /// </summary>
    private async Task CreateUnderGateAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            _store.CreateDatabase(name, replicated: true);
        }
        catch (DatabaseNameTakenException)
        {
            throw new DatabaseAlreadyExistsException(name);
        }
        catch (ReservedNameException reserved)
        {
            throw new InvalidNameException(name, reserved.Message);
        }

        await OpenUnderGateAsync(name, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CrystalDatabase> OpenUnderGateAsync(string name, CancellationToken cancellationToken)
    {
        var stored = Find(name) ?? throw new DatabaseNotFoundException(name);
        if (_open.TryGetValue(stored.Name, out var existing))
        {
            if (IsPrimary || await IsCurrentAsync(existing, cancellationToken).ConfigureAwait(false))
            {
                return existing;
            }

            _open.Remove(stored.Name);
        }

        var database = await OpenViewAsync(stored.Name, cancellationToken).ConfigureAwait(false);
        if (IsPrimary)
        {
            await InternalBoxes.EnsureAsync(database, InternalBoxes.Auth, cancellationToken).ConfigureAwait(false);
        }

        _open[stored.Name] = database;
        return database;
    }

    /// <summary>A view of a database. Only a primary repairs what a crash interrupted: elsewhere it is the primary's to repair, and replication's to bring.</summary>
    private Task<CrystalDatabase> OpenViewAsync(string name, CancellationToken cancellationToken) =>
        CrystalDatabase.OpenAsync(this, name, _store.OpenDatabase(name), Repaired, IsPrimary, cancellationToken);

    private void Repaired(string repair)
    {
        lock (_repairs)
        {
            _repairs.Add(repair);
        }
    }

    /// <summary>The registered databases other than <c>-sys-</c>, opened, for reading and writing their grants.</summary>
    private async Task<List<CrystalDatabase>> UserDatabasesAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var databases = new List<CrystalDatabase>();
            foreach (var database in _store.ListDatabases())
            {
                if (!DatabaseNameRules.IsSystem(database.Name))
                {
                    databases.Add(await OpenUnderGateAsync(database.Name, cancellationToken).ConfigureAwait(false));
                }
            }

            return databases;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> FindUserIdAsync(string name, CancellationToken cancellationToken)
    {
        await foreach (var (id, body) in InternalBoxes.ScanAsync(_system, InternalBoxes.Users, cancellationToken).ConfigureAwait(false))
        {
            using var json = JsonDocument.Parse(body);
            if (string.Equals(json.RootElement.GetProperty("name").GetString(), name, StringComparison.Ordinal))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>
    /// A database by name. Names match case-insensitively, as StowDB's always have; the stored name is the one first
    /// created. Crystal's registry is the only list (235 R2.2).
    /// </summary>
    private SystemD.Crystal.DatabaseInfo? Find(string name) =>
        _store.ListDatabases().FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    private string FolderOf(SystemD.Crystal.DatabaseInfo database) =>
        Path.Combine(DataDirectory, "db-" + database.Id.ToString("x8", CultureInfo.InvariantCulture));

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(!IsOpen, this);

    private sealed record UserRow(string Name, string Kind, byte[] Salt, byte[] Hash, string? ServerRole, DateTimeOffset Created, string? Scheme)
    {
        public static UserRow Parse(string id, byte[] body)
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var role = root.GetProperty("serverRole");
            return new UserRow(
                root.GetProperty("name").GetString() ?? throw new InvalidDataException($"User '{id}' has no name."),
                root.GetProperty("kind").GetString() ?? "user",
                Convert.FromBase64String(root.GetProperty("salt").GetString() ?? ""),
                Convert.FromBase64String(root.GetProperty("hash").GetString() ?? ""),
                role.ValueKind == JsonValueKind.Null ? null : role.GetString(),
                DateTimeOffset.Parse(root.GetProperty("created").GetString()!, CultureInfo.InvariantCulture),

                // V57: absent on users stored before the scheme was recorded; the server reads that as the old scheme.
                root.TryGetProperty("scheme", out var scheme) && scheme.ValueKind == JsonValueKind.String ? scheme.GetString() : null);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Engine;
using SC = SystemD.Crystal;

namespace Stow.Storage.Crystal;

/// <summary>The backup root and what passes through to SystemD.Crystal (spec 005 R1.1, R1.3).</summary>
public sealed record CrystalBackupSettings(string Root, long? RateLimitBytesPerSecond = null, int BackgroundOperations = 2);

/// <summary>
/// Spec 005 design § 2, § 3: <see cref="IStowBackup"/> over one <see cref="CrystalEngine"/> and one backup root. Nothing
/// here copies a file or reads a manifest: every byte is SystemD.Crystal's, and StowDB's part is to map its records and
/// refusals into StowDB's. Crystal's calls are made inline (playbook § 6, rule 3).
/// </summary>
public sealed class CrystalBackups : IStowBackup
{
    private readonly CrystalEngine _engine;
    private readonly CrystalBackupSettings _settings;
    private readonly object _listingLock = new();
    private BackupListing? _last;

    public CrystalBackups(CrystalEngine engine, CrystalBackupSettings settings)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Root);
        _engine = engine;
        _settings = settings;
    }

    public string Root => _settings.Root;

    /// <summary>
    /// Spec 005 R1.1, the part that needs Crystal: a folder that does not exist or is empty is a root to be; a non-empty
    /// folder must already be a Crystal backup root. A root another process holds is a root. Returns what is wrong, or null.
    /// </summary>
    public static string? CheckRoot(string root)
    {
        if (!Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any())
        {
            return null;
        }

        try
        {
            // BOOTSTRAP: runs once, at start, before the server serves (playbook § 6, rule 4).
            using var opened = SC.CrystalBackupRoot.Open(root);
            return null;
        }
        catch (SC.BackupRootLockedException)
        {
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return $"'{root}' holds files and is not a SystemD.Crystal backup root ({e.Message})";
        }
    }

    public BackupProgress? Running => _engine.Store.Status().Backup is { } b
        ? new BackupProgress(b.DatabasesDone, b.DatabasesTotal, b.BytesCopied)
        : null;

    public async Task<BackupSet> BackupAsync(string? label, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_settings.Root);
        var options = new SC.BackupOptions
        {
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            RateLimitBytesPerSecond = _settings.RateLimitBytesPerSecond,
            BackgroundOperations = Math.Max(1, _settings.BackgroundOperations),
        };

        BackupSet set;
        try
        {
            set = Map(await _engine.Store.BackupAsync(_settings.Root, options, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception e) when (Translate(e) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }

        // Every listing and every backup that completes refreshes the last listing (design § 3).
        Remember(root => Listing(root, stale: false));
        return set;
    }

    public Task<BackupListing> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsRoot())
        {
            var empty = new BackupListing([], [], false);
            Keep(empty);
            return Task.FromResult(empty);
        }

        try
        {
            using var root = SC.CrystalBackupRoot.Open(_settings.Root);
            var listing = Listing(root, stale: false);
            Keep(listing);
            return Task.FromResult(listing);
        }
        catch (SC.BackupRootLockedException locked)
        {
            // Listing never waits for a backup: it answers from the last successful listing, marked stale.
            lock (_listingLock)
            {
                if (_last is { } last)
                {
                    return Task.FromResult(last with { Stale = true });
                }
            }

            throw Translate(locked);
        }
        catch (Exception e) when (Translate(e) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }
    }

    public async Task<BackupSet?> GetAsync(string setId, CancellationToken cancellationToken = default)
    {
        var listing = await ListAsync(cancellationToken).ConfigureAwait(false);
        return listing.Sets.FirstOrDefault(s => string.Equals(s.Id, setId, StringComparison.Ordinal));
    }

    public async Task<BackupVerification> VerifyAsync(string setId, bool deep, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setId);
        if (!IsRoot())
        {
            throw new BackupSetNotFoundException(setId);
        }

        try
        {
            using var root = SC.CrystalBackupRoot.Open(_settings.Root);
            var result = await root.VerifyAsync(setId, deep, null, cancellationToken).ConfigureAwait(false);
            return new BackupVerification(
                result.SetId,
                result.Deep,
                result.Ok,
                result.Databases.Select(d => new DatabaseVerification(d.Name, d.Ok, d.Problem)).ToList());
        }
        catch (Exception e) when (Translate(e) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }
    }

    public Task<BackupPurge> PurgeAsync(int keepLast, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (keepLast < 1)
        {
            throw new InvalidParameterException(
                $"keepLast is {keepLast}; a purge keeps at least one set.",
                field: "keepLast",
                remedy: "Send keepLast of 1 or more.");
        }

        if (!IsRoot())
        {
            return Task.FromResult(new BackupPurge([], [], 0));
        }

        try
        {
            using var root = SC.CrystalBackupRoot.Open(_settings.Root);

            // Crystal lists oldest first; the newest keepLast by completion are kept (design § 3).
            var ordered = root.ListSets().OrderByDescending(s => s.Completed).ThenByDescending(s => s.SetId, StringComparer.Ordinal).ToList();
            var kept = ordered.Take(keepLast).Select(s => s.SetId).ToList();
            var deleted = ordered.Skip(keepLast).Select(s => s.SetId).ToList();

            var result = root.Purge(keepLast);
            Keep(Listing(root, stale: false));
            return Task.FromResult(new BackupPurge(kept, deleted, result.EnginesDeleted));
        }
        catch (Exception e) when (Translate(e) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }
    }

    public async Task<Stow.Engine.DatabaseInfo> RestoreCopyAsync(
        string setId,
        string database,
        string asName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setId);
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        ArgumentException.ThrowIfNullOrWhiteSpace(asName);

        // R4.2: -sys- is never restored online, and the new name passes the name rules.
        if (DatabaseNameRules.IsSystem(database))
        {
            throw new SystemDatabaseProtectedException("restored online");
        }

        DatabaseNameRules.ValidateUserDatabaseName(asName);

        var set = await GetAsync(setId, cancellationToken).ConfigureAwait(false) ?? throw new BackupSetNotFoundException(setId);
        var inSet = set.Databases.FirstOrDefault(d => string.Equals(d.Name, database, StringComparison.OrdinalIgnoreCase));
        if (inSet is null)
        {
            throw new InvalidParameterException(
                $"Backup set '{setId}' holds no database '{database}'. It holds: {string.Join(", ", set.Databases.Select(d => d.Name))}.",
                field: "database",
                remedy: "Name a database the set holds.");
        }

        try
        {
            return await _engine.RestoreCopyAsync(_settings.Root, setId, inSet.Name, asName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (Translate(e) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }
    }

    public Task SwapDatabasesAsync(string first, string second, CancellationToken cancellationToken = default) =>
        SwapAsync(_engine, first, second, cancellationToken);

    /// <summary>
    /// Spec 005 R4.4, 006 R5.2: exchanges two databases' names in one step, on an engine this process holds. Online and
    /// offline take this one path.
    /// </summary>
    public static Task SwapAsync(CrystalEngine engine, string first, string second, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(first);
        ArgumentException.ThrowIfNullOrWhiteSpace(second);
        if (DatabaseNameRules.IsSystem(first) || DatabaseNameRules.IsSystem(second))
        {
            throw new SystemDatabaseProtectedException("swapped");
        }

        return engine.SwapAsync(first, second, cancellationToken);
    }

    /// <summary>
    /// Spec 006 R5.1, offline: restores one database of a set as a copy beside the live one, on an engine this process
    /// holds (the server's own path is the instance <see cref="RestoreCopyAsync(string, string, string, CancellationToken)"/>).
    /// </summary>
    public static async Task<Stow.Engine.DatabaseInfo> RestoreCopyAsync(
        CrystalEngine engine,
        string root,
        string setId,
        string database,
        string asName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(setId);
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        ArgumentException.ThrowIfNullOrWhiteSpace(asName);
        if (DatabaseNameRules.IsSystem(database))
        {
            throw new SystemDatabaseProtectedException("restored as a copy");
        }

        DatabaseNameRules.ValidateUserDatabaseName(asName);
        var set = Show(root, setId);
        var inSet = set.Databases.FirstOrDefault(d => string.Equals(d.Name, database, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidParameterException(
                $"Backup set '{setId}' holds no database '{database}'. It holds: {string.Join(", ", set.Databases.Select(d => d.Name))}.",
                field: "database",
                remedy: "Name a database the set holds.");

        try
        {
            return await engine.RestoreCopyAsync(root, setId, inSet.Name, asName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (Translate(e, root) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }
    }

    // ---- Spec 006: on a backup root alone, with no store and no server ----

    /// <summary>R3.1: the root's sets newest first, and its damaged manifests. A root that holds nothing lists nothing.</summary>
    public static BackupListing List(string root)
    {
        if (!IsRoot(root))
        {
            return new BackupListing([], [], false);
        }

        return OnRoot(root, opened => ListingOf(opened, stale: false));
    }

    /// <summary>R3.2: one set; <see cref="BackupSetNotFoundException"/> when the root has none by that id.</summary>
    public static BackupSet Show(string root, string setId) =>
        List(root).Sets.FirstOrDefault(s => string.Equals(s.Id, setId, StringComparison.Ordinal))
        ?? throw new BackupSetNotFoundException(setId);

    /// <summary>R3.5: <c>latest</c> names the newest complete set; anything else is a set id, taken as it is.</summary>
    public static string Resolve(string root, string setOrLatest)
    {
        if (!string.Equals(setOrLatest, "latest", StringComparison.OrdinalIgnoreCase))
        {
            return setOrLatest;
        }

        return List(root).Sets.FirstOrDefault()?.Id
            ?? throw new BackupSetNotFoundException("latest");
    }

    /// <summary>R3.3: Crystal's quick or deep verify. Deep restores each database to <paramref name="scratch"/> (or scratch/ under the root).</summary>
    public static async Task<BackupVerification> VerifyAsync(string root, string setId, bool deep, string? scratch, CancellationToken cancellationToken = default)
    {
        if (!IsRoot(root))
        {
            throw new BackupSetNotFoundException(setId);
        }

        try
        {
            using var opened = SC.CrystalBackupRoot.Open(root);
            var result = await opened.VerifyAsync(setId, deep, scratch, cancellationToken).ConfigureAwait(false);
            return new BackupVerification(
                result.SetId,
                result.Deep,
                result.Ok,
                result.Databases.Select(d => new DatabaseVerification(d.Name, d.Ok, d.Problem)).ToList());
        }
        catch (Exception e) when (Translate(e, root) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }
    }

    /// <summary>
    /// R3.4: keeps the newest <paramref name="keepLast"/> sets by completion. With <paramref name="dryRun"/> it reads the
    /// sets and says what would go, and never calls Crystal's purge.
    /// </summary>
    public static BackupPurgePlan Purge(string root, int keepLast, bool dryRun)
    {
        if (keepLast < 1)
        {
            throw new InvalidParameterException(
                $"--keep is {keepLast}; a purge keeps at least one set.",
                field: "keep",
                remedy: "Give --keep 1 or more.");
        }

        if (!IsRoot(root))
        {
            return new BackupPurgePlan([], [], 0, dryRun);
        }

        return OnRoot(root, opened =>
        {
            var ordered = opened.ListSets().OrderByDescending(s => s.Completed).ThenByDescending(s => s.SetId, StringComparer.Ordinal).ToList();
            var kept = ordered.Take(keepLast).Select(s => s.SetId).ToList();
            var deleted = ordered.Skip(keepLast).Select(s => s.SetId).ToList();
            if (dryRun)
            {
                return new BackupPurgePlan(kept, deleted, 0, true);
            }

            var result = opened.Purge(keepLast);
            return new BackupPurgePlan(kept, deleted, result.EnginesDeleted, false);
        });
    }

    /// <summary>
    /// R4: restores a whole server into <paramref name="dataDirectory"/>, a folder that does not exist or is empty: the
    /// set quick-verified (deep with <paramref name="deep"/>), then every database of it (or the named ones, with
    /// <c>-sys-</c> always) restored all or nothing by Crystal into a new store, then the directory opened with StowDB's
    /// own engine and every database's catalogue, the users and the grants loaded. A directory that passes is one the
    /// server serves. What StowDB could not load is thrown as <see cref="BackupDamagedException"/>, naming it; the
    /// directory is left for inspection.
    /// BOOTSTRAP: runs before any server serves the directory (playbook § 6, rule 4); the store's opens are synchronous.
    /// </summary>
    public static async Task<ServerRestore> RestoreServerAsync(
        string root,
        string setId,
        string dataDirectory,
        IReadOnlyCollection<string>? databases,
        bool deep,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(setId);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var target = Path.GetFullPath(dataDirectory);

        // R4.1, R4.2: never into a directory that holds anything, so never over a store.
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            throw new InvalidParameterException(
                $"'{target}' is not empty. A whole-server restore writes only into a new directory, so it can never overwrite a store.",
                field: "to",
                remedy: "Give --to a directory that does not exist, or an empty one.");
        }

        var set = Show(root, setId);

        // R4.3: verified first; damage refuses before anything is written.
        var verified = await VerifyAsync(root, setId, deep, null, cancellationToken).ConfigureAwait(false);
        if (!verified.Ok)
        {
            var problems = string.Join("; ", verified.Databases.Where(d => !d.Ok).Select(d => $"{d.Name}: {d.Problem}"));
            throw new BackupDamagedException($"Backup set '{setId}' failed its {(deep ? "deep" : "quick")} verify, so nothing was restored. {problems}");
        }

        // R4.6: the named databases, and -sys- always, so its users exist.
        List<string>? chosen = null;
        if (databases is { Count: > 0 })
        {
            chosen = [];
            foreach (var name in databases)
            {
                var inSet = set.Databases.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidParameterException(
                        $"Backup set '{setId}' holds no database '{name}'. It holds: {string.Join(", ", set.Databases.Select(d => d.Name))}.",
                        field: "database",
                        remedy: "Name databases the set holds.");
                chosen.Add(inSet.Name);
            }

            if (!chosen.Any(DatabaseNameRules.IsSystem))
            {
                chosen.Add(DatabaseNameRules.System);
            }
        }

        Directory.CreateDirectory(target);
        string nodeId;
        var options = CrystalEngine.StoreOptions(Stow.Engine.DurabilityMode.Buffered, 50, new CrystalEngineOptions());
        try
        {
            // BOOTSTRAP: a new store, before any server serves it (playbook § 6, rule 4).
            using var store = SC.CrystalStore.Open(target, options);
            nodeId = store.NodeId;
            await store.RestoreAsync(root, setId, new SC.RestoreOptions { Databases = chosen }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (Translate(e, root) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }

        // R4.4: StowDB's own open path. A directory that passes is one the server starts on.
        var defaultCreated = !set.Databases.Any(d => string.Equals(d.Name, CrystalEngine.DefaultDatabase, StringComparison.OrdinalIgnoreCase))
            || (chosen is not null && !chosen.Any(d => string.Equals(d, CrystalEngine.DefaultDatabase, StringComparison.OrdinalIgnoreCase)));
        CrystalEngine engine;
        try
        {
            engine = CrystalEngine.Open(target);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new BackupDamagedException(
                $"SystemD.Crystal restored set '{setId}' into '{target}', but StowDB could not open it: {e.Message} Delete the directory before trying again.", e);
        }

        try
        {
            var restored = new List<string>();
            foreach (var database in await engine.ListDatabasesAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await engine.OpenDatabaseAsync(database.Name, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
                {
                    throw new BackupDamagedException(
                        $"Database '{database.Name}' was restored into '{target}', but StowDB could not load its catalogue: {e.Message} Delete the directory before trying again.", e);
                }

                restored.Add(database.Name);
            }

            IReadOnlyList<StoredPrincipal> principals;
            try
            {
                principals = await engine.LoadPrincipalsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
            {
                throw new BackupDamagedException(
                    $"The databases of set '{setId}' were restored into '{target}', but StowDB could not load the users and grants: {e.Message} Delete the directory before trying again.", e);
            }

            var withoutGrants = principals.Where(p => p.Grants.Count == 0).Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            return new ServerRestore(setId, target, nodeId, restored, withoutGrants, defaultCreated);
        }
        finally
        {
            await engine.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool IsRoot(string root) => Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any();

    private static T OnRoot<T>(string root, Func<SC.CrystalBackupRoot, T> work)
    {
        try
        {
            using var opened = SC.CrystalBackupRoot.Open(root);
            return work(opened);
        }
        catch (Exception e) when (Translate(e, root) is var translated && !ReferenceEquals(translated, e))
        {
            throw translated;
        }
    }

    private static BackupListing ListingOf(SC.CrystalBackupRoot opened, bool stale) => new(
        opened.ListSets().Select(Map).OrderByDescending(s => s.Completed).ThenByDescending(s => s.Id, StringComparer.Ordinal).ToList(),
        opened.DamagedManifests().ToList(),
        stale);

    /// <summary>
    /// Test seam: takes SystemD.Crystal's own lock on the backup root and holds it until disposed, as another process's
    /// backup, verify, purge or restore would. Lets a test reach Crystal's real refusal at an exact point, with no timing.
    /// </summary>
    internal IDisposable HoldRoot()
    {
        Directory.CreateDirectory(_settings.Root);
        return SC.CrystalBackupRoot.Open(_settings.Root);
    }

    // ---- mapping ----

    private bool IsRoot() => IsRoot(_settings.Root);

    private static BackupListing Listing(SC.CrystalBackupRoot root, bool stale) => ListingOf(root, stale);

    private void Remember(Func<SC.CrystalBackupRoot, BackupListing> read)
    {
        try
        {
            using var root = SC.CrystalBackupRoot.Open(_settings.Root);
            Keep(read(root));
        }
        catch (SC.BackupRootLockedException)
        {
            // Another process took the root first; the last listing stands, and the next listing refreshes it.
        }
    }

    private void Keep(BackupListing listing)
    {
        lock (_listingLock)
        {
            _last = listing;
        }
    }

    // Times are UTC on the wire: Crystal hands back a set it has just written in local time, and one read from its
    // manifest in UTC, and the same instant must not be written two ways.
    private static BackupSet Map(SC.BackupSetInfo set) => new(
        set.SetId,
        set.Label,
        set.SourceNodeId,
        set.Started.ToUniversalTime(),
        set.Completed.ToUniversalTime(),
        set.Databases.Select(d => new BackupDatabaseEntry(d.Name, d.Bytes, d.Files, d.Sequence)).ToList(),
        set.Omitted.Select(o => new BackupOmission(o.Name, o.Reason)).ToList());

    /// <summary>Crystal's backup refusals, by name, as StowDB's (design § 3). An exception not in this table passes unchanged.</summary>
    private Exception Translate(Exception exception) => Translate(exception, _settings.Root);

    /// <summary>Crystal's backup refusals, by name, as StowDB's (design § 3). An exception not in this table passes unchanged.</summary>
    private static Exception Translate(Exception exception, string root) => exception switch
    {
        SC.BackupInProgressException e => new BackupInProgressException(
            $"A backup of this server is running and holds the backup root '{root}'.", e),
        SC.BackupRootLockedException e => new BackupInProgressException(
            $"The backup root '{root}' is held by a backup, verify, purge or restore, in this process or another.", e),
        SC.BackupSetNotFoundException e => new BackupSetNotFoundException(e.SetId),
        SC.BackupDamagedException e => new BackupDamagedException(e.Message, e),
        SC.CrystalFormatException e => new BackupFormatException($"{e.Message} {e.WayForward}".Trim(), e),
        SC.DatabaseNameTakenException e => new DatabaseAlreadyExistsException(e.Message),
        _ => ExceptionMap.Translate(exception),
    };
}

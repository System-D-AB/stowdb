#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Engine;

/// <summary>
/// One database's copy inside a backup set (spec 005 R3.1): the name it had when the backup began, its size, the number
/// of files and the sequence its copy was taken at. StowDB's record of what SystemD.Crystal reports, field for field.
/// </summary>
public sealed record BackupDatabaseEntry(string Name, long Bytes, int Files, long Sequence);

/// <summary>A database read at a backup's start and not in its set, and why (<c>dropped</c> during the backup, or <c>replaced</c>).</summary>
public sealed record BackupOmission(string Name, string Reason);

/// <summary>
/// A complete backup set (spec 005 R3.1). Each database is captured at its own moment; every write acknowledged before a
/// database's copy began is in the set.
/// </summary>
public sealed record BackupSet(
    string Id,
    string? Label,
    string Node,
    DateTimeOffset Started,
    DateTimeOffset Completed,
    IReadOnlyList<BackupDatabaseEntry> Databases,
    IReadOnlyList<BackupOmission> Omitted);

/// <summary>A backup that is running now (spec 005 R2.6): databases finished of the total, and the bytes copied so far.</summary>
public sealed record BackupProgress(int DatabasesDone, int DatabasesTotal, long BytesCopied);

/// <summary>
/// The sets of the backup root, newest first. <see cref="Stale"/> is true when a backup held the root and the list is the
/// last one read (spec 005 R3.5); <see cref="Damaged"/> names the manifests that are unreadable or fail their checksum.
/// </summary>
public sealed record BackupListing(IReadOnlyList<BackupSet> Sets, IReadOnlyList<string> Damaged, bool Stale);

/// <summary>One database's verify result. A damaged database is a result, not an error.</summary>
public sealed record DatabaseVerification(string Name, bool Ok, string? Problem);

/// <summary>What a verify found (spec 005 R3.3): quick (manifest, presence and sizes) or deep (every block checksum read).</summary>
public sealed record BackupVerification(string SetId, bool Deep, bool Ok, IReadOnlyList<DatabaseVerification> Databases);

/// <summary>What a purge kept and deleted (spec 005 R3.4), sets by id, and how many whole copies of an engine went with them.</summary>
public sealed record BackupPurge(IReadOnlyList<string> Kept, IReadOnlyList<string> Deleted, int EnginesDeleted);

/// <summary>
/// Spec 006 R3.4: what a purge kept and deleted, or, with <see cref="DryRun"/>, what it would; nothing is deleted then.
/// </summary>
public sealed record BackupPurgePlan(IReadOnlyList<string> Kept, IReadOnlyList<string> Deleted, int EnginesDeleted, bool DryRun);

/// <summary>
/// Spec 006 R4: a whole server restored offline into a new data directory. <see cref="NodeId"/> is the new store's own
/// node (R4.5); <see cref="UsersWithoutGrants"/> names the users the restored directory gives no database (R4.6).
/// </summary>
public sealed record ServerRestore(
    string SetId,
    string DataDirectory,
    string NodeId,
    IReadOnlyList<string> Databases,
    IReadOnlyList<string> UsersWithoutGrants,
    bool DefaultCreated);

/// <summary>
/// Spec 005 design § 2: the engine's backup and restore, in StowDB's types only. Nothing copies a file or reads a manifest
/// here: the backup set is SystemD.Crystal's. The composition root hands the server an implementation only when a backup
/// root is configured.
/// </summary>
public interface IStowBackup
{
    /// <summary>Backs up every live database, <c>-sys-</c> included, into the root. One at a time (<see cref="BackupInProgressException"/>).</summary>
    Task<BackupSet> BackupAsync(string? label, CancellationToken cancellationToken = default);

    /// <summary>The backup running now, or null.</summary>
    BackupProgress? Running { get; }

    /// <summary>The root's sets, newest first; the last listing, marked stale, while a backup holds the root.</summary>
    Task<BackupListing> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>One set, or null.</summary>
    Task<BackupSet?> GetAsync(string setId, CancellationToken cancellationToken = default);

    /// <summary>Verifies a set, quick or deep. Damage is in the result.</summary>
    Task<BackupVerification> VerifyAsync(string setId, bool deep, CancellationToken cancellationToken = default);

    /// <summary>Keeps the newest <paramref name="keepLast"/> sets and deletes the rest.</summary>
    Task<BackupPurge> PurgeAsync(int keepLast, CancellationToken cancellationToken = default);

    /// <summary>Restores one database of a set as a copy beside the live one: a new name and a new identity.</summary>
    Task<DatabaseInfo> RestoreCopyAsync(string setId, string database, string asName, CancellationToken cancellationToken = default);

    /// <summary>Exchanges two databases' names in one atomic step. Requests in flight finish against the database they started on.</summary>
    Task SwapDatabasesAsync(string first, string second, CancellationToken cancellationToken = default);
}

/// <summary>Spec 005 R2.3, R3.5: a backup holds the root. The message names when it started, or that another process holds the root.</summary>
public sealed class BackupInProgressException : StowException
{
    public BackupInProgressException(string message) : base(message)
    {
    }

    public BackupInProgressException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>Spec 005 R3.2: the root has no such set.</summary>
public sealed class BackupSetNotFoundException : StowException
{
    public BackupSetNotFoundException(string setId)
        : base($"Backup set '{setId}' does not exist in the backup root.")
    {
        SetId = setId;
    }

    public string SetId { get; }
}

/// <summary>Spec 005 R8.1: the set's manifest, or a database's backup in it, is damaged; the restore is refused.</summary>
public sealed class BackupDamagedException : StowException
{
    public BackupDamagedException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>Spec 005 design § 3: the set records a format this build does not read (<c>422 format_version</c>); the message says what to do.</summary>
public sealed class BackupFormatException : StowException
{
    public BackupFormatException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>Spec 005 R1.2: no backup root is configured.</summary>
public sealed class BackupNotConfiguredException : StowException
{
    public BackupNotConfiguredException()
        : base("No backup root is configured on this server.")
    {
    }
}

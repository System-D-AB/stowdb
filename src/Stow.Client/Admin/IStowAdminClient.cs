using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Client.Admin;

public interface IStowAdminClient
{
    Task<StowResult<CapabilitiesInfo>> GetCapabilitiesAsync(CancellationToken ct = default);
    Task<StowResult<WhoAmIInfo>> GetWhoAmIAsync(CancellationToken ct = default);

    Task<StowResult<IReadOnlyList<DatabaseInfo>>> ListDatabasesAsync(CancellationToken ct = default);
    Task<StowResult<string>> CreateDatabaseAsync(string databaseName, CancellationToken ct = default);
    Task<StowResult<string>> DropDatabaseAsync(string databaseName, CancellationToken ct = default);

    // Stow_boxes, indexes, _queryable, _shape and export belong to a database: IStowDatabase and IDocumentBox (spec 014
    // R2.4). Import stays here, because it may create a database and needs admin.
    Task<StowResult<string>> ImportDatabaseArchiveAsync(string databaseName, byte[] archiveBytes, bool overwrite = false, CancellationToken ct = default);

    Task<StowResult<IReadOnlyList<PrincipalInfo>>> ListPrincipalsAsync(CancellationToken ct = default);
    Task<StowResult<CreatePrincipalResult>> CreatePrincipalAsync(string id, string secret, CancellationToken ct = default);
    Task<StowResult<string>> RevokePrincipalAsync(string id, CancellationToken ct = default);
    Task<StowResult<string>> GrantRoleAsync(string userId, string database, string role, CancellationToken ct = default);

    /// <summary>Revokes one grant (<c>DELETE /v2/_grants/{id}/{db}</c>); <c>*</c> revokes the server admin role.</summary>
    Task<StowResult<string>> RevokeGrantAsync(string userId, string database, CancellationToken ct = default);

    Task<StowResult<string>> GetHealthLiveAsync(CancellationToken ct = default);
    Task<StowResult<string>> GetHealthReadyAsync(CancellationToken ct = default);

    // ---- Spec 005: physical backup (admin on *). A server with no backup root refuses each with backup_not_configured. ----

    /// <summary>
    /// Starts a backup of every database (<c>POST /v2/_backups</c>). With <paramref name="wait"/> the call returns the
    /// set when the backup ends; without, it returns null as soon as the server accepted it. A waiting call that is
    /// cancelled stops waiting, never the backup: cancel it with <see cref="CancelBackupAsync"/>.
    /// </summary>
    Task<StowResult<BackupSetInfo?>> StartBackupAsync(string? label = null, bool wait = false, CancellationToken ct = default);

    /// <summary>The running backup's progress, or null when none runs.</summary>
    Task<StowResult<BackupProgressInfo?>> GetRunningBackupAsync(CancellationToken ct = default);

    /// <summary>Cancels the running backup: true when one was cancelled, false when none ran. No set is written.</summary>
    Task<StowResult<bool>> CancelBackupAsync(CancellationToken ct = default);

    /// <summary>The backup root's sets, newest first.</summary>
    Task<StowResult<BackupListInfo>> ListBackupsAsync(CancellationToken ct = default);

    /// <summary>One set; a set that does not exist is a failure with <c>not_found</c>.</summary>
    Task<StowResult<BackupSetInfo>> GetBackupAsync(string setId, CancellationToken ct = default);

    /// <summary>A quick, or deep, verify of one set. Damage is in the result.</summary>
    Task<StowResult<BackupVerifyInfo>> VerifyBackupAsync(string setId, bool deep = false, CancellationToken ct = default);

    /// <summary>Keeps the newest <paramref name="keepLast"/> sets and deletes the rest.</summary>
    Task<StowResult<BackupPurgeInfo>> PurgeBackupsAsync(int keepLast, CancellationToken ct = default);

    /// <summary>Restores one database of a set as a copy named <paramref name="asName"/>, beside the live one. Returns the new name.</summary>
    Task<StowResult<string>> RestoreBackupCopyAsync(string setId, string database, string asName, CancellationToken ct = default);

    /// <summary>Exchanges two databases' names in one atomic step (<c>POST /v2/dbs/{db}/_swap</c>).</summary>
    Task<StowResult<string>> SwapDatabasesAsync(string database, string with, CancellationToken ct = default);
}

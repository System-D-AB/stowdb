using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stow.Engine;
using SC = SystemD.Crystal;

namespace Stow.Storage.Crystal;

/// <summary>
/// Spec 005 design § 3: the two backup operations that change what the engine holds open, so they run under the DDL
/// gate beside create and drop. Everything that only reads a backup root is in <see cref="CrystalBackups"/>.
/// </summary>
public sealed partial class CrystalEngine
{
    /// <summary>The Crystal store, for <see cref="CrystalBackups"/> in this assembly.</summary>
    internal SC.CrystalStore Store
    {
        get
        {
            EnsureOpen();
            return _store;
        }
    }

    /// <summary>
    /// Spec 005 R4.1: restores <paramref name="database"/> of the set as a copy named <paramref name="asName"/> (a new
    /// name and a new identity), then opens it as any database is opened: catalogue load, recovery, and its
    /// <c>-auth-</c> box. The server keeps serving; nothing else changes.
    /// </summary>
    internal async Task<Stow.Engine.DatabaseInfo> RestoreCopyAsync(
        string root,
        string setId,
        string database,
        string asName,
        CancellationToken cancellationToken)
    {
        EnsureOpen();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Find(asName) is not null)
            {
                throw new DatabaseAlreadyExistsException(asName);
            }

            var options = new SC.RestoreOptions
            {
                Databases = [database],
                Rename = new Dictionary<string, string> { [database] = asName },
                NewIdentity = true,
            };
            await _store.RestoreAsync(root, setId, options, cancellationToken).ConfigureAwait(false);

            await OpenUnderGateAsync(asName, cancellationToken).ConfigureAwait(false);
            var stored = Find(asName) ?? throw new DatabaseNotFoundException(asName);
            return new Stow.Engine.DatabaseInfo(stored.Name, FolderOf(stored));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Spec 005 R4.4: exchanges two databases' names in one registry batch (Crystal's <c>SwapDatabases</c>). Crystal
    /// swaps aliases: a handle keeps addressing its own database under its new name. A view is bound to its handle, so
    /// both entries leave the open map without being closed: a request that already holds a view finishes against the
    /// database it started on, and the next request for either name opens a view of whatever the name now means.
    /// StowDB has no writer drain, so the window is the requests already past their lookup, and no longer.
    /// </summary>
    internal async Task SwapAsync(string first, string second, CancellationToken cancellationToken)
    {
        EnsureOpen();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var a = Find(first) ?? throw new DatabaseNotFoundException(first);
            var b = Find(second) ?? throw new DatabaseNotFoundException(second);
            if (string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidParameterException(
                    $"'{first}' and '{second}' are the same database; a swap needs two.",
                    field: "with",
                    remedy: "Name a different database.");
            }

            _store.SwapDatabases(_store.OpenDatabase(a.Name), _store.OpenDatabase(b.Name));
            _open.Remove(a.Name);
            _open.Remove(b.Name);
        }
        finally
        {
            _gate.Release();
        }
    }
}

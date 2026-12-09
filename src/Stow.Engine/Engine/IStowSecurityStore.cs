using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Engine;

/// <summary>
/// A principal as stored: its name (unique on the server), password salt and hash, and its grants as
/// database → role, where <c>*</c> means every database. Roles and kinds travel as their lower-case names,
/// so this contract does not depend on the server's auth types.
/// </summary>
public sealed record StoredPrincipal(
    string Name,
    string Kind,
    byte[] Salt,
    byte[] Hash,
    IReadOnlyDictionary<string, string> Grants,
    DateTimeOffset CreatedAt,
    string HashScheme = null);

/// <summary>
/// Where users and grants are kept, for an engine that keeps them (V52). An engine opts in by
/// implementing this beside <see cref="IStowEngine"/>; the server checks with <c>engine as
/// IStowSecurityStore</c>, so <see cref="IStowEngine"/> itself does not change. An engine that does not
/// implement it leaves users in memory.
/// <para>
/// Users live in the instance database; each database keeps the grants on itself. A grant is stored
/// against the user's server-generated id, never only the name, so a re-created name never inherits
/// a deleted user's grants.
/// </para>
/// </summary>
public interface IStowSecurityStore
{
    /// <summary>
    /// Spec 004 R5: what identifies the users and the grants on <paramref name="database"/> as stored now. It changes with
    /// every change to either, so a node whose storage changes beneath it (a reader) knows by comparing it whether to load
    /// its credentials again. Empty when nothing is stored yet.
    /// </summary>
    Task<string> SecurityStampAsync(string database, CancellationToken cancellationToken = default);

    /// <summary>Every stored principal, with the grants of every database that still exists.</summary>
    Task<IReadOnlyList<StoredPrincipal>> LoadPrincipalsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates or replaces the principal named <see cref="StoredPrincipal.Name"/> and makes each database's
    /// grants match <see cref="StoredPrincipal.Grants"/>. A grant on a database that no longer exists is
    /// skipped: there is nowhere to keep it, and nothing for it to grant.
    /// </summary>
    Task SavePrincipalAsync(StoredPrincipal principal, CancellationToken cancellationToken = default);

    /// <summary>Deletes the principal. Its grants in other databases match nobody from then on.</summary>
    Task<bool> DeletePrincipalAsync(string name, CancellationToken cancellationToken = default);
}

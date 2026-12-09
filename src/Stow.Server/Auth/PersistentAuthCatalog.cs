using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Engine;

namespace Stow.Server.Auth;

/// <summary>
/// The credential catalogue, kept in the engine (V52, 229 S4). Every credential is held in memory, so
/// authentication stays a dictionary lookup, and every change is written through
/// <see cref="IStowSecurityStore"/> before it is applied in memory, so memory is never ahead of disk.
/// Used when the engine implements <see cref="IStowSecurityStore"/>; otherwise the server keeps
/// <see cref="AuthCatalog"/>, in memory, as before.
/// </summary>
public sealed class PersistentAuthCatalog : IAuthCatalog
{
    private readonly IStowSecurityStore _store;
    private volatile ConcurrentDictionary<string, CredentialRecord> _credentials = new(StringComparer.Ordinal);

    private PersistentAuthCatalog(IStowSecurityStore store)
    {
        _store = store;
    }

    /// <summary>BOOTSTRAP: loads every stored credential once, before the server serves.</summary>
    public static PersistentAuthCatalog Load(IStowSecurityStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var catalog = new PersistentAuthCatalog(store);
        // BOOTSTRAP (playbook § 6, rule 4): runs once in StowServerApp.Build, before requests.
        foreach (var principal in store.LoadPrincipalsAsync().GetAwaiter().GetResult())
        {
            var record = FromStored(principal);
            catalog._credentials[record.Id] = record;
        }

        return catalog;
    }

    /// <summary>Spec 003 R3.2: the stored credentials, read again and swapped in whole, so a lookup never sees half.</summary>
    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        var fresh = new ConcurrentDictionary<string, CredentialRecord>(StringComparer.Ordinal);
        foreach (var principal in await _store.LoadPrincipalsAsync(cancellationToken).ConfigureAwait(false))
        {
            var record = FromStored(principal);
            fresh[record.Id] = record;
        }

        _credentials = fresh;
    }

    public CredentialRecord GetCredential(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _credentials.TryGetValue(id, out var credential) ? credential : null;
    }

    public void SaveCredential(CredentialRecord credential)
    {
        // BOOTSTRAP only (playbook § 6, rule 4): startup seeding of the admin credentials.
        // Request paths call SaveCredentialAsync.
        SaveCredentialAsync(credential).GetAwaiter().GetResult();
    }

    public bool DeleteCredential(string id)
    {
        // BOOTSTRAP only (playbook § 6, rule 4). Request paths call DeleteCredentialAsync.
        return DeleteCredentialAsync(id).GetAwaiter().GetResult();
    }

    public async Task SaveCredentialAsync(CredentialRecord credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (string.IsNullOrWhiteSpace(credential.Id))
        {
            throw new ArgumentException("Credential Id cannot be null or empty.", nameof(credential));
        }

        await _store.SavePrincipalAsync(ToStored(credential), cancellationToken).ConfigureAwait(false);
        _credentials[credential.Id] = credential;
    }

    public async Task<bool> DeleteCredentialAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var deleted = await _store.DeletePrincipalAsync(id, cancellationToken).ConfigureAwait(false);
        return _credentials.TryRemove(id, out _) || deleted;
    }

    public bool HasAnyAdminCredential() =>
        _credentials.Values.Any(c => c != null && c.ToPrincipal().IsAdmin);

    public IReadOnlyList<CredentialRecord> ListCredentials() => _credentials.Values.ToArray();

    private static StoredPrincipal ToStored(CredentialRecord credential) => new(
        credential.Id,
        credential.Kind.ToString().ToLowerInvariant(),
        credential.Salt ?? [],
        credential.Hash ?? [],
        (credential.Grants ?? new Dictionary<string, StowRole>())
            .ToDictionary(g => g.Key, g => g.Value.ToString().ToLowerInvariant(), StringComparer.OrdinalIgnoreCase),
        credential.CreatedAt,
        credential.HashScheme);

    private static CredentialRecord FromStored(StoredPrincipal principal) => new()
    {
        Id = principal.Name,
        Kind = Enum.Parse<PrincipalKind>(principal.Kind, ignoreCase: true),
        Salt = principal.Salt,
        Hash = principal.Hash,
        Grants = principal.Grants.ToDictionary(
            g => g.Key,
            g => Enum.Parse<StowRole>(g.Value, ignoreCase: true),
            StringComparer.OrdinalIgnoreCase),
        CreatedAt = principal.CreatedAt,

        // V57: a record stored before the scheme was recorded was hashed the old way.
        HashScheme = principal.HashScheme ?? TokenHasher.LegacyScheme,
    };
}

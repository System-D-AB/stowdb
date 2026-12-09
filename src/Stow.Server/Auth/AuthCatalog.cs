using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Server.Auth;

/// <summary>
/// Catalog interface for managing user and node authentication credentials (R3, R4.5, C38).
/// </summary>
public interface IAuthCatalog
{
    /// <summary>A memory lookup: authentication runs this on every request.</summary>
    CredentialRecord GetCredential(string id);

    /// <summary>
    /// Bootstrap only: startup seeding of the admin credentials. Request paths use
    /// <see cref="SaveCredentialAsync"/>, which persists without blocking (V52, 229 S4).
    /// </summary>
    void SaveCredential(CredentialRecord credential);

    /// <summary>Bootstrap only. Request paths use <see cref="DeleteCredentialAsync"/>.</summary>
    bool DeleteCredential(string id);

    bool HasAnyAdminCredential();
    IReadOnlyList<CredentialRecord> ListCredentials();

    /// <summary>Saves and, where the catalogue is persisted, writes through before returning.</summary>
    Task SaveCredentialAsync(CredentialRecord credential, CancellationToken cancellationToken = default)
    {
        SaveCredential(credential);
        return Task.CompletedTask;
    }

    /// <summary>Deletes and, where the catalogue is persisted, writes through before returning.</summary>
    Task<bool> DeleteCredentialAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromResult(DeleteCredential(id));

    /// <summary>
    /// Spec 003 R3.2: reads every stored credential again, for a node whose storage changes beneath its memory
    /// (replication). A catalogue held only in memory has nothing to read.
    /// </summary>
    Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// In-memory credential catalog (spec 025). Persistent V17 tokens are spec 029.
/// </summary>
public sealed class AuthCatalog : IAuthCatalog
{
    private readonly ConcurrentDictionary<string, CredentialRecord> _credentials = new(StringComparer.Ordinal);

    public CredentialRecord GetCredential(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _credentials.TryGetValue(id, out var cred) ? cred : null;
    }

    public void SaveCredential(CredentialRecord credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (string.IsNullOrWhiteSpace(credential.Id))
        {
            throw new ArgumentException("Credential Id cannot be null or empty.", nameof(credential));
        }

        _credentials[credential.Id] = credential;
    }

    public bool DeleteCredential(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        return _credentials.TryRemove(id, out _);
    }

    public bool HasAnyAdminCredential() =>
        _credentials.Values.Any(c => c != null && c.ToPrincipal().IsAdmin);

    public IReadOnlyList<CredentialRecord> ListCredentials() =>
        _credentials.Values.ToArray();
}

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Stow.Server.Auth;

/// <summary>
/// V57 (spec 231 R9.3–R9.5): tokens that verified, remembered so only their first use pays the slow hash.
/// <list type="bullet">
/// <item>The key is a SHA-256 of the token; the token itself is never kept.</item>
/// <item>The value is the credential id and a fingerprint of the credential's stored hash. A changed secret changes
/// the stored hash, a deleted credential is gone from the catalogue: either way the entry stops matching and is
/// verified again. Nothing has to notify the cache.</item>
/// <item>Grants are not here: they are read from the in-memory catalogue on every request, so a grant or a revocation
/// applies to the next request.</item>
/// <item>Failed verifications are never added: guessing always pays the full hash.</item>
/// <item>Bounded; the least recently used entry is evicted first.</item>
/// </list>
/// </summary>
public sealed class VerifiedTokenCache
{
    public const int DefaultCapacity = 10_000;

    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _order = new();

    public VerifiedTokenCache(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public static string KeyOf(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static string FingerprintOf(byte[] storedHash) =>
        storedHash is null ? "" : Convert.ToHexString(SHA256.HashData(storedHash));

    /// <summary>The credential a token verified for, if the credential's stored hash is still the one it verified against.</summary>
    public bool TryGet(string key, string currentFingerprint, out string credentialId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var node))
            {
                if (string.Equals(node.Value.Fingerprint, currentFingerprint, StringComparison.Ordinal))
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    credentialId = node.Value.CredentialId;
                    return true;
                }

                _order.Remove(node);
                _entries.Remove(key);
            }
        }

        credentialId = null;
        return false;
    }

    /// <summary>The credential id a key was cached for, without checking it: the caller looks the credential up.</summary>
    public string PeekCredential(string key)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(key, out var node) ? node.Value.CredentialId : null;
        }
    }

    public void Add(string key, string credentialId, string fingerprint)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                _order.Remove(existing);
                _entries.Remove(key);
            }

            var node = _order.AddFirst(new Entry(key, credentialId, fingerprint));
            _entries[key] = node;
            while (_entries.Count > _capacity)
            {
                var last = _order.Last!;
                _order.RemoveLast();
                _entries.Remove(last.Value.Key);
            }
        }
    }

    private sealed record Entry(string Key, string CredentialId, string Fingerprint);
}

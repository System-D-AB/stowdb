using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.AspNetCore.Http;

namespace Stow.Server.Protocol;

/// <summary>
/// Cache record for an idempotent write request outcome (R5.6, V6).
/// </summary>
public sealed class IdempotentOutcome
{
    public int StatusCode { get; init; }
    public byte[] Body { get; init; }
    public string ETag { get; init; }
    public string ContentType { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Thread-safe in-memory idempotency cache (R5.6, Spec 020 R4).
/// Instance-scoped to prevent cross-server collision in test/local hosts.
/// Uses bounded sliding eviction (purging oldest expired records on capacity limit).
/// </summary>
public sealed class IdempotencyStore
{
    private sealed class CacheEntry
    {
        public IdempotentOutcome Outcome { get; }
        public long LastAccessedTicks;

        public CacheEntry(IdempotentOutcome outcome)
        {
            Outcome = outcome;
            LastAccessedTicks = Environment.TickCount64;
        }

        public void Touch() => Interlocked.Exchange(ref LastAccessedTicks, Environment.TickCount64);
    }

    private readonly ConcurrentDictionary<string, CacheEntry> _cache;
    private readonly int _maxEntries;
    private readonly TimeSpan _retentionWindow;

    public IdempotencyStore(int maxEntries = 10_000, TimeSpan? retentionWindow = null)
    {
        _maxEntries = maxEntries;
        _retentionWindow = retentionWindow ?? TimeSpan.FromHours(24);
        _cache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);
    }

    public int Count => _cache.Count;

    private static string MakeKey(string principalId, string database, string idempotencyKey) =>
        $"{principalId}:{database}:{idempotencyKey}";

    public bool TryGet(string principalId, string database, string idempotencyKey, out IdempotentOutcome outcome)
    {
        outcome = null;
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return false;

        var key = MakeKey(principalId, database, idempotencyKey);
        if (_cache.TryGetValue(key, out var entry))
        {
            // Verify entry has not exceeded retention window
            if (DateTimeOffset.UtcNow - entry.Outcome.CreatedAt > _retentionWindow)
            {
                _cache.TryRemove(key, out _);
                return false;
            }

            entry.Touch();
            outcome = entry.Outcome;
            return true;
        }

        return false;
    }

    public void Store(string principalId, string database, string idempotencyKey, IdempotentOutcome outcome)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || outcome == null) return;

        EnsureCapacity();

        var key = MakeKey(principalId, database, idempotencyKey);
        _cache[key] = new CacheEntry(outcome);
    }

    private void EnsureCapacity()
    {
        if (_cache.Count < _maxEntries) return;

        // Bounded LRU/TTL eviction: first purge expired entries
        var now = DateTimeOffset.UtcNow;
        var expiredKeys = new List<string>();

        foreach (var kvp in _cache)
        {
            if (now - kvp.Value.Outcome.CreatedAt > _retentionWindow)
            {
                expiredKeys.Add(kvp.Key);
            }
        }

        foreach (var k in expiredKeys)
        {
            _cache.TryRemove(k, out _);
        }

        // If still over capacity, evict oldest accessed entries (LRU)
        if (_cache.Count >= _maxEntries)
        {
            var entriesToEvict = _cache
                .OrderBy(kvp => Interlocked.Read(ref kvp.Value.LastAccessedTicks))
                .Take(_maxEntries / 10 + 1) // Evict oldest 10%
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var k in entriesToEvict)
            {
                _cache.TryRemove(k, out _);
            }
        }
    }
}

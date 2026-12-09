using System;
using System.Collections.Generic;
using System.Threading;

namespace Stow.Server.Observability;

/// <summary>
/// Counter keys for in-memory metrics (F3, R7.3).
/// </summary>
public enum CounterKey
{
    RequestsTotal = 0,
    RequestsSuccess = 1,
    RequestsFailed = 2,
    AuthFailures = 3,
    PointReads = 4,
    Queries = 5,
    Writes = 6,
    Deletes = 7,
    BytesRead = 8,
    BytesWritten = 9,
    SchemaReads = 10,
    SchemaWrites = 11,
    RateLimitRejections = 12
}

/// <summary>
/// Allocation-free in-memory counters (D19, R7.3, F3).
/// Incremented with atomic Interlocked instructions on the hot path without ILogger allocations.
/// </summary>
public static class Counters
{
    private static readonly int KeyCount = Enum.GetValues<CounterKey>().Length;
    private static readonly long[] Values = new long[KeyCount];

    /// <summary>
    /// Increments a counter by 1 without allocating.
    /// </summary>
    public static void Increment(CounterKey key)
    {
        Interlocked.Increment(ref Values[(int)key]);
    }

    /// <summary>
    /// Adds a value to a counter without allocating.
    /// </summary>
    public static void Add(CounterKey key, long value)
    {
        Interlocked.Add(ref Values[(int)key], value);
    }

    /// <summary>
    /// Gets the current value of a counter.
    /// </summary>
    public static long Get(CounterKey key)
    {
        return Interlocked.Read(ref Values[(int)key]);
    }

    /// <summary>
    /// Resets all counters to zero (useful for test fixtures).
    /// </summary>
    public static void Reset()
    {
        for (int i = 0; i < Values.Length; i++)
        {
            Interlocked.Exchange(ref Values[i], 0);
        }
    }

    /// <summary>
    /// Takes an immutable snapshot of all counter values.
    /// </summary>
    public static IReadOnlyDictionary<string, long> GetSnapshot()
    {
        var snapshot = new Dictionary<string, long>(KeyCount);
        foreach (var key in Enum.GetValues<CounterKey>())
        {
            snapshot[key.ToString()] = Get(key);
        }
        return snapshot;
    }
}

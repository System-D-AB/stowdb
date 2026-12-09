using System;
using System.Collections.Generic;
using System.Threading;

namespace Stow.Server.Observability;

/// <summary>
/// Slow operation trace record (R6.2).
/// </summary>
public sealed record SlowOpEntry(
    DateTimeOffset Timestamp,
    string Operation,
    string Box,
    string DocumentId,
    double DurationMs,
    string ErrorCode,
    ulong Sequence);

/// <summary>
/// Lock-free fixed-capacity circular ring buffer profiler for slow operations (R6.1, R6.4, R6.5, R9.4).
/// </summary>
public sealed class SlowOpsProfiler
{
    private readonly SlowOpEntry[] _ring;
    private readonly ObservabilityOptions _options;
    private int _writeIndex = -1;
    private int _sampleCounter = 0;

    public ObservabilityOptions Options => _options;
    public int Capacity => _ring.Length;

    public SlowOpsProfiler(ObservabilityOptions options = null)
    {
        _options = options ?? new ObservabilityOptions();
        int capacity = Math.Max(1, _options.SlowOpsCapacity);
        _ring = new SlowOpEntry[capacity];
    }

    /// <summary>
    /// Records an operation. Hot-path branch avoids all allocations when mode is Off or duration under threshold.
    /// </summary>
    public void Record(
        string operation,
        string box,
        string documentId,
        double durationMs,
        string errorCode = null,
        ulong sequence = 0)
    {
        var mode = _options.SlowOpsMode;
        if (mode == ProfilerMode.Off)
            return;

        if (mode == ProfilerMode.Slow && durationMs < _options.SlowOpsThresholdMs)
            return;

        if (mode == ProfilerMode.Sample)
        {
            int sampleRate = Math.Max(1, _options.SlowOpsSampleRate);
            if (Interlocked.Increment(ref _sampleCounter) % sampleRate != 0)
                return;
        }

        var entry = new SlowOpEntry(
            DateTimeOffset.UtcNow,
            operation,
            box,
            documentId,
            durationMs,
            errorCode,
            sequence);

        int nextIdx = (int)((uint)Interlocked.Increment(ref _writeIndex) % (uint)_ring.Length);
        _ring[nextIdx] = entry;
    }

    /// <summary>
    /// Returns recorded entries, newest first (R6.3).
    /// </summary>
    public IReadOnlyList<SlowOpEntry> GetEntries(int limit = 100)
    {
        int currentWrite = Volatile.Read(ref _writeIndex);
        if (currentWrite < 0)
            return Array.Empty<SlowOpEntry>();

        var result = new List<SlowOpEntry>();
        int count = Math.Min(currentWrite + 1, _ring.Length);
        count = Math.Min(count, limit);

        for (int i = 0; i < count; i++)
        {
            int idx = (int)(((uint)(currentWrite - i)) % (uint)_ring.Length);
            var entry = _ring[idx];
            if (entry != null)
            {
                result.Add(entry);
            }
        }

        return result;
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Encoding;
using Stow.Layout.Statistics;
using SystemD.Crystal;
using CrystalSnapshot = SystemD.Crystal.Snapshot;
using Stow.Layout;
using KeyRange = Stow.Layout.KeyRange;
using KeyValue = Stow.Layout.KeyValue;

namespace Stow.Storage.Kernel;

/// <summary>
/// 235 R7.2, R8 — <see cref="IOrderedStore"/> over one stow_box's Crystal box: through a query's snapshot, or, without one,
/// through a short snapshot per call. Keys and ranges are relative to the Crystal box, as the layout writes them; the tags keep a
/// stow_box's documents, index entries and overflow bodies apart, so all three of a query's stores are this one.
/// <para>
/// <b>An open range is refused</b>: inside a Crystal box it would cross tags (a document scan reaching index entries).
/// Every range the layout builds is bounded inside its tag (design § 8).
/// </para>
/// <para>
/// SystemD.Crystal's calls are synchronous native work and complete inline (the playbook (§ 6), async rule 3). Measured
/// on 2026-08-17: thread-pool occupancy grew by +0 threads from 1 to 32 concurrent queries. Async here buys
/// composition, cancellation and early termination. It buys no threads.
/// Never Task.WhenAll over store work expecting parallelism: measured, 32 "concurrent" queries took exactly 32x one query, on one thread, and nothing threw. Parallelism comes from worker count, not from await.
/// </para>
/// </summary>
public sealed class BoxStore : IOrderedStore, IRangeStatistics
{
    private readonly KernelDatabase _database;
    private readonly Box _box;
    private readonly CrystalSnapshot? _snapshot;

    internal BoxStore(KernelDatabase database, Box box, CrystalSnapshot? snapshot)
    {
        _database = database;
        _box = box;
        _snapshot = snapshot;
    }

    public ValueTask<byte[]?> GetAsync(ReadOnlyMemory<byte> key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_snapshot is not null)
        {
            return new ValueTask<byte[]?>(_snapshot.Get(_box, key.Span));
        }

        using var snapshot = _database.Handle.Snapshot();
        return new ValueTask<byte[]?>(snapshot.Get(_box, key.Span));
    }

    // Crystal completes inline. The iterator is async so the enumeration is disposed on break, throw and
    // cancellation (R7.5); there is no task to await.
#pragma warning disable CS1998
    public async IAsyncEnumerable<KeyValue> ScanAsync(
        KeyRange range,
        bool forward,
        [EnumeratorCancellation] CancellationToken cancellationToken)
#pragma warning restore CS1998
    {
        var (lower, upper) = Bounded(range);
        cancellationToken.ThrowIfCancellationRequested();
        var owned = _snapshot is null ? _database.Handle.Snapshot() : null;
        try
        {
            var snapshot = _snapshot ?? owned!;
            var direction = forward ? ScanDirection.Forward : ScanDirection.Backward;
            foreach (var row in snapshot.Scan(_box, lower, upper, int.MaxValue, direction))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new KeyValue(row.Key, row.Value);
            }
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>The sampler: walks the range. Kept for the below-resolution case.</summary>
    [Obsolete("The sampler: use EstimateEntriesAsync with a mean entry width.")]
    public ValueTask<long> EstimateEntriesAsync(KeyRange range, CancellationToken cancellationToken) =>
        new SampledRangeEstimator(this).EstimateEntriesAsync(range, cancellationToken);

    /// <summary>Crystal's estimate of the range's bytes, memtables included. It does not scan.</summary>
    public ulong? ApproximateBytes(KeyRange range) => Bytes(range);

    /// <summary>
    /// Entries, as approximate bytes divided by the index's mean entry width. Where Crystal reports 0 bytes the range
    /// is below resolution (0 does not mean empty), and the sampler answers it.
    /// </summary>
    public ValueTask<RangeCardinality> EstimateEntriesAsync(
        KeyRange range,
        double meanEntryBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (lower, upper) = Bounded(range);
        if (OrderPreservingEncoder.CompareUnsigned(lower, upper) >= 0)
        {
            return new ValueTask<RangeCardinality>(new RangeCardinality(0, false));
        }

        var entries = ToEntries(Bytes(range), meanEntryBytes);
        return entries > 0
            ? new ValueTask<RangeCardinality>(new RangeCardinality(entries, false))
            : SampleBelowFloorAsync(range, cancellationToken);
    }

    private async ValueTask<RangeCardinality> SampleBelowFloorAsync(KeyRange range, CancellationToken cancellationToken)
    {
        var sampled = await new SampledRangeEstimator(this)
            .EstimateEntriesAsync(range, cancellationToken)
            .ConfigureAwait(false);
        return new RangeCardinality(sampled, true);
    }

    /// <summary>Bytes divided by the mean entry width, rounded (211 § 3). 0 when either is 0.</summary>
    internal static long ToEntries(ulong bytes, double meanEntryBytes)
    {
        if (bytes == 0 || meanEntryBytes <= 0 || double.IsNaN(meanEntryBytes))
        {
            return 0;
        }

        var entries = bytes / meanEntryBytes;
        return entries >= long.MaxValue ? long.MaxValue : (long)Math.Round(entries);
    }

    private ulong Bytes(KeyRange range)
    {
        var (lower, upper) = Bounded(range);
        if (OrderPreservingEncoder.CompareUnsigned(lower, upper) >= 0)
        {
            return 0;
        }

        var bytes = _database.Handle.ApproximateBytes(_box, lower, upper);
        return bytes <= 0 ? 0UL : (ulong)bytes;
    }

    private static (byte[] Lower, byte[] Upper) Bounded(KeyRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (range.Lower is null || range.Upper is null)
        {
            throw new ArgumentException(
                "A box store reads bounded ranges only: an open side would cross the layout's tags inside the box.",
                nameof(range));
        }

        return (range.Lower, range.Upper);
    }
}

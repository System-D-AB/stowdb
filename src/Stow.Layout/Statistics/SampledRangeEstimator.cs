using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Encoding;

namespace Stow.Layout.Statistics;

/// <summary>One sample of a range: an entry estimate and the average bytes of the entries it saw.</summary>
public readonly record struct RangeSample(long Entries, double MeanEntryBytes);

/// <summary>
/// Estimates a range by seeking to a fixed number of points and reading a fixed
/// window at each. This sample is a fallback for a native approximate-size estimate.
/// <para>
/// Measured 2026-09-23: a native approximate-size call over half of a uniform
/// 200 000-entry range reported 820 742 bytes against 1 642 387 for the whole —
/// 49,97 %, an error of 0,06 %, against this sampler's 9,5 % on its best row and
/// 128 % on its worst. Replacing this class is a correctness-relevant change to
/// what the planner is told and belongs to its own spec, not to the package swap.
/// </para>
/// <para>
/// The width is an average. A string index whose values vary in length estimates
/// worse than a long index. Probes run one after another. Async here buys composition,
/// cancellation, and early termination. It buys no threads.
/// Never Task.WhenAll over store work expecting parallelism — measured: 32 "concurrent"
/// queries took exactly 32x one query, on one thread. SystemD.Crystal's calls complete inline.
/// </para>
/// </summary>
public sealed class SampledRangeEstimator : IRangeStatistics
{
    public const int ProbeCount = 16;

    public const int Window = 32;

    /// <summary>
    /// A window of 32 over a uniform 100 000-entry id estimates at about 3 000×.
    /// Above this the window sits in one bucket of a low-cardinality prefix and the
    /// integer span is the empty space, which is how 118 string entries became 6.7e8.
    /// </summary>
    private const double MaxRatio = 8192;

    private const int MaxBuckets = 16;

    private const int MaxDepth = 8;

    private int _reads;

    private readonly IOrderedStore _store;

    public SampledRangeEstimator(IOrderedStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public async ValueTask<long> EstimateEntriesAsync(KeyRange range, CancellationToken cancellationToken)
    {
        var sample = await MeasureAsync(range, cancellationToken).ConfigureAwait(false);
        return sample.Entries;
    }

    /// <summary>
    /// This estimator has no file sizes, so <paramref name="meanEntryBytes"/> is not
    /// applied. The leaf uses that width for the native call and calls
    /// <see cref="EstimateEntriesAsync(KeyRange, CancellationToken)"/> when the files
    /// return nothing.
    /// </summary>
    public async ValueTask<RangeCardinality> EstimateEntriesAsync(
        KeyRange range,
        double meanEntryBytes,
        CancellationToken cancellationToken)
    {
        _ = meanEntryBytes;
        var entries = await EstimateEntriesAsync(range, cancellationToken).ConfigureAwait(false);
        return new RangeCardinality(entries, false);
    }

    /// <summary>The sampler has no file sizes. Null is not zero bytes.</summary>
    public ulong? ApproximateBytes(KeyRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        return null;
    }

    public async ValueTask<RangeSample> MeasureAsync(KeyRange range, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(range);
        cancellationToken.ThrowIfCancellationRequested();
        if (range.Lower is null || range.Upper is null)
        {
            throw new ArgumentException(
                "An open range is not estimated. Scanning it to find the end would move the cost, not remove it.",
                nameof(range));
        }

        if (OrderPreservingEncoder.CompareUnsigned(range.Lower, range.Upper) >= 0)
        {
            return new RangeSample(0, 0);
        }

        _reads = 0;
        _seen = 0;
        _bytes = 0;
        var estimated = await EstimateAsync(range, depth: 0, cancellationToken).ConfigureAwait(false);
        var mean = _seen == 0 ? 0 : _bytes / (double)_seen;
        return new RangeSample(Math.Max(0, (long)Math.Round(estimated)), mean);
    }

    private long _seen;

    private long _bytes;

    private async Task<double> EstimateAsync(KeyRange range, int depth, CancellationToken cancellationToken)
    {
        var window = await WindowAsync(range, cancellationToken).ConfigureAwait(false);
        if (window.Count == 0 || window.First is null || window.Last is null)
        {
            return 0;
        }

        _seen += window.Count;
        _bytes += window.Bytes;
        if (window.Count < Window)
        {
            return window.Count;
        }

        var last = await OneAsync(range, forward: false, cancellationToken).ConfigureAwait(false);
        if (last is null || OrderPreservingEncoder.CompareUnsigned(window.First, last.Key) == 0)
        {
            return window.Count;
        }

        var frame = FrameOf(window.First, last.Key);
        var sliceSpan = Distance(window.First, last.Key, frame);
        var windowSpan = Distance(window.First, window.Last, frame);
        var ratio = windowSpan <= 0 || sliceSpan <= 0 ? 0 : sliceSpan / windowSpan;
        if (ratio >= 1 && ratio <= MaxRatio)
        {
            return window.Count * ratio;
        }

        if (depth >= MaxDepth || _reads >= 16_384)
        {
            return window.Count * Math.Min(Math.Max(ratio, 1), MaxRatio);
        }

        var buckets = await BucketsAsync(window.First, last.Key, cancellationToken).ConfigureAwait(false);
        if (buckets.Count <= 1)
        {
            return window.Count * Math.Min(Math.Max(ratio, 1), MaxRatio);
        }

        // A huge ratio means the integer span already covers the range. Scaling the
        // sampled buckets on top of that inflated site eq 1 from 1.09e6 to 4.9e6.
        // Scale only when the window is stuck in the first bucket (span 0).
        if (buckets.Overflow && ratio >= 1)
        {
            return window.Count * Math.Min(ratio, MaxRatio);
        }

        double sum = 0;
        foreach (var bucket in buckets.Ranges)
        {
            sum += await EstimateAsync(bucket, depth + 1, cancellationToken).ConfigureAwait(false);
        }

        if (!buckets.Overflow || buckets.Resume is null)
        {
            return sum;
        }

        var more = await CountBucketsAsync(buckets.Resume, last.Key, buckets.Origin, cancellationToken).ConfigureAwait(false);
        return sum * ((buckets.Count + more) / (double)buckets.Count);
    }

    private async Task<KeyValue?> OneAsync(KeyRange range, bool forward, CancellationToken cancellationToken)
    {
        await foreach (var row in _store.ScanAsync(range, forward, cancellationToken).ConfigureAwait(false))
        {
            _reads++;
            return row;
        }

        return null;
    }

    private async Task<WindowSample> WindowAsync(KeyRange range, CancellationToken cancellationToken)
    {
        byte[]? first = null;
        byte[]? last = null;
        var count = 0;
        long bytes = 0;
        await foreach (var row in _store.ScanAsync(range, forward: true, cancellationToken).ConfigureAwait(false))
        {
            first ??= row.Key;
            last = row.Key;
            bytes += row.Key.Length + row.Value.Length;
            count++;
            _reads++;
            if (count >= Window)
            {
                break;
            }
        }

        return new WindowSample(count, bytes, first, last);
    }

    /// <summary>
    /// One bucket per value of the first byte where <paramref name="first"/> and
    /// <paramref name="last"/> differ. A full walk of a high-cardinality byte is a scan,
    /// so the walk stops at <see cref="MaxBuckets"/> and reports overflow.
    /// </summary>
    private async Task<BucketSplit> BucketsAsync(byte[] first, byte[] last, CancellationToken cancellationToken)
    {
        var origin = 0;
        var shared = Math.Min(first.Length, last.Length);
        while (origin < shared && first[origin] == last[origin])
        {
            origin++;
        }

        var past = new byte[last.Length + 1];
        last.CopyTo(past, 0);
        var ranges = new List<KeyRange>();
        var cursor = first;
        var overflow = false;
        byte[]? resume = null;
        while (OrderPreservingEncoder.CompareUnsigned(cursor, past) < 0)
        {
            if (ranges.Count >= MaxBuckets)
            {
                overflow = true;
                resume = cursor;
                break;
            }

            var prefixLen = Math.Min(origin + 1, cursor.Length);
            var upper = KeySuccessor.Prefix(cursor.AsSpan(0, prefixLen));
            if (upper is null || OrderPreservingEncoder.CompareUnsigned(upper, past) > 0)
            {
                upper = past;
            }

            if (OrderPreservingEncoder.CompareUnsigned(cursor, upper) >= 0)
            {
                break;
            }

            ranges.Add(new KeyRange((byte[])cursor.Clone(), upper));
            var next = await OneAsync(new KeyRange(upper, past), forward: true, cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                break;
            }

            cursor = next.Key;
        }

        return new BucketSplit(ranges, overflow, resume, origin);
    }

    private async Task<int> CountBucketsAsync(byte[] cursor, byte[] last, int origin, CancellationToken cancellationToken)
    {
        var past = new byte[last.Length + 1];
        last.CopyTo(past, 0);
        var count = 0;
        while (OrderPreservingEncoder.CompareUnsigned(cursor, past) < 0 && count < 512)
        {
            count++;
            var prefixLen = Math.Min(origin + 1, cursor.Length);
            var upper = KeySuccessor.Prefix(cursor.AsSpan(0, prefixLen));
            if (upper is null || OrderPreservingEncoder.CompareUnsigned(upper, past) > 0)
            {
                break;
            }

            var next = await OneAsync(new KeyRange(upper, past), forward: true, cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                break;
            }

            cursor = next.Key;
        }

        return count;
    }

    private static Frame FrameOf(byte[] left, byte[] right)
    {
        var shared = Math.Min(left.Length, right.Length);
        var origin = 0;
        while (origin < shared && left[origin] == right[origin])
        {
            origin++;
        }

        var tail = Math.Max(left.Length, right.Length) - origin;
        var width = Math.Clamp(tail, 1, 8);
        return new Frame(origin, width);
    }

    private static double Distance(byte[] left, byte[] right, Frame frame)
    {
        var low = Suffix(left, frame);
        var high = Suffix(right, frame);
        return high >= low ? high - low : low - high;
    }

    private static ulong Suffix(byte[] key, Frame frame)
    {
        ulong value = 0;
        for (var step = 0; step < frame.Width; step++)
        {
            var index = frame.Origin + step;
            var part = index < key.Length ? key[index] : (byte)0;
            value = (value << 8) | part;
        }

        return value;
    }

    private readonly record struct Frame(int Origin, int Width);

    private readonly record struct WindowSample(int Count, long Bytes, byte[]? First, byte[]? Last);

    private readonly record struct BucketSplit(List<KeyRange> Ranges, bool Overflow, byte[]? Resume, int Origin)
    {
        public int Count => Ranges.Count;
    }
}

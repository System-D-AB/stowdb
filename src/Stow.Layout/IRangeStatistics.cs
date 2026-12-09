using System.Threading;
using System.Threading.Tasks;

namespace Stow.Layout;

/// <summary>
/// How many entries a key range holds, without scanning it. A property of the
/// store: planning can ask, and a wrong answer changes which plan is chosen,
/// never the rows.
/// <para>
/// An open range is refused by every method. Finding its end would be a scan.
/// </para>
/// </summary>
public interface IRangeStatistics
{
    /// <summary>The sampled estimate. It does not see the store's file sizes.</summary>
    [System.Obsolete(
        "211 H5.4: returns the SAMPLER, which inverts site_type_idx against " +
        "site_aId_categories_idx by 64x - the one comparison 212 exists to make. " +
        "Use EstimateEntriesAsync(KeyRange, double meanEntryBytes, CancellationToken), " +
        "which is the native estimate with a flagged sampler fallback below the file floor. " +
        "H5 decides whether this overload survives at all.")]
    ValueTask<long> EstimateEntriesAsync(KeyRange range, CancellationToken cancellationToken);

    /// <summary>
    /// File-size estimate converted by <paramref name="meanEntryBytes"/>.
    /// When the files report 0 bytes the range is below the store's resolution
    /// and the sample is used instead: 0 bytes is not an empty range (211 H5.1).
    /// The one-argument method stays the sampler, so a caller that wants the
    /// native number asks for this one.
    /// </summary>
    ValueTask<RangeCardinality> EstimateEntriesAsync(
        KeyRange range,
        double meanEntryBytes,
        CancellationToken cancellationToken);

    /// <summary>
    /// File bytes for a closed range, or null when this implementation has no
    /// file sizes. Zero is below the store's resolution (211 H5.3), not a
    /// promise that the range is empty.
    /// </summary>
    ulong? ApproximateBytes(KeyRange range);
}

/// <summary>
/// Cardinality of one key range. <see cref="Entries"/> may order two paths.
/// <see cref="MayOmit"/> does not become true: 211 H5.1. Zero entries is either
/// an empty span or a range the files cannot see, and those are one native value,
/// so dropping the path would change the answer.
/// <para>
/// 211 H5.3. The floor moves with the store. 118 entries measured 917 bytes on a
/// 1.6 MB index and 0 bytes on the corpus. <see cref="BelowResolution"/> is that
/// fact, not a property of how many entries the range holds.
/// </para>
/// </summary>
public readonly record struct RangeCardinality(long Entries, bool BelowResolution)
{
    public bool MayOmit => false;
}

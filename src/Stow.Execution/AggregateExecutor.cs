using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Planning;
using Stow.Layout;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;

namespace Stow.Execution;

/// <summary>One group as the walk found it. <see cref="Key"/> is null for the documents with no value (algebra § 7.3).</summary>
public sealed record AggregateRow(TypedValue? Key, long Count);

/// <summary>The executor's answer: groups in ascending key order (null first), or one value for min and max.</summary>
public sealed record AggregateAnswer(IReadOnlyList<AggregateRow> Groups, TypedValue? Value);

/// <summary>Which limit an aggregate crossed (V32, spec 230 R6). The caller refuses it by name.</summary>
public enum AggregateLimitKind
{
    Entries,
    Groups,
}

/// <summary>An aggregate stopped at a limit. Nothing it read is returned: an aggregate is exact or refused.</summary>
public sealed class AggregateLimitExceededException : Exception
{
    public AggregateLimitExceededException(AggregateLimitKind kind, long limit)
        : base($"The aggregate crossed its limit of {limit} {(kind == AggregateLimitKind.Entries ? "index entries" : "groups")}.")
    {
        Kind = kind;
        Limit = limit;
    }

    public AggregateLimitKind Kind { get; }

    public long Limit { get; }
}

/// <summary>
/// Executes an <see cref="AggregatePlan"/> over one index store, which the caller takes from one snapshot (V47).
/// <list type="bullet">
/// <item><b>groupBy</b>: one forward walk of each range, keys only, never a document; a group ends where the field's
/// value changes. ≡ § 7.3: the entries of one key are adjacent, and each is one document (no array after the field,
/// 230 R5.2).</item>
/// <item><b>distinct</b>: one seek per key, past every entry that carries it.</item>
/// <item><b>min / max</b>: one seek to the first or last entry of the values region.</item>
/// </list>
/// Every SystemD.Crystal call completes inline: the async here is for composition and cancellation, and buys no threads.
/// </summary>
public static class AggregateExecutor
{
    public static async Task<AggregateAnswer> RunAsync(
        AggregatePlan plan,
        FieldSpec idSpec,
        IOrderedStore index,
        int maxGroups,
        long maxEntries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(index);
        return plan.Query.Op switch
        {
            AggregateOp.GroupBy => new AggregateAnswer(await GroupByAsync(plan, idSpec, index, maxGroups, maxEntries, cancellationToken).ConfigureAwait(false), null),
            AggregateOp.Distinct => new AggregateAnswer(await DistinctAsync(plan, idSpec, index, maxGroups, cancellationToken).ConfigureAwait(false), null),
            AggregateOp.Min => new AggregateAnswer([], await ExtremeAsync(plan, idSpec, index, least: true, cancellationToken).ConfigureAwait(false)),
            AggregateOp.Max => new AggregateAnswer([], await ExtremeAsync(plan, idSpec, index, least: false, cancellationToken).ConfigureAwait(false)),
            _ => throw new ArgumentOutOfRangeException(nameof(plan)),
        };
    }

    private static async Task<IReadOnlyList<AggregateRow>> GroupByAsync(
        AggregatePlan plan,
        FieldSpec idSpec,
        IOrderedStore index,
        int maxGroups,
        long maxEntries,
        CancellationToken cancellationToken)
    {
        var groups = new List<AggregateRow>();
        long entries = 0;
        TypedValue? current = null;
        var started = false;
        long count = 0;
        foreach (var range in plan.Ranges)
        {
            await foreach (var row in index.ScanAsync(range, forward: true, cancellationToken).ConfigureAwait(false))
            {
                if (++entries > maxEntries)
                {
                    throw new AggregateLimitExceededException(AggregateLimitKind.Entries, maxEntries);
                }

                var key = KeyOf(plan, idSpec, row);
                if (started && Equals(key, current))
                {
                    count++;
                    continue;
                }

                if (started)
                {
                    Add(groups, current, count, maxGroups);
                }

                started = true;
                current = key;
                count = 1;
            }
        }

        if (started)
        {
            Add(groups, current, count, maxGroups);
        }

        return InKeyOrder(plan, groups);
    }

    private static async Task<IReadOnlyList<AggregateRow>> DistinctAsync(
        AggregatePlan plan,
        FieldSpec idSpec,
        IOrderedStore index,
        int maxGroups,
        CancellationToken cancellationToken)
    {
        var keys = new List<AggregateRow>();
        var prefixSpec = plan.Index.Key.Take(plan.FieldPosition + 1).ToArray();
        foreach (var range in plan.Ranges)
        {
            var cursor = range.Lower;
            while (cursor is not null && (range.Upper is null || OrderPreservingEncoder.CompareUnsigned(cursor, range.Upper) < 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                KeyValue? first = null;
                await foreach (var row in index.ScanAsync(new KeyRange(cursor, range.Upper), forward: true, cancellationToken).ConfigureAwait(false))
                {
                    first = row;
                    break;
                }

                if (first is null)
                {
                    break;
                }

                var values = KeyValuesOf(plan, idSpec, first);
                var key = Normalise(values[plan.FieldPosition]);

                // Absent and null are two prefixes, one group (§ 7.3): they are adjacent, so merge them here.
                if (keys.Count == 0 || !Equals(keys[^1].Key, key))
                {
                    Add(keys, key, 0, maxGroups);
                }

                cursor = LayoutKeys.IndexPrefix(plan.Index.IndexId, prefixSpec, values.Take(plan.FieldPosition + 1).ToArray()).Upper;
            }
        }

        return InKeyOrder(plan, keys);
    }

    private static async Task<TypedValue?> ExtremeAsync(
        AggregatePlan plan,
        FieldSpec idSpec,
        IOrderedStore index,
        bool least,
        CancellationToken cancellationToken)
    {
        // Only real values: the markers of no-value sit outside the values region (§ 7.3: min and max ignore them).
        var ranges = AggregatePlanner.Intersect(plan.Ranges, [plan.ValuesRegion]).ToList();

        // Ascending bytes are ascending values; a descending component is complemented, so the order flips.
        var forward = least != plan.Descending;
        if (!forward)
        {
            ranges.Reverse();
        }

        foreach (var range in ranges)
        {
            await foreach (var row in index.ScanAsync(range, forward, cancellationToken).ConfigureAwait(false))
            {
                return KeyOf(plan, idSpec, row);
            }
        }

        return null;
    }

    private static void Add(List<AggregateRow> groups, TypedValue? key, long count, int maxGroups)
    {
        if (groups.Count >= maxGroups)
        {
            throw new AggregateLimitExceededException(AggregateLimitKind.Groups, maxGroups);
        }

        groups.Add(new AggregateRow(key, count));
    }

    /// <summary>A descending component is walked from its greatest value; the result is reported ascending, null first.</summary>
    private static IReadOnlyList<AggregateRow> InKeyOrder(AggregatePlan plan, List<AggregateRow> groups)
    {
        if (plan.Descending)
        {
            groups.Reverse();
        }

        return groups;
    }

    private static TypedValue? KeyOf(AggregatePlan plan, FieldSpec idSpec, KeyValue row) =>
        Normalise(KeyValuesOf(plan, idSpec, row)[plan.FieldPosition]);

    private static TypedValue[] KeyValuesOf(AggregatePlan plan, FieldSpec idSpec, KeyValue row) =>
        plan.Index.IsUnique
            ? LayoutKeys.ReadUniqueIndexKey(row.Key, plan.Index.Key, idSpec, row.Value).KeyValues
            : LayoutKeys.ReadIndexKey(row.Key, plan.Index.Key, idSpec).KeyValues;

    /// <summary>Absent, null and empty are one key: no value (algebra § 7.2).</summary>
    private static TypedValue? Normalise(TypedValue value) =>
        value is TypedValue.AbsentValue or TypedValue.NullValue or TypedValue.EmptyValue ? null : value;
}

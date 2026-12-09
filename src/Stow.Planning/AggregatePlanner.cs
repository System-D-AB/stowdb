using System;
using System.Collections.Generic;
using System.Linq;
using Stow.Algebra;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using SortDirection = Stow.Layout.Encoding.SortDirection;

namespace Stow.Planning;

/// <summary>What <see cref="AggregatePlanner.Build"/> returns: a plan, or a refusal by name.</summary>
public abstract record AggregateOutcome;

/// <summary>
/// γ over one index (spec 230 design § 5.1). <see cref="FieldPosition"/> is the aggregate field's place in the index
/// key; <see cref="Ranges"/> are disjoint, in byte order, inside the equality prefix; <see cref="ValuesRegion"/> is the
/// field's values inside that prefix, past the absent, null and empty markers.
/// </summary>
public sealed record AggregatePlan(
    AggregateQuery Query,
    IndexDefinition Index,
    int FieldPosition,
    IReadOnlyList<KeyRange> Ranges,
    KeyRange ValuesRegion,
    string Rule) : AggregateOutcome
{
    public bool Descending => Index.Key[FieldPosition].Direction == SortDirection.Descending;
}

/// <summary>
/// algebra.md § 7.4: <see cref="IllTyped"/> when a field is in no relation; otherwise there is no plan. Either way the
/// remedy names the index that would serve the aggregate.
/// </summary>
public sealed record AggregateRefusal(AggregateQuery Query, string Field, string Remedy, bool IllTyped) : AggregateOutcome;

/// <summary>
/// Plans algebra.md § 7 over the ordered layout. An aggregate is served by <b>one</b> index whose key holds the
/// aggregate field <c>f</c> after the fields an equality filter fixes, and nothing else: equal values are adjacent in
/// it, values are sorted, and every document has at least one entry in every index of its stow_box (§ 2), so the walk sees
/// exactly <c>S</c>. The four rules, first that fits:
/// <list type="bullet">
/// <item><b>A1</b> no filter; <c>f</c> leads.</item>
/// <item><b>A1′</b> predicates on <c>f</c> only; <c>f</c> leads; the walk is restricted to their ranges.</item>
/// <item><b>A2</b> <c>eq</c> on exactly the fields before <c>f</c> in a compound; the walk is that prefix.</item>
/// <item><b>A3</b> A2 plus predicates on <c>f</c>.</item>
/// </list>
/// </summary>
public static class AggregatePlanner
{
    public static AggregateOutcome Build(AggregateQuery query, CatalogSnapshot catalog)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(catalog);
        var ready = catalog.IndexesOf(query.Box).Where(i => i.State == IndexState.Ready && i.Key.Count > 0).ToList();

        // Ill-typed (§ 7.4): a field in no relation has no meaning.
        if (!ready.Any(i => i.Key.Any(k => k.Path == query.Field)))
        {
            return new AggregateRefusal(query, query.Field, $"Declare an index on '{query.Field}' to aggregate it.", IllTyped: true);
        }

        var leaves = new List<Predicate>();
        if (query.Where is not null && !Flatten(query.Where, leaves))
        {
            return NoPlan(query, OnlyEqualities(query.Field));
        }

        foreach (var path in leaves.Select(PathOf))
        {
            if (path is null || !ready.Any(i => i.Key.Any(k => k.Path == path)))
            {
                return new AggregateRefusal(query, path ?? query.Field, $"Declare an index on '{path}' to filter by it.", IllTyped: true);
            }
        }

        var onField = leaves.Where(p => PathOf(p) == query.Field).ToList();
        var others = leaves.Where(p => PathOf(p) != query.Field).ToList();
        var equalities = new Dictionary<string, AlgebraValue>(StringComparer.Ordinal);
        foreach (var other in others)
        {
            var value = other switch
            {
                Compare { Op: CompareOp.Eq } eq => eq.Value,
                ArrayContains { Value: { } element } => element,
                _ => null,
            };
            if (value is null || !equalities.TryAdd(PathOf(other)!, value))
            {
                return NoPlan(query, OnlyEqualities(query.Field));
            }
        }

        foreach (var index in ready.OrderBy(i => i.Key.Count))
        {
            var position = Position(index, query.Field);
            if (position != equalities.Count || !Serves(index, position, equalities.Keys))
            {
                continue;
            }

            if (!TryRanges(index, position, equalities, onField, out var ranges, out var values))
            {
                continue;
            }

            var rule = (position, onField.Count) switch
            {
                (0, 0) => "A1",
                (0, _) => "A1′",
                (_, 0) => "A2",
                _ => "A3",
            };
            return new AggregatePlan(query, index, position, ranges, values, rule);
        }

        if (onField.Count > 0 && ready.Any(i => i.Key.Any(k => k.Path == query.Field && k.IsArray)) && onField.Any(p => p is not Exists))
        {
            return NoPlan(query, $"'{query.Field}' is an array: a filter on its elements selects documents whose other elements are grouped too, which no range over '{query.Field}' answers. Filter on another field, or use exists.");
        }

        return NoPlan(query, equalities.Count == 0
            ? $"Declare an index that leads with '{query.Field}' (and holds no other array field) to aggregate it."
            : $"Declare an index on ({string.Join(", ", equalities.Keys.Append(query.Field))}) to aggregate '{query.Field}' filtered by {string.Join(", ", equalities.Keys)}.");
    }

    private static AggregateRefusal NoPlan(AggregateQuery query, string remedy) =>
        new(query, query.Field, remedy, IllTyped: false);

    private static string OnlyEqualities(string field) =>
        $"Aggregates are served by one index: filter with equality on the fields before '{field}' in it, and with any predicate on '{field}' itself.";

    /// <summary>A conjunction of leaves, or one leaf. Anything else (any, nesting, ids) has no single-index plan.</summary>
    private static bool Flatten(Predicate predicate, List<Predicate> leaves)
    {
        switch (predicate)
        {
            case Composition { Kind: CompositionKind.All } all:
                foreach (var operand in all.Operands)
                {
                    if (operand is Composition || !Flatten(operand, leaves))
                    {
                        return false;
                    }
                }

                return true;
            case Compare or InList or PrefixMatch or Exists or ArrayContains:
                leaves.Add(predicate);
                return true;
            default:
                return false;
        }
    }

    private static string? PathOf(Predicate predicate) => predicate switch
    {
        Compare c => c.Path,
        InList l => l.Path,
        PrefixMatch p => p.Path,
        Exists e => e.Path,
        ArrayContains a => a.Path,
        _ => null,
    };

    private static int Position(IndexDefinition index, string field)
    {
        for (var i = 0; i < index.Key.Count; i++)
        {
            if (index.Key[i].Path == field)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// The fields before <c>f</c> are exactly the equality fields, and no field after <c>f</c> is an array: an array
    /// after it would give one document several entries per key, and the counts would be wrong (230 R5.2).
    /// </summary>
    private static bool Serves(IndexDefinition index, int position, IEnumerable<string> equalityFields)
    {
        var before = new HashSet<string>(index.Key.Take(position).Select(k => k.Path!), StringComparer.Ordinal);
        if (!before.SetEquals(equalityFields))
        {
            return false;
        }

        for (var i = position + 1; i < index.Key.Count; i++)
        {
            if (index.Key[i].IsArray)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryRanges(
        IndexDefinition index,
        int position,
        IReadOnlyDictionary<string, AlgebraValue> equalities,
        IReadOnlyList<Predicate> onField,
        out IReadOnlyList<KeyRange> ranges,
        out KeyRange values)
    {
        ranges = [];
        values = null!;

        // ≡ σ(e₁ = v₁ ∧ … ∧ eₖ = vₖ): the encoded prefix. With no equalities it is the whole index.
        byte[] prefix;
        KeyRange whole;
        if (position == 0)
        {
            whole = LayoutKeys.IndexRange(index.IndexId);
            prefix = whole.Lower!;
        }
        else
        {
            var specs = new FieldSpec[position];
            var slots = new TypedValue[position];
            for (var i = 0; i < position; i++)
            {
                specs[i] = index.Key[i];
                if (!AlgebraPlanner.TryValue(index.Key[i], equalities[index.Key[i].Path!], out slots[i], out _))
                {
                    return false;
                }
            }

            whole = LayoutKeys.IndexPrefix(index.IndexId, specs, slots);
            prefix = whole.Lower!;
        }

        var field = index.Key[position];
        var descending = field.Direction == SortDirection.Descending;

        // The field's component starts with its marker (205): ascending Absent 0x00, Null or Empty 0x01, a value
        // 0x02; descending complements them (0xFF, 0xFE, 0xFD). ≡ the states of algebra § 2.
        values = descending
            ? new KeyRange(Append(prefix, 0xFD), Append(prefix, 0xFE))
            : new KeyRange(Append(prefix, 0x02), Append(prefix, 0x03));
        var present = descending
            ? new KeyRange(Append(prefix, 0xFD), Append(prefix, 0xFF))
            : new KeyRange(Append(prefix, 0x01), Append(prefix, 0x03));
        var absent = descending
            ? new KeyRange(Append(prefix, 0xFF), whole.Upper)
            : new KeyRange(Append(prefix, 0x00), Append(prefix, 0x01));

        IReadOnlyList<KeyRange> current = [whole];
        foreach (var predicate in onField)
        {
            if (!TryFieldRanges(index, position, prefix, field, values, present, absent, predicate, out var restriction))
            {
                return false;
            }

            current = Intersect(current, restriction);
        }

        ranges = current.OrderBy(r => r.Lower, ByteOrder.Instance).ToList();
        return true;
    }

    /// <summary>One predicate on the aggregate field, as ranges inside the prefix. Each is § 3's meaning of it.</summary>
    private static bool TryFieldRanges(
        IndexDefinition index,
        int position,
        byte[] prefix,
        FieldSpec field,
        KeyRange values,
        KeyRange present,
        KeyRange absent,
        Predicate predicate,
        out IReadOnlyList<KeyRange> ranges)
    {
        ranges = [];
        var descending = field.Direction == SortDirection.Descending;

        // An array's predicates select documents, but every element of a selected document is grouped (§ 7.3). A range
        // over the field's entries would keep only the matching elements: wrong groups, wrong min and max. Only
        // exists restricts whole documents (every document has its marker or its elements in one region), so it is
        // the only predicate on an array aggregate field that has a plan.
        if (field.IsArray && predicate is not Exists)
        {
            return false;
        }

        switch (predicate)
        {
            // ≡ § 3 exists: present = Null/Empty or values; not present = Absent.
            case Exists exists:
                ranges = [exists.Present ? present : absent];
                return true;

            // ≡ § 3 eq (and contains on an array): the point of one value.
            case Compare { Op: CompareOp.Eq } eq:
                return Point(prefix, field, eq.Value, out ranges);
            case ArrayContains { Value: { } element } when field.IsArray:
                return Point(prefix, field, element, out ranges);

            // ≡ § 3 in: one point per value.
            case InList list:
            {
                var points = new List<KeyRange>(list.Values.Count);
                foreach (var item in list.Values)
                {
                    if (!Point(prefix, field, item, out var point))
                    {
                        return false;
                    }

                    points.AddRange(point);
                }

                ranges = points;
                return true;
            }

            // ≡ § 3 gt/gte/lt/lte: bounded by the values region, so no-value never matches. A descending component is
            // complemented, so byte order is the reverse of value order.
            case Compare compare when !field.IsArray:
            {
                if (!Point(prefix, field, compare.Value, out var point))
                {
                    return false;
                }

                var eq = point[0];
                ranges = [(compare.Op, descending) switch
                {
                    (CompareOp.Gte, false) => new KeyRange(eq.Lower, values.Upper),
                    (CompareOp.Gt, false) => new KeyRange(eq.Upper, values.Upper),
                    (CompareOp.Lt, false) => new KeyRange(values.Lower, eq.Lower),
                    (CompareOp.Lte, false) => new KeyRange(values.Lower, eq.Upper),
                    (CompareOp.Gte, true) => new KeyRange(values.Lower, eq.Upper),
                    (CompareOp.Gt, true) => new KeyRange(values.Lower, eq.Lower),
                    (CompareOp.Lt, true) => new KeyRange(eq.Upper, values.Upper),
                    (CompareOp.Lte, true) => new KeyRange(eq.Lower, values.Upper),
                    _ => throw new ArgumentOutOfRangeException(nameof(predicate)),
                }];
                return true;
            }

            // ≡ § 3 prefix: the encoded string without its terminator, folded and cut like stored values.
            case PrefixMatch match when field.Type == FieldType.String && !field.IsArray:
            {
                var encoded = OrderPreservingEncoder.Encode([field], [new TypedValue.StringValue(match.Prefix)]);
                if (encoded.Length < 2 || encoded[^2] != 0x00 || encoded[^1] != 0x01)
                {
                    return false;
                }

                var lower = Concat(prefix, encoded.AsSpan(0, encoded.Length - 2));
                ranges = [new KeyRange(lower, KeySuccessor.Prefix(lower))];
                return true;
            }

            default:
                return false;
        }
    }

    private static bool Point(byte[] prefix, FieldSpec field, AlgebraValue value, out IReadOnlyList<KeyRange> ranges)
    {
        ranges = [];
        if (!AlgebraPlanner.TryValue(field, value, out var slot, out _))
        {
            return false;
        }

        var lower = Concat(prefix, OrderPreservingEncoder.Encode([field], [slot]));
        ranges = [new KeyRange(lower, KeySuccessor.Prefix(lower))];
        return true;
    }

    /// <summary>The pairwise intersection of two sets of half-open ranges; empty pieces are dropped.</summary>
    public static IReadOnlyList<KeyRange> Intersect(IReadOnlyList<KeyRange> left, IReadOnlyList<KeyRange> right)
    {
        var result = new List<KeyRange>();
        foreach (var a in left)
        {
            foreach (var b in right)
            {
                var lower = Max(a.Lower, b.Lower);
                var upper = MinUpper(a.Upper, b.Upper);
                if (upper is null || lower is null || OrderPreservingEncoder.CompareUnsigned(lower, upper) < 0)
                {
                    result.Add(new KeyRange(lower, upper));
                }
            }
        }

        return result;
    }

    private static byte[]? Max(byte[]? a, byte[]? b) =>
        a is null ? b : b is null ? a : OrderPreservingEncoder.CompareUnsigned(a, b) >= 0 ? a : b;

    private static byte[]? MinUpper(byte[]? a, byte[]? b) =>
        a is null ? b : b is null ? a : OrderPreservingEncoder.CompareUnsigned(a, b) <= 0 ? a : b;

    private static byte[] Append(byte[] prefix, byte marker)
    {
        var key = new byte[prefix.Length + 1];
        prefix.CopyTo(key, 0);
        key[^1] = marker;
        return key;
    }

    private static byte[] Concat(byte[] prefix, ReadOnlySpan<byte> tail)
    {
        var key = new byte[prefix.Length + tail.Length];
        prefix.CopyTo(key, 0);
        tail.CopyTo(key.AsSpan(prefix.Length));
        return key;
    }

    /// <summary>Unsigned byte order, null (open) first.</summary>
    private sealed class ByteOrder : IComparer<byte[]?>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y) =>
            x is null ? (y is null ? 0 : -1) : y is null ? 1 : OrderPreservingEncoder.CompareUnsigned(x, y);
    }
}

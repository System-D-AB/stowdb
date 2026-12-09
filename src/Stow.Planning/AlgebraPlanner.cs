using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Stow.Algebra;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;

namespace Stow.Planning;

/// <summary>
/// StowDB's query planner (V51, V58): alias resolution, then one rule per V42 operator, each written beside its
/// equivalence to algebra.md § 3. A query it cannot plan is refused by name, never answered differently.
/// </summary>
public static class AlgebraPlanner
{
    internal static readonly AsyncLocal<IRangeStatistics?> RangeStatistics = new();

    internal static readonly AsyncLocal<List<string>?> ChoiceNotes = new();

    public static PlanOutcome Build(AlgebraQuery query, CatalogSnapshot catalog) =>
        Build(query, catalog, statistics: null);

    public static PlanOutcome Build(AlgebraQuery query, CatalogSnapshot catalog, IRangeStatistics? statistics)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(catalog);

        var active = statistics ?? RangeStatistics.Value;
        var notes = ChoiceNotes.Value ?? [];
        var previousStats = RangeStatistics.Value;
        var previousNotes = ChoiceNotes.Value;
        RangeStatistics.Value = active;
        ChoiceNotes.Value = notes;
        try
        {
        if (!catalog.TryBox(query.Box, out var found) || found is null)
        {
            return Refuse(query, $"box '{query.Box}' does not exist");
        }

        var box = found;

        var unsupported = Unsupported(query.Where);
        if (unsupported != null)
        {
            return Refuse(query, unsupported);
        }

        var fanout = Fanout(query.Where);
        if (fanout > SurfaceCapabilities.MaxPredicateFanout)
        {
            return Refuse(
                query,
                $"predicate fan-out is {fanout} and {SurfaceCapabilities.Published}; narrow the predicate");
        }

        PlanNode root;
        if (query.Where is null)
        {
            root = new BoxNode(box.Name);
        }
        else if (!TryCompile(query.Where, catalog, box, out root, out var refusal))
        {
            return Refuse(query, refusal);
        }

        // τ, then σ on position (algebra.md § 3, 229 R12.6). `after` names a position in the query's
        // own total order, so it applies after the sort: by id in id order, by (sort key, id) under a field
        // sort. It used to apply first and be refused with any sort but id ascending, because an id alone is
        // not a position under a field sort; the token now carries the sort key.
        if (query.Sort is { } sort && !SortIsFree(root, sort))
        {
            root = new SortNode(root, sort.Path, sort.Direction);
        }

        if (query.After is { Length: > 0 } token)
        {
            root = new AfterNode(root, token);
        }

        if (query.Take > 0)
        {
            root = new TakeNode(root, query.Take);
        }

        if (query.Select is { Count: > 0 })
        {
            root = new ProjectNode(root, Covered(root, query.Select, catalog, box.Name));
        }

        if (active is not null && query.After is not { Length: > 0 })
        {
            root = AccessChoice.PreferSmallerDrive(root, active, notes);
        }

        return new PlannedQuery(query, root, catalog.Version, PlanText.Explain(root, active is not null, notes));
        }
        finally
        {
            RangeStatistics.Value = previousStats;
            ChoiceNotes.Value = previousNotes;
        }
    }

    /// <summary>
    /// The access path for one predicate: the range math 210 proved, in one place.
    /// </summary>
    public static bool TryAccess(
        Predicate predicate,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal) =>
        TryCompile(predicate, catalog, box, out node, out refusal);

    /// <summary>
    /// 217 D4. A test sets this so <see cref="YieldsDocumentIdOrder"/> lies.
    /// Planning leaves it unset. <see cref="AsyncLocal{T}"/> keeps the lie on
    /// the calling execution context.
    /// </summary>
    internal static readonly AsyncLocal<Func<PlanNode, bool>?> OrderClaimOverride = new();

    /// <summary>
    /// Document-id order. The same fact as <see cref="SortIsFree"/> for
    /// <c>id ASC</c>, and the same fact as <see cref="SigmaNode.Ordered"/>:
    /// entries are ordered by (value, id), so only a range that pins every key
    /// field — plus a stow_box scan and a semi-join, which are id-ordered within
    /// their seek — may declare that collation.
    /// </summary>
    public static bool YieldsDocumentIdOrder(PlanNode root) =>
        OrderClaimOverride.Value is { } lie ? lie(root) : DocumentIdOrder(root);

    private static bool DocumentIdOrder(PlanNode root) =>
        PlanText.Core(root) switch
        {
            BoxNode => true,
            SigmaNode sigma => sigma.Ordered,
            SemiJoinNode => true,
            _ => false,
        };

    /// <summary>Whether a projection is answered by the access path's declared fields.</summary>
    public static bool SelectionIsCovered(
        PlanNode root,
        IReadOnlyList<string> select,
        CatalogSnapshot catalog,
        string box) =>
        Covered(root, select, catalog, box);

    private static RefusedQuery Refuse(AlgebraQuery query, string message) => new(query, message);

    private static string? Unsupported(Predicate? predicate)
    {
        switch (predicate)
        {
            case null:
                return null;
            case Negation:
                return "operator 'not' is not supported";
            case Aggregation aggregation:
                return $"operator '{aggregation.Operator}' is not supported";
            case Composition composition:
                foreach (var child in composition.Operands)
                {
                    var inner = Unsupported(child);
                    if (inner != null)
                    {
                        return inner;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Counts <b>semi-join branches</b>, across nesting.
    /// <para>
    /// Two corrections live in this one method. Taking the maximum of a single level let
    /// nesting walk past the cap — <c>all[ any[32], any[32] ]</c> reported 32 while producing
    /// 64 semi-joins, about 1,7 s against V32's 50 ms. Counting <i>every</i> leaf instead was
    /// too blunt in the other direction: 213 measured it refusing
    /// <c>all[ site eq 1, any[contains x32] ]</c> at 33 leaves, a query StowDB accepts, which
    /// narrowed the surface against a published contract.
    /// </para>
    /// <para>
    /// <b>The cap protects against what the 852 ms was made of: 32 semi-joins at ~26 ms each.</b>
    /// A scalar equality leaf is one seek and is not what it is for.
    /// </para>
    /// </summary>
    private static int Fanout(Predicate? predicate) => predicate switch
    {
        null => 0,
        Composition composition => Leaves(composition),
        ArrayContains => 1,
        Exists => 1,
        _ => 0,
    };

    private static int Leaves(Composition composition)
    {
        var total = 0;
        foreach (var child in composition.Operands)
        {
            total += Fanout(child);
        }

        return total;
    }

    private static bool TryCompile(
        Predicate predicate,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal)
    {
        switch (predicate)
        {
            case Compare compare:
                return TryCompare(compare, catalog, box, out node, out refusal);
            case InList list:
                return TryIn(list, catalog, box, out node, out refusal);
            case PrefixMatch prefix:
                return TryPrefix(prefix, catalog, box, out node, out refusal);
            case Exists exists:
                return TryExists(exists, catalog, box, out node, out refusal);
            case ArrayContains contains:
                return TryContains(contains, catalog, box, out node, out refusal);
            case IdList ids:
                return TryIds(ids, box, out node, out refusal);
            case Composition composition:
                return TryComposition(composition, catalog, box, out node, out refusal);
            default:
                node = new BoxNode(box.Name);
                refusal = "operator is outside the algebra";
                return false;
        }
    }

    // ≡ algebra § 3 all/any: ⋈_id of the operands' relations (∧ intersect, ∨ union), the one join the algebra has (algebra § 3).
    private static bool TryComposition(
        Composition composition,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal)
    {
        var operands = composition.Operands;
        var consumed = new bool[operands.Count];
        var children = new List<PlanNode>(operands.Count);

        // A compound index answers a run of leading equalities in ONE access path.
        // Without this every builder took index.Key[0] only, so a declared
        // (site, c_type, a_id) could answer `site` and nothing else — the production query
        // shape, one σ, degraded to three scans intersected or was
        // refused outright when only the compound index existed.
        if (composition.Kind == CompositionKind.All
            && TryCompound(operands, consumed, catalog, box, out var compound))
        {
            children.Add(compound);
        }

        for (var i = 0; i < operands.Count; i++)
        {
            if (consumed[i])
            {
                continue;
            }

            if (!TryCompile(operands[i], catalog, box, out var compiled, out refusal))
            {
                node = new BoxNode(box.Name);
                return false;
            }

            children.Add(compiled);
        }

        node = children.Count == 1
            ? children[0]
            : composition.Kind == CompositionKind.All
                ? new IntersectNode(children)
                : new UnionNode(children);
        refusal = "";
        return true;
    }

    /// <summary>
    /// Matches the longest run of leading equality predicates against one compound index,
    /// optionally extended by an <c>in</c> on the next component.
    /// <para>
    /// That extension is what turns <c>site ∧ c_type ∧ a_id in […]</c> into <i>n</i> seeks
    /// on a three-field prefix instead of three separate access paths — and it keeps
    /// V42's rule that <c>in</c> is <b>one σ</b>, not <i>n</i> joins.
    /// </para>
    /// <para>
    /// Worth taking only at two components or more; at one it is what the per-predicate
    /// builders already do. An equal-length tie stays declaration order. 212 ranks
    /// competing single-field indexes by file bytes; a longer prefix still wins, which
    /// is why <c>site ∧ c_type ∧ a_id in</c> stays on the scalar compound.
    /// </para>
    /// </summary>
    // ≡ σ(k₁ = v₁ ∧ … ∧ kₙ = vₙ [∧ kₙ₊₁ op b]) over one compound I_x: the conjunction of the operands it consumes.
    private static bool TryCompound(
        IReadOnlyList<Predicate> operands,
        bool[] consumed,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node)
    {
        IndexDefinition? best = null;
        List<int>? bestEquals = null;
        var bestIn = -1;
        List<int>? bestRange = null;
        var bestScore = 1;

        // 229 G4: an array component is matched by `contains` (or `eq`, which means contains on an array,
        // algebra § 3) like any equality; one element value pins it to a point, so the run continues past it.
        foreach (var index in catalog.IndexesOf(box.Name))
        {
            if (index.State != IndexState.Ready || index.Key.Count < 2)
            {
                continue;
            }

            var equals = new List<int>();
            for (var position = 0; position < index.Key.Count; position++)
            {
                var match = Find(operands, consumed, equals, index.Key[position].Path, wantIn: false);
                if (match < 0)
                {
                    break;
                }

                equals.Add(match);
            }

            var inAt = equals.Count < index.Key.Count
                ? Find(operands, consumed, equals, index.Key[equals.Count].Path, wantIn: true)
                : -1;

            // 229 G5: equality on the leading components, then a range (one or two bounds) on the next.
            var range = inAt < 0 && equals.Count < index.Key.Count && !index.Key[equals.Count].IsArray
                ? FindRange(operands, consumed, equals, index.Key[equals.Count].Path)
                : new List<int>();

            var score = equals.Count + (inAt >= 0 || range.Count > 0 ? 1 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = index;
                bestEquals = equals;
                bestIn = inAt;
                bestRange = range;
            }
        }

        if (best is null || bestEquals is null)
        {
            node = null!;
            return false;
        }

        var specs = new List<FieldSpec>(bestEquals.Count + 1);
        var values = new List<TypedValue>(bestEquals.Count + 1);
        for (var position = 0; position < bestEquals.Count; position++)
        {
            var probe = operands[bestEquals[position]] switch
            {
                Compare compare => compare.Value,
                ArrayContains contains => contains.Value!,
                _ => throw new InvalidOperationException("Only equalities enter a compound prefix."),
            };
            if (!TryValue(best.Key[position], probe, out var value, out _))
            {
                node = null!;
                return false;
            }

            specs.Add(best.Key[position]);
            values.Add(value);
        }

        if (bestIn >= 0)
        {
            var list = (InList)operands[bestIn];
            var tail = best.Key[bestEquals.Count];
            var points = new List<KeyRange>(list.Values.Count);
            foreach (var item in list.Values)
            {
                if (!TryValue(tail, item, out var value, out _))
                {
                    node = null!;
                    return false;
                }

                var pointSpecs = new List<FieldSpec>(specs) { tail };
                var pointValues = new List<TypedValue>(values) { value };
                points.Add(LayoutKeys.IndexPrefix(best.IndexId, pointSpecs, pointValues));
            }

            node = new InNode(best.Name, best.IndexId, points, Ordered: bestEquals.Count + 1 == best.Key.Count);
        }
        else if (bestRange is { Count: > 0 })
        {
            // ≡ σ(prefix = values ∧ tail op bound …) over one compound relation: one bounded scan.
            if (!TryTailRange(best, specs, values, bestRange.Select(i => (Compare)operands[i]).ToList(), out var bounded))
            {
                node = null!;
                return false;
            }

            node = new SigmaNode(best.Name, best.IndexId, "eq+range", bounded, Ordered: false);
        }
        else
        {
            node = new SigmaNode(
                best.Name,
                best.IndexId,
                "eq",
                LayoutKeys.IndexPrefix(best.IndexId, specs, values),
                Ordered: bestEquals.Count == best.Key.Count);
        }

        foreach (var index in bestEquals)
        {
            consumed[index] = true;
        }

        if (bestIn >= 0)
        {
            consumed[bestIn] = true;
        }

        foreach (var index in bestRange ?? [])
        {
            consumed[index] = true;
        }

        return true;
    }

    /// <summary>The range operands (at most one lower and one upper bound) on <paramref name="path"/>.</summary>
    private static List<int> FindRange(IReadOnlyList<Predicate> operands, bool[] consumed, List<int> taken, string? path)
    {
        var found = new List<int>();
        bool lower = false, upper = false;
        for (var i = 0; i < operands.Count; i++)
        {
            if (consumed[i] || taken.Contains(i) || operands[i] is not Compare compare
                || !string.Equals(compare.Path, path, StringComparison.Ordinal))
            {
                continue;
            }

            if (compare.Op is CompareOp.Gt or CompareOp.Gte && !lower)
            {
                lower = true;
                found.Add(i);
            }
            else if (compare.Op is CompareOp.Lt or CompareOp.Lte && !upper)
            {
                upper = true;
                found.Add(i);
            }
        }

        return found;
    }

    /// <summary>
    /// The key range of a compound prefix followed by range bounds on its next component. The bounds are the
    /// single-field rule of <see cref="TryCompare"/>, applied inside the prefix: they start from the tail's
    /// VALUES region (never its null or absent markers, algebra § 3) and each bound narrows it. A descending tail is
    /// stored complemented, so its comparisons flip.
    /// </summary>
    private static bool TryTailRange(
        IndexDefinition index,
        List<FieldSpec> specs,
        List<TypedValue> values,
        List<Compare> bounds,
        out KeyRange range)
    {
        var tail = index.Key[specs.Count];
        var prefix = LayoutKeys.IndexPrefix(index.IndexId, specs, values);
        var descending = tail.Direction == Stow.Layout.Encoding.SortDirection.Descending;
        var lower = Marker(prefix.Lower!, descending ? (byte)0xFD : (byte)0x02);
        var upper = descending ? Marker(prefix.Lower!, 0xFE) : prefix.Upper!;
        foreach (var bound in bounds)
        {
            if (!TryValue(tail, bound.Value, out var value, out _))
            {
                range = null!;
                return false;
            }

            var point = LayoutKeys.IndexPrefix(index.IndexId, [.. specs, tail], [.. values, value]);
            var (from, to) = (bound.Op, descending) switch
            {
                (CompareOp.Gte, false) => (point.Lower, (byte[]?)null),
                (CompareOp.Gt, false) => (point.Upper, null),
                (CompareOp.Lt, false) => (null, point.Lower),
                (CompareOp.Lte, false) => (null, point.Upper),
                (CompareOp.Gte, true) => (null, point.Upper),
                (CompareOp.Gt, true) => (null, point.Lower),
                (CompareOp.Lt, true) => (point.Upper, null),
                (CompareOp.Lte, true) => (point.Lower, null),
                _ => (null, null),
            };
            if (from != null && OrderPreservingEncoder.CompareUnsigned(from, lower) > 0)
            {
                lower = from;
            }

            if (to != null && OrderPreservingEncoder.CompareUnsigned(to, upper) < 0)
            {
                upper = to;
            }
        }

        range = new KeyRange(lower, upper);
        return true;
    }

    private static int Find(
        IReadOnlyList<Predicate> operands,
        bool[] consumed,
        List<int> taken,
        string? path,
        bool wantIn)
    {
        for (var i = 0; i < operands.Count; i++)
        {
            if (consumed[i] || taken.Contains(i))
            {
                continue;
            }

            var matches = wantIn
                ? operands[i] is InList list && string.Equals(list.Path, path, StringComparison.Ordinal)
                : (operands[i] is Compare { Op: CompareOp.Eq } compare
                   && string.Equals(compare.Path, path, StringComparison.Ordinal))
                  || (operands[i] is ArrayContains { Value: not null } contains
                   && string.Equals(contains.Path, path, StringComparison.Ordinal));
            if (matches)
            {
                return i;
            }
        }

        return -1;
    }

    // ≡ algebra § 3 eq/gt/gte/lt/lte: σ(f op v) over I_x, bounded by the VALUES region, so Absent and Null never match.
    private static bool TryCompare(
        Compare compare,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal)
    {
        if (!TryIndex(catalog, box.Name, compare.Path, array: null, compare.Value, out var index, out refusal))
        {
            node = new BoxNode(box.Name);
            return false;
        }

        if (!TryValue(index.Key[0], compare.Value, out var value, out refusal))
        {
            node = new BoxNode(box.Name);
            return false;
        }

        var eq = LayoutKeys.IndexPrefix(index.IndexId, new[] { index.Key[0] }, new[] { value });
        var present = Regions(index).Values;
        var descending = index.Key[0].Direction == Stow.Layout.Encoding.SortDirection.Descending;

        // Bounded by the PRESENT region, not by the index space. The space starts at the
        // absent/null markers, so an earlier `[space.Lower, …)` made `lt` and `lte` return
        // documents whose field was null or absent — wrong rows, and nothing thrown.
        //
        // A descending component is stored byte-complemented (205 C7), so byte order is the
        // reverse of logical order and the comparison flips with it.
        var range = (compare.Op, descending) switch
        {
            (CompareOp.Eq, _) => eq,
            (CompareOp.Gte, false) => new KeyRange(eq.Lower, present.Upper),
            (CompareOp.Gt, false) => new KeyRange(eq.Upper, present.Upper),
            (CompareOp.Lt, false) => new KeyRange(present.Lower, eq.Lower),
            (CompareOp.Lte, false) => new KeyRange(present.Lower, eq.Upper),
            (CompareOp.Gte, true) => new KeyRange(present.Lower, eq.Upper),
            (CompareOp.Gt, true) => new KeyRange(present.Lower, eq.Lower),
            (CompareOp.Lt, true) => new KeyRange(eq.Upper, present.Upper),
            (CompareOp.Lte, true) => new KeyRange(eq.Lower, present.Upper),
            _ => throw new ArgumentOutOfRangeException(nameof(compare)),
        };
        node = new SigmaNode(index.Name, index.IndexId, compare.Op.ToString().ToLowerInvariant(), range,
            Ordered: compare.Op == CompareOp.Eq && index.Key.Count == 1);
        return true;
    }

    // ≡ algebra § 3 in: ⋁ᵢ σ(f = vᵢ), one point range per value over the same I_x.
    private static bool TryIn(
        InList list,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal)
    {
        if (!TryIndex(catalog, box.Name, list.Path, array: null, list.Values.Count == 0 ? null : list.Values[0], out var index, out refusal))
        {
            node = new BoxNode(box.Name);
            return false;
        }

        var points = new List<KeyRange>(list.Values.Count);
        foreach (var item in list.Values)
        {
            if (!TryValue(index.Key[0], item, out var value, out refusal))
            {
                node = new BoxNode(box.Name);
                return false;
            }

            points.Add(LayoutKeys.IndexPrefix(index.IndexId, new[] { index.Key[0] }, new[] { value }));
        }

        node = new InNode(index.Name, index.IndexId, points, Ordered: index.Key.Count == 1);
        refusal = "";
        return true;
    }

    // ≡ algebra § 3 prefix: σ(f starts with s), the encoded prefix of s without its terminator (folded and cut like stored values).
    private static bool TryPrefix(
        PrefixMatch prefix,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal)
    {
        if (!TryIndex(catalog, box.Name, prefix.Path, out var index, out refusal))
        {
            node = new BoxNode(box.Name);
            return false;
        }

        if (index.Key[0].Type != FieldType.String)
        {
            node = new BoxNode(box.Name);
            refusal = $"prefix answers strings; '{prefix.Path}' is {index.Key[0].Type}";
            return false;
        }

        var encoded = OrderPreservingEncoder.Encode(
            new[] { index.Key[0] },
            new TypedValue[] { new TypedValue.StringValue(prefix.Prefix) });
        if (encoded.Length < 2 || encoded[^2] != 0x00 || encoded[^1] != 0x01)
        {
            node = new BoxNode(box.Name);
            refusal = $"prefix '{prefix.Prefix}' cannot be bounded";
            return false;
        }

        var range = LayoutKeys.IndexEncodedPrefix(index.IndexId, encoded[..^2]);
        node = new SigmaNode(index.Name, index.IndexId, "prefix", range, Ordered: false);
        refusal = "";
        return true;
    }

    // ≡ algebra § 3 exists: σ(state ≠ Absent) / σ(state = Absent); arrays as a semi-join / anti-join over the non-absent region.
    private static bool TryExists(
        Exists exists,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal)
    {
        if (!TryIndex(catalog, box.Name, exists.Path, out var index, out refusal))
        {
            node = new BoxNode(box.Name);
            return false;
        }

        if (index.Key[0].IsArray)
        {
            // algebra § 3, V40: an array exists when it is [] or holds values; exists false is Absent only.
            // Every document has an entry in every index (218 R1.7), and a document without the
            // array has an Absent marker entry, so the whole index range is NOT the set of present
            // documents. Present = the non-absent region of the leading field. ≡ σ(state ≠ Absent).
            // exists false stays an anti-join over that region, which is also right for stores whose
            // documents without the array have no entry at all.
            var present = PresentArrayRegion(index);
            node = exists.Present
                ? new SemiJoinNode(index.Name, index.IndexId, present, CrossesValues: true)
                : new AntiJoinNode(index.Name, index.IndexId, present);
            refusal = "";
            return true;
        }

        var regions = Regions(index);
        var range = exists.Present ? regions.Present : regions.NonPresent;
        node = new ExistsRangeNode(index.Name, index.IndexId, range, exists.Present);
        refusal = "";
        return true;
    }

    // ≡ algebra § 3 contains: D ⋉ σ(element = v)(I_x), the point range of one element value.
    private static bool TryContains(
        ArrayContains contains,
        CatalogSnapshot catalog,
        BoxDefinition box,
        out PlanNode node,
        out string refusal)
    {
        if (contains.Value is null)
        {
            node = new BoxNode(box.Name);
            refusal = $"no ready index answers '{contains.Path}'; declare an array index on it";
            return false;
        }

        if (!TryIndex(catalog, box.Name, contains.Path, array: true, contains.Value, out var index, out refusal))
        {
            node = new BoxNode(box.Name);
            return false;
        }

        if (!TryValue(index.Key[0], contains.Value, out var value, out refusal))
        {
            node = new BoxNode(box.Name);
            return false;
        }

        var seek = LayoutKeys.IndexPrefix(index.IndexId, new[] { index.Key[0] }, new[] { value });
        node = new SemiJoinNode(index.Name, index.IndexId, seek);
        refusal = "";
        return true;
    }

    // ≡ algebra § 3 ids: σ(id ∈ {…}) over D_b; the executor returns each document once, in id order.
    private static bool TryIds(IdList ids, BoxDefinition box, out PlanNode node, out string refusal)
    {
        if (ids.Values.Count == 0)
        {
            node = new BoxNode(box.Name);
            refusal = "ids needs at least one id";
            return false;
        }

        node = new IdNode(box.Name, ids.Values);
        refusal = "";
        return true;
    }

    /// <summary>
    /// Where the present values of an index begin and end, in byte order.
    /// <para>
    /// 205 writes one marker byte per field — absent <c>0x00</c>, explicit null
    /// <c>0x01</c>, present <c>0x02</c> — and complements the whole field when the
    /// component is declared descending, so the markers become <c>0xFF</c>, <c>0xFE</c>
    /// and <c>0xFD</c> and their order reverses with them.
    /// </para>
    /// <para>
    /// The region is bounded by the <b>marker byte alone</b>, never by a sample value. An
    /// earlier version took the lower bound to be the encoding of <c>0</c> (or <c>""</c>),
    /// which on every sign-flipped type — <c>Int</c>, <c>Long</c>, <c>Double</c>,
    /// <c>Decimal</c>, <c>DateTime</c> — starts the region in the middle of it. `exists:
    /// true` then missed every negative value and `exists: false` returned documents that
    /// did have the field. Both failed silently.
    /// </para>
    /// </summary>
    private static MarkerRegions Regions(IndexDefinition index)
    {
        var space = LayoutKeys.IndexRange(index.IndexId);
        var prefix = space.Lower ?? throw new NotEncodableException("Index space has no lower bound.");
        var upper = space.Upper ?? throw new NotEncodableException("Index space has no upper bound.");

        // algebra.md § 3: present = in the document (a value or an explicit null); only Absent is not.
        // Ascending markers: Absent 0x00, Null 0x01, value 0x02. Descending complements them: value 0xFD,
        // Null 0xFE, Absent 0xFF. ≡ σ(state ≠ Absent) and σ(state = Absent).
        if (index.Key[0].Direction == Stow.Layout.Encoding.SortDirection.Descending)
        {
            var absent = Marker(prefix, 0xFF);
            return new MarkerRegions(
                new KeyRange(Marker(prefix, 0xFD), absent),
                new KeyRange(absent, upper),
                new KeyRange(Marker(prefix, 0xFD), Marker(prefix, 0xFE)));
        }

        var presentAsc = Marker(prefix, 0x01);
        return new MarkerRegions(
            new KeyRange(presentAsc, upper),
            new KeyRange(prefix, presentAsc),
            new KeyRange(Marker(prefix, 0x02), upper));
    }

    private static byte[] Marker(byte[] prefix, byte marker)
    {
        var key = new byte[prefix.Length + 1];
        prefix.CopyTo(key, 0);
        key[^1] = marker;
        return key;
    }

    /// <summary>
    /// The region of an array index whose leading field is Empty or holds values: everything but
    /// the Absent marker. Ascending, Absent is <c>0x00</c> and the region is <c>[0x01, end)</c>.
    /// Descending complements the markers, Absent becomes <c>0xFF</c>, and the region is
    /// <c>[0xFD, 0xFF)</c>.
    /// </summary>
    private static KeyRange PresentArrayRegion(IndexDefinition index)
    {
        var space = LayoutKeys.IndexRange(index.IndexId);
        var prefix = space.Lower ?? throw new NotEncodableException("Index space has no lower bound.");
        var upper = space.Upper ?? throw new NotEncodableException("Index space has no upper bound.");
        return index.Key[0].Direction == Stow.Layout.Encoding.SortDirection.Descending
            ? new KeyRange(Marker(prefix, 0xFD), Marker(prefix, 0xFF))
            : new KeyRange(Marker(prefix, 0x01), upper);
    }

    /// <summary>The present and non-present halves of one index, in byte order.</summary>
    /// <summary>
    /// <paramref name="Present"/> and <paramref name="NonPresent"/> are what <c>exists</c> reads (a value or an explicit
    /// null, versus absent). <paramref name="Values"/> is only the real values, which bound every range: a null is
    /// never less than anything (algebra § 3).
    /// </summary>
    private readonly record struct MarkerRegions(KeyRange Present, KeyRange NonPresent, KeyRange Values);

    private static bool TryIndex(
        CatalogSnapshot catalog,
        string box,
        string path,
        out IndexDefinition index,
        out string refusal) =>
        TryIndex(catalog, box, path, array: null, probe: null, out index, out refusal);

    private static bool TryIndex(
        CatalogSnapshot catalog,
        string box,
        string path,
        bool? array,
        AlgebraValue? probe,
        out IndexDefinition index,
        out string refusal)
    {
        IndexDefinition? building = null;
        IndexDefinition? failed = null;
        var ready = new List<IndexDefinition>();
        foreach (var candidate in catalog.IndexesOf(box))
        {
            if (candidate.Key.Count == 0 || !string.Equals(candidate.Key[0].Path, path, StringComparison.Ordinal))
            {
                continue;
            }

            if (array is { } wantArray && candidate.IsArray != wantArray)
            {
                continue;
            }

            if (candidate.State == IndexState.Ready)
            {
                ready.Add(candidate);
                continue;
            }

            if (candidate.State == IndexState.Failed)
            {
                failed = candidate;
            }
            else
            {
                building = candidate;
            }
        }

        if (ready.Count > 0)
        {
            index = ready.Count == 1 || probe is null || RangeStatistics.Value is null
                ? ready[0]
                : AccessChoice.Pick(ready, candidate => PrefixBytes(candidate, probe), ChoiceNotes.Value);
            refusal = "";
            return true;
        }

        index = null!;
        if (failed != null)
        {
            refusal = $"no ready index answers '{path}'; '{failed.Name}' failed: {failed.Failure}";
        }
        else if (building != null)
        {
            refusal = $"no ready index answers '{path}'; '{building.Name}' is building";
        }
        else if (array == true)
        {
            refusal = $"no ready index answers '{path}'; declare an array index on it";
        }
        else
        {
            refusal = $"no ready index answers '{path}'; declare one";
        }

        return false;
    }

    private static ulong? PrefixBytes(IndexDefinition index, AlgebraValue probe)
    {
        var statistics = RangeStatistics.Value;
        if (statistics is null || index.Key.Count == 0 || !TryValue(index.Key[0], probe, out var slot, out _))
        {
            return null;
        }

        var range = LayoutKeys.IndexPrefix(index.IndexId, new[] { index.Key[0] }, new[] { slot });
        return statistics.ApproximateBytes(range);
    }

    internal static bool TryValue(FieldSpec field, AlgebraValue value, out TypedValue slot, out string refusal)
    {
        slot = value switch
        {
            AlgebraValue.Bool b when field.Type == FieldType.Bool => new TypedValue.BoolValue(b.Value),
            AlgebraValue.Int i when field.Type == FieldType.Int => new TypedValue.IntValue(i.Value),
            AlgebraValue.Long l when field.Type == FieldType.Long => new TypedValue.LongValue(l.Value),
            AlgebraValue.Double d when field.Type == FieldType.Double => new TypedValue.DoubleValue(d.Value),
            AlgebraValue.Decimal m when field.Type == FieldType.Decimal => new TypedValue.DecimalValue(m.Value),
            AlgebraValue.String s when field.Type == FieldType.String => new TypedValue.StringValue(s.Value),
            AlgebraValue.Guid g when field.Type == FieldType.Guid => new TypedValue.GuidValue(g.Value),
            AlgebraValue.DateTime t when field.Type == FieldType.DateTime => new TypedValue.DateTimeValue(t.Value),
            _ => null!,
        };
        if (slot is null)
        {
            refusal = $"value for '{field.Path}' does not match the declared type";
            return false;
        }

        refusal = "";
        return true;
    }

    /// <summary>
    /// τ costs nothing when the access path already yields the order.
    /// <para>
    /// Index entries under one value are id-ordered, because the document id is the last
    /// component of every key (207). <b>ESR is a physical property of the layout, not a
    /// convention</b> — so a point path is already sorted by id and a sort node over it is
    /// pure waste. Only a path that lands on a single value qualifies: a range or a
    /// multi-point <c>in</c> orders by value first, and its ids interleave.
    /// </para>
    /// </summary>
    // ≡ τ(id) is the identity on a stream already in id order (a point path: ids are the last key component).
    private static bool SortIsFree(PlanNode root, SortKey sort)
    {
        if (sort.Path != "id" || sort.Direction != Algebra.SortDirection.Ascending)
        {
            return false;
        }

        return YieldsDocumentIdOrder(root);
    }

    private static bool Covered(PlanNode root, IReadOnlyList<string> select, CatalogSnapshot catalog, string box)
    {
        var alias = AliasOf(PlanText.Core(root));
        if (alias == null)
        {
            return false;
        }

        IndexDefinition? index = null;
        foreach (var candidate in catalog.IndexesOf(box))
        {
            if (string.Equals(candidate.Name, alias, StringComparison.Ordinal))
            {
                index = candidate;
                break;
            }
        }

        if (index == null)
        {
            return false;
        }

        foreach (var path in select)
        {
            if (!Declares(index, path))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Declares(IndexDefinition index, string path)
    {
        foreach (var field in index.Key)
        {
            if (string.Equals(field.Path, path, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (var field in index.Covered)
        {
            if (string.Equals(field.Path, path, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? AliasOf(PlanNode node) => node switch
    {
        SigmaNode sigma => sigma.Alias,
        InNode list => list.Alias,
        SemiJoinNode semi => semi.Alias,
        AntiJoinNode anti => anti.Alias,
        ExistsRangeNode exists => exists.Alias,
        _ => null,
    };
}

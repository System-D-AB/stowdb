using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Planning;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Writes;

namespace Stow.Execution;

/// <summary>
/// Walks a physical plan. Every operator is an <see cref="IAsyncEnumerable{T}"/> over its
/// input, so stopping the consumer stops the producer.
/// <para>
/// SystemD.Crystal's calls are synchronous native work through P/Invoke. They block and complete
/// inline. Async here buys composition, cancellation, and early termination. It buys no threads.
/// Never Task.WhenAll over store work expecting parallelism — measured: 32 "concurrent"
/// queries took exactly 32x one query, on one thread, and nothing threw. Parallelism comes from worker count (V31), not from await.
/// </para>
/// <para>
/// Plans are not cached. See <see cref="PlanCacheKey"/>.
/// </para>
/// </summary>
public sealed class QueryExecutor
{
    // B3 set this true: intersect listed its left side before yielding, take 10
    // counted Next across the whole side, and the flag was set back to false.
    private const bool DrainIntersectSide = false;

    public IAsyncEnumerable<ReadRow> Execute(
        PlannedQuery plan,
        CatalogSnapshot catalog,
        QueryStores stores,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(stores);
        cancellationToken.ThrowIfCancellationRequested();
        RefuseIfStale(plan.Root, catalog);
        var box = catalog.Box(plan.Query.Box);
        return WalkTop(plan.Root, plan.Query.Sort, box, catalog, stores, cancellationToken);
    }

    /// <summary>
    /// algebra.md § 3 at the top of a plan. Under <c>project</c>, <c>take</c>, <c>after</c> and
    /// <c>sort</c> sits the core; when the query asks for no field order its result is put in id order,
    /// because the definition's default order is id and <c>after</c> continues by id. A core that is
    /// already id-ordered streams; one that is not is ordered and de-duplicated once, here.
    /// </summary>
    private IAsyncEnumerable<ReadRow> WalkTop(
        PlanNode node,
        Algebra.SortKey? sort,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        CancellationToken cancellationToken) => node switch
    {
        ProjectNode project => Project(WalkTop(project.Input, sort, box, catalog, stores, cancellationToken), project.Covered, box, stores, cancellationToken),
        TakeNode take => Limit(WalkTop(take.Input, sort, box, catalog, stores, cancellationToken), take.Limit, cancellationToken),
        AfterNode after => After(WalkTop(after.Input, sort, box, catalog, stores, cancellationToken), after.Token, sort, box, catalog, stores, cancellationToken),
        SortNode sorted => Sort(Walk(sorted.Input, box, catalog, stores, cancellationToken), sorted, box, catalog, stores, cancellationToken),
        _ => Walk(node, box, catalog, stores, requireOrder: true, cancellationToken),
    };

    private static void RefuseIfStale(PlanNode node, CatalogSnapshot catalog)
    {
        switch (node)
        {
            case SigmaNode sigma:
                Resolve(catalog, sigma.Alias, sigma.IndexId);
                break;
            case InNode list:
                Resolve(catalog, list.Alias, list.IndexId);
                break;
            case SemiJoinNode semi:
                Resolve(catalog, semi.Alias, semi.IndexId);
                break;
            case AntiJoinNode anti:
                Resolve(catalog, anti.Alias, anti.IndexId);
                break;
            case ExistsRangeNode exists:
                Resolve(catalog, exists.Alias, exists.IndexId);
                break;
            case UnionNode union:
                foreach (var input in union.Inputs)
                {
                    RefuseIfStale(input, catalog);
                }

                break;
            case IntersectNode intersect:
                foreach (var input in intersect.Inputs)
                {
                    RefuseIfStale(input, catalog);
                }

                break;
            case SortNode sort:
                RefuseIfStale(sort.Input, catalog);
                break;
            case TakeNode take:
                RefuseIfStale(take.Input, catalog);
                break;
            case AfterNode after:
                RefuseIfStale(after.Input, catalog);
                break;
            case ProjectNode project:
                RefuseIfStale(project.Input, catalog);
                break;
        }
    }

    private static IndexDefinition Resolve(CatalogSnapshot catalog, string alias, int indexId)
    {
        catalog.RequireIndex(alias);
        var retained = catalog.RetainedIndex(indexId);
        if (retained == null)
        {
            throw new StalePlanException(
                $"index '{alias}' was dropped after this plan was built at catalog version {catalog.Version}; re-plan");
        }

        EncoderVersion.RequireMatch(alias, retained.EncoderVersion);
        return retained;
    }

    /// <summary>
    /// Every node passes through here, and a node whose rows are not id-ordered is ordered
    /// and de-duplicated before anything above it sees them. Doing it here rather than at
    /// each merge means a bare <c>exists</c> is de-duplicated too — 210 found it returning a
    /// document once per array element.
    /// </summary>
    private IAsyncEnumerable<ReadRow> Walk(
        PlanNode node,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        CancellationToken cancellationToken) =>
        Walk(node, box, catalog, stores, requireOrder: false, cancellationToken);

    /// <summary>
    /// <paramref name="requireOrder"/> is asked for by the <b>consumer</b>, and only a sorted
    /// merge asks. Ordering every node instead was correct and expensive: `site eq 1` resolves
    /// to a partially pinned prefix of a three-field index, so it is not id-ordered, and an
    /// unconditional sort buffered <b>996 414 rows per query</b> for an order nothing above it
    /// wanted. 213 found that, because it is a cost no correctness test can see.
    /// <para>
    /// Where the order is not needed, repeats still are removed — but only for a path that can
    /// actually produce one, which is an <b>array</b> index read across more than a single
    /// value. A scalar index writes one entry per document and cannot repeat an id.
    /// </para>
    /// </summary>
    private IAsyncEnumerable<ReadRow> Walk(
        PlanNode node,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        bool requireOrder,
        CancellationToken cancellationToken)
    {
        var stream = WalkNode(node, box, catalog, stores, cancellationToken);
        if (requireOrder && !IdOrdered(node))
        {
            return SortDistinct(stream, box, cancellationToken);
        }

        return MayRepeat(node, catalog) ? Distinct(stream, box, cancellationToken) : stream;
    }

    /// <summary>
    /// Whether one document can appear twice. Only an array index can do it, and only when the
    /// path crosses more than one value — <c>contains</c> is a point and cannot.
    /// </summary>
    private static bool MayRepeat(PlanNode node, CatalogSnapshot catalog) => node switch
    {
        SemiJoinNode semi => (semi.CrossesValues || SpansTheIndex(semi.Seek)) && IsArray(catalog, semi.Alias),
        ExistsRangeNode exists => IsArray(catalog, exists.Alias),
        SigmaNode sigma => !sigma.Ordered && IsArray(catalog, sigma.Alias),
        InNode list => !list.Ordered && IsArray(catalog, list.Alias),
        _ => false,
    };

    private static bool IsArray(CatalogSnapshot catalog, string alias)
    {
        foreach (var index in catalog.Indexes)
        {
            if (string.Equals(index.Name, alias, StringComparison.Ordinal))
            {
                return index.IsArray;
            }
        }

        return false;
    }

    /// <summary>
    /// Removes repeats without imposing an order: O(distinct ids) of memory and no sort, for
    /// the case where the consumer wants every document once and does not care when.
    /// </summary>
    private static async IAsyncEnumerable<ReadRow> Distinct(
        IAsyncEnumerable<ReadRow> source,
        BoxDefinition box,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var row in source.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seen.Add(Convert.ToHexString(OrderPreservingEncoder.Encode([box.IdSpec], [row.Id]))))
            {
                yield return row;
            }
        }
    }

    private IAsyncEnumerable<ReadRow> WalkNode(
        PlanNode node,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        CancellationToken cancellationToken) => node switch
    {
        TakeNode or AfterNode or ProjectNode or SortNode =>
            throw new InvalidOperationException($"'{node.Shape}' is only valid above the core of a plan."),
        IntersectNode intersect => intersect.DriveFromSmaller
            ? Drive(intersect, box, catalog, stores, cancellationToken)
            : Merge(intersect.Inputs, union: false, box, catalog, stores, cancellationToken),
        UnionNode union => Merge(union.Inputs, union: true, box, catalog, stores, cancellationToken),
        SigmaNode sigma => RangeScan(sigma.Alias, sigma.IndexId, [sigma.Range], dedupe: false, box, catalog, stores, cancellationToken),
        InNode list => RangeScan(list.Alias, list.IndexId, list.Points, dedupe: false, box, catalog, stores, cancellationToken),
        ExistsRangeNode exists => RangeScan(exists.Alias, exists.IndexId, [exists.Range], dedupe: false, box, catalog, stores, cancellationToken),
        SemiJoinNode semi => SemiJoin(semi, box, catalog, stores, cancellationToken),
        AntiJoinNode anti => AntiJoin(anti, box, catalog, stores, cancellationToken),
        BoxNode => ScanBox(box, stores, cancellationToken),
        IdNode ids => Identifiers(ids, box, stores, cancellationToken),
        _ => throw new InvalidOperationException($"Operator '{node.Shape}' is outside the closed set."),
    };

    private async IAsyncEnumerable<ReadRow> RangeScan(
        string alias,
        int indexId,
        IReadOnlyList<KeyRange> ranges,
        bool dedupe,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var index = Resolve(catalog, alias, indexId);
        if (ranges.Count == 1)
        {
            await foreach (var row in ScanOne(index, box, stores, ranges[0], dedupe, cancellationToken).ConfigureAwait(false))
            {
                yield return row;
            }

            yield break;
        }

        var streams = new IAsyncEnumerable<ReadRow>[ranges.Count];
        for (var i = 0; i < ranges.Count; i++)
        {
            streams[i] = ScanOne(index, box, stores, ranges[i], dedupe: false, cancellationToken);
        }

        await foreach (var row in MergeStreams(streams, union: true, box, cancellationToken).ConfigureAwait(false))
        {
            yield return row;
        }
    }

    private static async IAsyncEnumerable<ReadRow> ScanOne(
        IndexDefinition index,
        BoxDefinition box,
        QueryStores stores,
        KeyRange range,
        bool dedupe,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        byte[]? previous = null;
        await foreach (var entry in stores.Index.ScanAsync(range, forward: true, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decoded = index.IsUnique
                ? LayoutKeys.ReadUniqueIndexKey(entry.Key, index.Key, box.IdSpec, entry.Value)
                : LayoutKeys.ReadIndexKey(entry.Key, index.Key, box.IdSpec);
            var covered = index.IsUnique || index.Covered.Count == 0 || entry.Value.Length == 0
                ? []
                : OrderPreservingEncoder.Decode(entry.Value, Specs(index.Covered));
            if (dedupe)
            {
                var encoded = OrderPreservingEncoder.Encode([box.IdSpec], [decoded.Id]);
                if (previous != null && OrderPreservingEncoder.CompareUnsigned(previous, encoded) == 0)
                {
                    continue;
                }

                previous = encoded;
            }

            yield return new ReadRow(decoded.Id, decoded.KeyValues, covered, null);
        }
    }

    /// <summary>
    /// ⋉. Dedupes by id as rows arrive. It does not list the side first.
    /// </summary>
    private IAsyncEnumerable<ReadRow> SemiJoin(
        SemiJoinNode semi,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        CancellationToken cancellationToken) =>
        RangeScan(semi.Alias, semi.IndexId, [semi.Seek], dedupe: true, box, catalog, stores, cancellationToken);

    /// <summary>
    /// ▷ buffers the index side. Absence needs the whole other side, and that is a
    /// cost the plan chose (209 R2.4), not a leak. The document side still stops
    /// when the consumer stops.
    /// </summary>
    private async IAsyncEnumerable<ReadRow> AntiJoin(
        AntiJoinNode anti,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var excluded = new HashSet<byte[]>(ByteArrayEquality.Instance);
        await foreach (var row in RangeScan(anti.Alias, anti.IndexId, [anti.Span], dedupe: true, box, catalog, stores, cancellationToken).ConfigureAwait(false))
        {
            excluded.Add(OrderPreservingEncoder.Encode([box.IdSpec], [row.Id]));
        }

        await foreach (var row in ScanBox(box, stores, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var encoded = OrderPreservingEncoder.Encode([box.IdSpec], [row.Id]);
            if (!excluded.Contains(encoded))
            {
                yield return row;
            }
        }
    }

    /// <summary>
    /// Build the first input, which the planner has ordered to be the smaller
    /// one, and keep rows from the other inputs whose id is in that set.
    /// The large side is not sorted. 212 B2.
    /// </summary>
    private async IAsyncEnumerable<ReadRow> Drive(
        IntersectNode intersect,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var ids = new HashSet<byte[]>(ByteArrayEquality.Instance);
        await foreach (var row in Walk(intersect.Inputs[0], box, catalog, stores, requireOrder: false, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ids.Add(OrderPreservingEncoder.Encode([box.IdSpec], [row.Id]));
        }

        if (ids.Count == 0)
        {
            yield break;
        }

        var current = ids;
        for (var i = 1; i < intersect.Inputs.Count; i++)
        {
            var last = i == intersect.Inputs.Count - 1;
            HashSet<byte[]>? next = last ? null : new HashSet<byte[]>(ByteArrayEquality.Instance);
            var yielded = last ? new HashSet<byte[]>(ByteArrayEquality.Instance) : null;
            await foreach (var row in Walk(intersect.Inputs[i], box, catalog, stores, requireOrder: false, cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var encoded = OrderPreservingEncoder.Encode([box.IdSpec], [row.Id]);
                if (!current.Contains(encoded))
                {
                    continue;
                }

                if (last)
                {
                    if (yielded!.Add(encoded))
                    {
                        yield return row;
                    }
                }
                else
                {
                    next!.Add(encoded);
                }
            }

            if (!last)
            {
                current = next!;
                if (current.Count == 0)
                {
                    yield break;
                }
            }
        }
    }

    private IAsyncEnumerable<ReadRow> Merge(
        IReadOnlyList<PlanNode> inputs,
        bool union,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        CancellationToken cancellationToken)
    {
        var streams = new IAsyncEnumerable<ReadRow>[inputs.Count];
        for (var i = 0; i < inputs.Count; i++)
        {
            // A sorted merge is the only consumer that needs its inputs in id order.
            var walked = Walk(inputs[i], box, catalog, stores, requireOrder: true, cancellationToken);
            streams[i] = !union && i == 0 && DrainIntersectSide
                ? Buffer(walked, cancellationToken)
                : walked;
        }

        return MergeStreams(streams, union, box, cancellationToken);
    }

    private static async IAsyncEnumerable<ReadRow> Buffer(
        IAsyncEnumerable<ReadRow> input,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var rows = new List<ReadRow>();
        await foreach (var row in input.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add(row);
        }

        foreach (var row in rows)
        {
            yield return row;
        }
    }

    /// <summary>
    /// Whether a node's rows arrive in document-id order.
    /// <para>
    /// Index entries are ordered by <b>(value, id)</b>, so a path that spans more than one
    /// value does <b>not</b> yield ids in order. <see cref="MergeTwo"/> is a sorted merge and
    /// assumes it does — and given an unordered input it returns duplicates, drops rows, or
    /// returns nothing at all. <b>210 found all three</b>: array <c>exists</c> repeated a
    /// document once per element, <c>any</c> repeated documents matching both branches, and
    /// one <c>all</c> came back empty.
    /// </para>
    /// <para>
    /// A path that lands on a single value is already id-ordered, because the id is the last
    /// component of every key — that is ESR, and it is why the common shapes stay streaming.
    /// </para>
    /// </summary>
    private static bool IdOrdered(PlanNode node) => node switch
    {
        SigmaNode sigma => sigma.Ordered,
        InNode list => list.Ordered,
        IntersectNode intersect => !intersect.DriveFromSmaller,
        SemiJoinNode semi => !semi.CrossesValues && !SpansTheIndex(semi.Seek),
        ExistsRangeNode => false,
        AntiJoinNode => true,
        _ => true,
    };

    private static bool SpansTheIndex(KeyRange range) =>
        range.Lower is null || range.Lower.Length <= 1 + LayoutKeys.IdBytes;

    /// <summary>
    /// Buffers, orders by id and removes repeats. <b>A cost the shape of the access path
    /// forces</b>, not one an operator added: a range or a whole-index scan cannot produce
    /// id order without seeing everything. The streaming adjacent dedupe elsewhere only
    /// works when equal ids are neighbours, which they are not when the scan crosses values.
    /// </summary>
    private static async IAsyncEnumerable<ReadRow> SortDistinct(
        IAsyncEnumerable<ReadRow> source,
        BoxDefinition box,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var rows = new List<(byte[] Key, ReadRow Row)>();
        await foreach (var row in source.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rows.Add((OrderPreservingEncoder.Encode([box.IdSpec], [row.Id]), row));
        }

        rows.Sort((a, b) => OrderPreservingEncoder.CompareUnsigned(a.Key, b.Key));
        byte[]? previous = null;
        foreach (var (key, row) in rows)
        {
            if (previous != null && OrderPreservingEncoder.CompareUnsigned(previous, key) == 0)
            {
                continue;
            }

            previous = key;
            yield return row;
        }
    }

    private static IAsyncEnumerable<ReadRow> MergeStreams(
        IReadOnlyList<IAsyncEnumerable<ReadRow>> streams,
        bool union,
        BoxDefinition box,
        CancellationToken cancellationToken)
    {
        if (streams.Count == 0)
        {
            return Empty();
        }

        var current = streams[0];
        for (var i = 1; i < streams.Count; i++)
        {
            current = MergeTwo(current, streams[i], union, box, cancellationToken);
        }

        return current;
    }

    private static async IAsyncEnumerable<ReadRow> MergeTwo(
        IAsyncEnumerable<ReadRow> leftSource,
        IAsyncEnumerable<ReadRow> rightSource,
        bool union,
        BoxDefinition box,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var left = leftSource.GetAsyncEnumerator(cancellationToken);
        await using var right = rightSource.GetAsyncEnumerator(cancellationToken);
        var hasLeft = await left.MoveNextAsync().ConfigureAwait(false);
        var hasRight = await right.MoveNextAsync().ConfigureAwait(false);
        while (hasLeft && hasRight)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var compared = CompareIds(left.Current.Id, right.Current.Id, box.IdSpec);
            if (compared == 0)
            {
                yield return left.Current;
                hasLeft = await left.MoveNextAsync().ConfigureAwait(false);
                hasRight = await right.MoveNextAsync().ConfigureAwait(false);
            }
            else if (compared < 0)
            {
                if (union)
                {
                    yield return left.Current;
                }

                hasLeft = await left.MoveNextAsync().ConfigureAwait(false);
            }
            else
            {
                if (union)
                {
                    yield return right.Current;
                }

                hasRight = await right.MoveNextAsync().ConfigureAwait(false);
            }
        }

        if (!union)
        {
            yield break;
        }

        while (hasLeft)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return left.Current;
            hasLeft = await left.MoveNextAsync().ConfigureAwait(false);
        }

        while (hasRight)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return right.Current;
            hasRight = await right.MoveNextAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// τ (algebra.md § 3). Buffers. Orders by the sort field's value as § 2 defines it, taken from the
    /// document itself, never from whichever index the plan happened to scan, and breaks ties by id ascending
    /// in both directions. Rows leave with their body attached, so <c>after</c> and <c>project</c> do not
    /// fetch it again.
    /// </summary>
    private static async IAsyncEnumerable<ReadRow> Sort(
        IAsyncEnumerable<ReadRow> input,
        SortNode sort,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var descending = sort.Direction == Stow.Algebra.SortDirection.Descending;
        var rows = new List<(ReadRow Row, byte[]? Key)>();
        await foreach (var row in input.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sort.Path == "id")
            {
                rows.Add((row, null));
                continue;
            }

            var withBody = await WithBodyAsync(row, box, stores, cancellationToken).ConfigureAwait(false);
            rows.Add((withBody, SortPosition.KeyOf(withBody.Body!, sort.Path, box, catalog)));
        }

        rows.Sort((left, right) =>
        {
            if (sort.Path == "id")
            {
                var byId = CompareIds(left.Row.Id, right.Row.Id, box.IdSpec);
                return descending ? -byId : byId;
            }

            var byValue = OrderPreservingEncoder.CompareUnsigned(left.Key, right.Key);
            if (descending)
            {
                byValue = -byValue;
            }

            return byValue != 0 ? byValue : CompareIds(left.Row.Id, right.Row.Id, box.IdSpec);
        });

        foreach (var (row, _) in rows)
        {
            yield return row;
        }
    }

    private static async Task<ReadRow> WithBodyAsync(ReadRow row, BoxDefinition box, QueryStores stores, CancellationToken cancellationToken)
    {
        if (row.Body is not null)
        {
            return row;
        }

        var key = LayoutKeys.DocumentKey(box.IdSpec, row.Id);
        var stored = await stores.Documents.GetAsync(key, cancellationToken).ConfigureAwait(false) ?? [];
        var document = await DocumentCodec.MaterializeAsync(stored, stores.LargeDocuments, key, cancellationToken).ConfigureAwait(false);
        return row with { Body = document.Body };
    }

    private static async IAsyncEnumerable<ReadRow> Project(
        IAsyncEnumerable<ReadRow> input,
        bool covered,
        BoxDefinition box,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var reader = new EntryReader(stores.Documents, stores.LargeDocuments);
        await foreach (var row in input.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (covered)
            {
                yield return row;
                continue;
            }

            var body = await reader.BodyAsync(box, row.Id, cancellationToken).ConfigureAwait(false);
            yield return row with { Body = body };
        }
    }

    private static async IAsyncEnumerable<ReadRow> Limit(
        IAsyncEnumerable<ReadRow> input,
        int limit,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var yielded = 0;
        await foreach (var row in input.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return row;
            if (++yielded >= limit)
            {
                yield break;
            }
        }
    }

    /// <summary>
    /// σ on position (algebra.md § 3): the rows strictly after the token's position, in the order the
    /// stream already has. Id order compares ids; a field sort compares (sort key, id) as <c>sort</c> orders them.
    /// </summary>
    private static async IAsyncEnumerable<ReadRow> After(
        IAsyncEnumerable<ReadRow> input,
        string token,
        Algebra.SortKey? sort,
        BoxDefinition box,
        CatalogSnapshot catalog,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var (tokenKey, tokenIdText) = SortPosition.Parse(token, sort);
        var tokenId = DocumentIds.Parse(tokenIdText, box);
        var descending = sort?.Direction == Stow.Algebra.SortDirection.Descending;
        var skipping = true;
        await foreach (var row in input.ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (skipping)
            {
                int order;
                var current = row;
                if (tokenKey is null)
                {
                    order = CompareIds(row.Id, tokenId, box.IdSpec);
                    if (descending)
                    {
                        order = -order;
                    }
                }
                else
                {
                    current = await WithBodyAsync(row, box, stores, cancellationToken).ConfigureAwait(false);
                    order = OrderPreservingEncoder.CompareUnsigned(SortPosition.KeyOf(current.Body!, sort!.Path, box, catalog), tokenKey);
                    if (descending)
                    {
                        order = -order;
                    }

                    if (order == 0)
                    {
                        order = CompareIds(row.Id, tokenId, box.IdSpec);
                    }
                }

                if (order <= 0)
                {
                    continue;
                }

                skipping = false;
                yield return current;
                continue;
            }

            yield return row;
        }
    }

    private static async IAsyncEnumerable<ReadRow> ScanBox(
        BoxDefinition box,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var range = LayoutKeys.BoxRange();
        await foreach (var entry in stores.Documents.ScanAsync(range, forward: true, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = LayoutKeys.ReadDocumentKey(entry.Key, box.IdSpec);
            yield return new ReadRow(id, [], [], null);
        }
    }

    // The ids are already on the plan. There is no store call to await.
#pragma warning disable CS1998
    private static async IAsyncEnumerable<ReadRow> Identifiers(
        IdNode ids,
        BoxDefinition box,
        QueryStores stores,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // `ids` is a restriction over the document space, not an echo of the request. An id
        // the stow_box does not hold is simply not in the answer — 210 found this returning ids
        // for documents that were never stored.
        var wanted = new List<TypedValue>();
        foreach (var value in ids.Values)
        {
            var parsed = ToSlot(value, box);
            if (!wanted.Exists(existing => CompareIds(existing, parsed, box.IdSpec) == 0))
            {
                wanted.Add(parsed);
            }
        }

        wanted.Sort((left, right) => CompareIds(left, right, box.IdSpec));
        foreach (var id in wanted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = LayoutKeys.DocumentKey(box.IdSpec, id);
            var stored = await stores.Documents.GetAsync(key, cancellationToken).ConfigureAwait(false);
            if (stored is null || stored.Length == 0)
            {
                continue;
            }

            yield return new ReadRow(id, [], [], null);
        }
    }
#pragma warning restore CS1998

    private static async IAsyncEnumerable<ReadRow> Empty()
    {
        await Task.CompletedTask;
        yield break;
    }

    private static TypedValue FirstValue(ReadRow row) =>
        row.KeyValues.Length > 0 ? row.KeyValues[0] : row.Id;

    private static int CompareIds(TypedValue left, TypedValue right, FieldSpec idSpec)
    {
        var a = OrderPreservingEncoder.Encode([idSpec], [left]);
        var b = OrderPreservingEncoder.Encode([idSpec], [right]);
        return OrderPreservingEncoder.CompareUnsigned(a, b);
    }


    private static TypedValue ToSlot(AlgebraValue value, BoxDefinition box) => (value, box.IdSpec.Type) switch
    {
        (AlgebraValue.Guid guid, FieldType.Guid) => new TypedValue.GuidValue(guid.Value),
        (AlgebraValue.Long number, FieldType.Long) => new TypedValue.LongValue(number.Value),
        (AlgebraValue.Int number, FieldType.Long) => new TypedValue.LongValue(number.Value),
        (AlgebraValue.Int number, FieldType.Int) => new TypedValue.IntValue(number.Value),
        (AlgebraValue.String text, _) => DocumentIds.Parse(text.Value, box),
        _ => throw new InvalidIdException($"An id of {value.GetType().Name} does not fit box '{box.Name}' ({box.IdSpec.Type}).", null),
    };

    private static FieldSpec[] Specs(IReadOnlyList<FieldSpec> source)
    {
        var copy = new FieldSpec[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            copy[i] = source[i];
        }

        return copy;
    }

    private sealed class ByteArrayEquality : IEqualityComparer<byte[]>
    {
        public static readonly ByteArrayEquality Instance = new();

        public bool Equals(byte[]? x, byte[]? y) =>
            x != null && y != null && x.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[] obj)
        {
            var hash = new HashCode();
            hash.AddBytes(obj);
            return hash.ToHashCode();
        }
    }
}

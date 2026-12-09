using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Planning;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Planning.Tests;

/// <summary>
/// 212 A3. The ranking is the unit: given these sizes, is this order correct?
/// </summary>
public sealed class CostRankingTests
{
    private static readonly FieldSpec IdSpec = new(FieldType.Long, Path: "id");
    private static readonly FieldSpec Site = new(FieldType.Int, Path: "site");

    [Fact]
    public void Sort_of_the_measured_fanout_costs_the_measured_45_seconds()
    {
        var scanned = PlanCost.Of(996414d, seeks: 0, sorts: false, fetchesBody: false);
        var sorted = PlanCost.Of(996414d, seeks: 0, sorts: true, fetchesBody: false);
        (sorted - scanned).Should().BeApproximately(45029d, 0.01d);
        scanned.Should().BeLessThan((sorted - scanned) / 10d);
    }

    [Fact]
    public void Fetch_weight_is_zero_because_213_measured_no_fetch_cost()
    {
        var bare = PlanCost.Of(556d, seeks: 556, sorts: false, fetchesBody: false);
        PlanCost.Of(556d, seeks: 556, sorts: false, fetchesBody: true).Should().Be(bare);
        PlanCost.FetchWeight.Should().Be(0d);
    }

    [Fact]
    public void The_smaller_byte_estimate_wins_even_when_it_is_declared_second()
    {
        var array = Index("site_aId_categories_idx", 80, array: true);
        var scalar = Index("site_type_idx", 81, array: false);
        var notes = new List<string>();
        var picked = AccessChoice.Pick(
            [array, scalar],
            index => index.Name == "site_type_idx" ? 1_000UL : 20_000_000UL,
            notes);

        picked.Name.Should().Be("site_type_idx");
        var text = string.Join("\n", notes);
        text.Should().Contain("chosen: site_type_idx bytes=1000");
        text.Should().Contain("rejected: site_aId_categories_idx bytes=20000000");
        text.Should().Contain("cost=");
        text.Should().NotContain("IndexId");
        text.Should().NotContain("80");
        text.Should().NotContain("81");
    }

    [Fact]
    public void Equal_cost_keeps_the_earlier_index_and_an_unknown_size_loses()
    {
        var first = Index("site_type_idx", 80, array: false);
        var second = Index("site_aId_categories_idx", 81, array: true);
        AccessChoice.Pick([first, second], _ => 500UL, notes: null).Name.Should().Be("site_type_idx");
        AccessChoice.Pick(
            [first, second],
            index => index.Name == "site_type_idx" ? null : 10UL,
            notes: null).Name.Should().Be("site_aId_categories_idx");
    }

    [Fact]
    public void Any_unordered_bytes_make_the_drive_cheaper_and_zero_does_not()
    {
        AccessChoice.DriveIsCheaper(unorderedBytes: 996414d, scannedBytes: 997414d).Should().BeTrue();
        AccessChoice.DriveIsCheaper(unorderedBytes: 0d, scannedBytes: 2000d).Should().BeFalse();
    }

    [Fact]
    public void A_partial_prefix_beside_a_tiny_side_drives_from_the_tiny_side()
    {
        var catalog = Catalog();
        var site = catalog.DeclareIndex(
            "by_site",
            "articles",
            [Site, new FieldSpec(FieldType.Int, Path: "extra")]);
        var flag = catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        var stats = new ScriptedBytes(new Dictionary<int, ulong>
        {
            [site.IndexId] = 1_000_000,
            [flag.IndexId] = 100,
        });

        var planned = (PlannedQuery)AlgebraPlanner.Build(Intersect(), catalog.Snapshot(), stats);
        var intersect = (IntersectNode)PlanText.Core(planned.Root);
        intersect.DriveFromSmaller.Should().BeTrue();
        intersect.Inputs[0].Should().BeOfType<SigmaNode>().Which.Alias.Should().Be("by_flag");
        planned.Explain.Should().Contain("intersect drive ");
        planned.Explain.Should().Contain("chosen: drive-from-smaller");
        planned.Explain.Should().Contain("rejected: sorted-merge");
        planned.Explain.Should().NotContain("selection is arbitrary until cost (212)");
        planned.Explain.Should().NotContain("IndexId");
    }

    [Fact]
    public void Two_ordered_sides_keep_the_sorted_merge()
    {
        var catalog = Catalog();
        var site = catalog.DeclareIndex("by_site", "articles", [Site]);
        var flag = catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        var stats = new ScriptedBytes(new Dictionary<int, ulong>
        {
            [site.IndexId] = 1_000_000,
            [flag.IndexId] = 100,
        });

        var planned = (PlannedQuery)AlgebraPlanner.Build(Intersect(), catalog.Snapshot(), stats);
        var intersect = (IntersectNode)PlanText.Core(planned.Root);
        intersect.DriveFromSmaller.Should().BeFalse();
        planned.Explain.Should().Contain("chosen: sorted-merge");
        planned.Explain.Should().Contain("rejected: drive-from-smaller");
        planned.Explain.Should().NotContain("intersect drive ");
    }

    [Fact]
    public void A_keyset_keeps_the_merge_because_after_assumes_id_order()
    {
        var catalog = Catalog();
        var site = catalog.DeclareIndex(
            "by_site",
            "articles",
            [Site, new FieldSpec(FieldType.Int, Path: "extra")]);
        var flag = catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        var stats = new ScriptedBytes(new Dictionary<int, ulong>
        {
            [site.IndexId] = 1_000_000,
            [flag.IndexId] = 100,
        });
        var query = new AlgebraQuery(Both(), null, 10, "00", Box: "articles");

        var planned = (PlannedQuery)AlgebraPlanner.Build(query, catalog.Snapshot(), stats);
        planned.Explain.Should().Contain("after ");
        var intersect = (IntersectNode)PlanText.Core(planned.Root);
        intersect.DriveFromSmaller.Should().BeFalse();
    }

    [Fact]
    public void Site_eq_chooses_the_smaller_index_and_names_the_rejection()
    {
        var catalog = Catalog();
        for (var i = 0; i < 40; i++)
        {
            catalog.DeclareBox("pad" + i, IdSpec);
        }

        var array = catalog.DeclareIndex(
            "site_aId_categories_idx",
            "articles",
            [Site, new FieldSpec(FieldType.Long, Path: "a_id")],
            isArray: true);
        var scalar = catalog.DeclareIndex(
            "site_type_idx",
            "articles",
            [Site, new FieldSpec(FieldType.Int, Path: "c_type")]);
        var stats = new ScriptedBytes(new Dictionary<int, ulong>
        {
            [array.IndexId] = 9_000_000,
            [scalar.IndexId] = 80,
        });
        var query = new AlgebraQuery(
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            null,
            10,
            null,
            Box: "articles");

        var without = (PlannedQuery)AlgebraPlanner.Build(query, catalog.Snapshot());
        ((SigmaNode)PlanText.Core(without.Root)).Alias.Should().Be("site_aId_categories_idx");
        without.Explain.Should().Contain("selection is arbitrary until cost (212)");

        var planned = (PlannedQuery)AlgebraPlanner.Build(query, catalog.Snapshot(), stats);
        ((SigmaNode)PlanText.Core(planned.Root)).Alias.Should().Be("site_type_idx");
        planned.Explain.Should().Contain("chosen: site_type_idx bytes=80");
        planned.Explain.Should().Contain("rejected: site_aId_categories_idx bytes=9000000");
        planned.Explain.Should().NotContain("selection is arbitrary until cost (212)");
        planned.Explain.Should().NotContain("IndexId");
        planned.Explain.Should().NotContain(array.IndexId.ToString());
        planned.Explain.Should().NotContain(scalar.IndexId.ToString());
    }

    private static StowCatalog Catalog()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", IdSpec);
        return catalog;
    }

    private static IndexDefinition Index(string name, int id, bool array) =>
        new(name, id, "articles", [Site], [], array);

    private static AlgebraQuery Intersect() => new(Both(), null, 0, null, Box: "articles");

    private static Composition Both() => new(
        CompositionKind.All,
        [
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new Compare("flag", CompareOp.Eq, new AlgebraValue.Int(1)),
        ]);

    private sealed class ScriptedBytes : IRangeStatistics
    {
        private readonly Dictionary<int, ulong> _bytes;

        public ScriptedBytes(Dictionary<int, ulong> bytes) => _bytes = bytes;

        public ulong? ApproximateBytes(KeyRange range)
        {
            ArgumentNullException.ThrowIfNull(range);
            if (range.Lower is not { Length: >= 5 })
            {
                return null;
            }

            var id = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(range.Lower.AsSpan(1, 4));
            return _bytes.TryGetValue(id, out var bytes) ? bytes : 0UL;
        }

        public ValueTask<long> EstimateEntriesAsync(KeyRange range, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<RangeCardinality> EstimateEntriesAsync(
            KeyRange range,
            double meanEntryBytes,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

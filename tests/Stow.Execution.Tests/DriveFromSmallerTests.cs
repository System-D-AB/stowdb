using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Execution;
using Stow.Planning;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using Stow.Storage.Kernel;
using FluentAssertions;
using Xunit;

namespace Stow.Execution.Tests;

/// <summary>
/// 212 B2. Building the smaller side returns the same ids as the sorted merge
/// and does not require the large side to be sorted.
/// </summary>
public sealed class DriveFromSmallerTests
{
    private readonly QueryExecutor _executor = new();

    [Fact]
    public async Task Drive_returns_the_same_ids_as_the_sorted_merge()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        var site = catalog.DeclareIndex(
            "by_site",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "site"), new FieldSpec(FieldType.Int, Path: "extra")]);
        var flag = catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        await ExecutionHost.LoadAsync(
            database,
            catalog,
            Row(1, site: 1, flag: 1),
            Row(2, site: 1, flag: 2),
            Row(3, site: 2, flag: 1),
            Row(4, site: 1, flag: 1));

        var snapshot = catalog.Snapshot();
        var query = ExecutionHost.Query(Both(), take: 0);
        var stats = new ScriptedBytes(new Dictionary<int, ulong>
        {
            [site.IndexId] = 1_000_000,
            [flag.IndexId] = 40,
        });
        var driven = (PlannedQuery)AlgebraPlanner.Build(query, snapshot, stats);
        var merged = (PlannedQuery)AlgebraPlanner.Build(query, snapshot);
        ((IntersectNode)PlanText.Core(driven.Root)).DriveFromSmaller.Should().BeTrue();
        ((IntersectNode)PlanText.Core(merged.Root)).DriveFromSmaller.Should().BeFalse();

        var stores = ExecutionHost.Open(database);
        var fromDrive = await Ids(driven, snapshot, stores);
        var fromMerge = await Ids(merged, snapshot, stores);
        fromDrive.Should().Equal(1, 4);
        fromMerge.Should().Equal(1, 4);
        ExecutionHost.Delete(path);
    }

    private async Task<long[]> Ids(PlannedQuery plan, CatalogSnapshot snapshot, QueryStores stores)
    {
        var rows = await ExecutionHost.Collect(_executor.Execute(plan, snapshot, stores, CancellationToken.None));
        return rows.Select(row => ((TypedValue.LongValue)row.Id).Value).Order().ToArray();
    }

    private static SourceDocument Row(long id, int site, int flag) =>
        ExecutionHost.Doc(
            id,
            entries:
            [
                ("by_site", new IndexEntry([new TypedValue.IntValue(site), new TypedValue.IntValue(0)], [])),
                ("by_flag", new IndexEntry([new TypedValue.IntValue(flag)], [])),
            ]);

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

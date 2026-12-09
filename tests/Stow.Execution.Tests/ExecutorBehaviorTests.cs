using System;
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

public sealed class ExecutorBehaviorTests
{
    private readonly QueryExecutor _executor = new();

    [Fact]
    public async Task Equality_intersect_union_contains_and_anti_join_return_the_ids()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        catalog.DeclareIndex(
            "by_category",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true);

        await ExecutionHost.LoadAsync(
            database,
            catalog,
            ExecutionHost.Doc(1, entries:
            [
                ("by_site", IndexEntry.Of(new TypedValue.IntValue(1))),
                ("by_flag", IndexEntry.Of(new TypedValue.IntValue(1))),
                ("by_category", IndexEntry.Of(new TypedValue.StringValue("news"))),
            ]),
            ExecutionHost.Doc(2, entries:
            [
                ("by_site", IndexEntry.Of(new TypedValue.IntValue(1))),
                ("by_flag", IndexEntry.Of(new TypedValue.IntValue(2))),
                ("by_category", IndexEntry.Of(new TypedValue.StringValue("sport"))),
            ]),
            ExecutionHost.Doc(3, entries:
            [
                ("by_site", IndexEntry.Of(new TypedValue.IntValue(1))),
                ("by_flag", IndexEntry.Of(new TypedValue.IntValue(1))),
            ]));

        var stores = ExecutionHost.Open(database);
        var snapshot = catalog.Snapshot();

        await Ids(snapshot, stores, new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)))
            .ShouldAsync(1, 2, 3);
        await Ids(snapshot, stores, new Composition(CompositionKind.All,
        [
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new Compare("flag", CompareOp.Eq, new AlgebraValue.Int(1)),
        ])).ShouldAsync(1, 3);
        await Ids(snapshot, stores, new Composition(CompositionKind.Any,
        [
            new ArrayContains("categories", new AlgebraValue.String("news")),
            new ArrayContains("categories", new AlgebraValue.String("sport")),
        ])).ShouldAsync(1, 2);
        await Ids(snapshot, stores, new ArrayContains("categories", new AlgebraValue.String("news")))
            .ShouldAsync(1);
        await Ids(snapshot, stores, new Exists("categories", false)).ShouldAsync(3);

        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task Take_limits_and_after_skips_without_buffering_the_page()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        await ExecutionHost.LoadAsync(
            database,
            catalog,
            ExecutionHost.Doc(1, entries: [("by_site", IndexEntry.Of(new TypedValue.IntValue(1)))]),
            ExecutionHost.Doc(2, entries: [("by_site", IndexEntry.Of(new TypedValue.IntValue(1)))]),
            ExecutionHost.Doc(3, entries: [("by_site", IndexEntry.Of(new TypedValue.IntValue(1)))]),
            ExecutionHost.Doc(4, entries: [("by_site", IndexEntry.Of(new TypedValue.IntValue(1)))]));

        var stores = ExecutionHost.Open(database);
        var snapshot = catalog.Snapshot();
        var where = new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1));

        var page = await ExecutionHost.Collect(_executor.Execute(
            ExecutionHost.Plan(catalog, ExecutionHost.Query(where, take: 2, after: "2")),
            snapshot,
            stores,
            CancellationToken.None));

        page.Should().HaveCount(2);
        ((TypedValue.LongValue)page[0].Id).Value.Should().Be(3);
        ((TypedValue.LongValue)page[1].Id).Value.Should().Be(4);
        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task A_covered_projection_reads_zero_documents_and_an_uncovered_one_reads_the_body()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        catalog.DeclareIndex(
            "by_site",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "site")],
            covered: [new FieldSpec(FieldType.String, Path: "title")]);

        var inline = new byte[] { 0x11, 0x22 };
        var overflow = new byte[5000];
        overflow[0] = 0xAB;
        await ExecutionHost.LoadAsync(
            database,
            catalog,
            ExecutionHost.Doc(1, inline, ("by_site", new IndexEntry([new TypedValue.IntValue(7)], [new TypedValue.StringValue("hello")]))),
            ExecutionHost.Doc(2, overflow, ("by_site", new IndexEntry([new TypedValue.IntValue(8)], [new TypedValue.StringValue("big")]))));

        var documents = new CountingStore(database.Store());
        var large = new CountingStore(database.Store());
        var stores = new QueryStores(database.Store(), documents, large);
        var snapshot = catalog.Snapshot();

        var covered = await ExecutionHost.Collect(_executor.Execute(
            ExecutionHost.Plan(catalog, ExecutionHost.Query(
                new Compare("site", CompareOp.Eq, new AlgebraValue.Int(7)),
                select: ["title"])),
            snapshot,
            stores,
            CancellationToken.None));

        documents.Gets.Should().Be(0);
        large.Gets.Should().Be(0);
        covered.Should().ContainSingle();
        covered[0].Covered.Should().ContainSingle().Which.Should().Be(new TypedValue.StringValue("hello"));

        var one = await ExecutionHost.Collect(_executor.Execute(
            ExecutionHost.Plan(catalog, ExecutionHost.Query(
                new Compare("site", CompareOp.Eq, new AlgebraValue.Int(7)),
                select: ["body"])),
            snapshot,
            stores,
            CancellationToken.None));

        documents.Gets.Should().Be(1);
        large.Gets.Should().Be(0);
        one[0].Body.Should().Equal(inline);

        var big = await ExecutionHost.Collect(_executor.Execute(
            ExecutionHost.Plan(catalog, ExecutionHost.Query(
                new Compare("site", CompareOp.Eq, new AlgebraValue.Int(8)),
                select: ["body"])),
            snapshot,
            stores,
            CancellationToken.None));

        documents.Gets.Should().Be(2);
        large.Gets.Should().Be(1);
        big[0].Body.Should().Equal(overflow);
        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task One_snapshot_is_shared_and_outlives_a_single_enumerator()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        var site = catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var flag = catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        await ExecutionHost.LoadAsync(
            database,
            catalog,
            ExecutionHost.Doc(1, entries: [("by_site", IndexEntry.Of(new TypedValue.IntValue(1))), ("by_flag", IndexEntry.Of(new TypedValue.IntValue(1)))]),
            ExecutionHost.Doc(2, entries: [("by_site", IndexEntry.Of(new TypedValue.IntValue(1))), ("by_flag", IndexEntry.Of(new TypedValue.IntValue(1)))]),
            ExecutionHost.Doc(3, entries: [("by_site", IndexEntry.Of(new TypedValue.IntValue(1))), ("by_flag", IndexEntry.Of(new TypedValue.IntValue(1)))]));

        var query = database.BeginQuery();
        var stores = ExecutionHost.Open(query);
        var where = new Composition(CompositionKind.All,
        [
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new Compare("flag", CompareOp.Eq, new AlgebraValue.Int(1)),
        ]);
        var plan = ExecutionHost.Plan(catalog, ExecutionHost.Query(where));
        var snapshot = catalog.Snapshot();

        var removed = LayoutKeys.IndexKey(
            flag.IndexId,
            flag.Key,
            ExecutionHost.IdSpec,
            [new TypedValue.IntValue(1)],
            new TypedValue.LongValue(2));
        var write = new OrderedWrite();
        write.Delete(1, removed);
        await database.ApplyAsync(write, CancellationToken.None);

        var first = await ExecutionHost.Collect(_executor.Execute(plan, snapshot, stores, CancellationToken.None));
        Longs(first).Should().Equal(1, 2, 3);

        await using (var enumerator = _executor.Execute(plan, snapshot, stores, CancellationToken.None).GetAsyncEnumerator())
        {
            (await enumerator.MoveNextAsync()).Should().BeTrue();
        }

        var second = await ExecutionHost.Collect(_executor.Execute(plan, snapshot, stores, CancellationToken.None));
        Longs(second).Should().Equal(1, 2, 3);
        database.Iterators.Open.Should().Be(0);

        query.Dispose();
        var live = await ExecutionHost.Collect(_executor.Execute(plan, snapshot, ExecutionHost.Open(database), CancellationToken.None));
        Longs(live).Should().Equal(1, 3);
        _ = site;
        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task A_dropped_index_is_refused_by_name()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var snapshot = catalog.Snapshot();
        var plan = ExecutionHost.Plan(catalog, ExecutionHost.Query(new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1))));
        catalog.DropIndex("by_site");

        var act = () => _executor.Execute(plan, snapshot, ExecutionHost.Open(database), CancellationToken.None);
        act.Should().Throw<StalePlanException>()
            .WithMessage("*by_site*re-plan*");
        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task Cancellation_disposes_the_iterator()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        var index = catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        await ExecutionHost.SeedEqualityAsync(database, index, 1, 100);
        var plan = ExecutionHost.Plan(catalog, ExecutionHost.Query(new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)), take: 0));
        using var cts = new CancellationTokenSource();
        await using var enumerator = _executor.Execute(plan, catalog.Snapshot(), ExecutionHost.Open(database), cts.Token)
            .GetAsyncEnumerator(cts.Token);

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        cts.Cancel();
        var act = async () => await enumerator.MoveNextAsync();
        await act.Should().ThrowAsync<OperationCanceledException>();
        await enumerator.DisposeAsync();
        database.Iterators.Open.Should().Be(0);
        ExecutionHost.Delete(path);
    }

    private async Task<System.Collections.Generic.List<ReadRow>> Ids(CatalogSnapshot snapshot, QueryStores stores, Predicate where)
    {
        var plan = AlgebraPlanner.Build(ExecutionHost.Query(where), snapshot).Should().BeOfType<PlannedQuery>().Subject;
        return await ExecutionHost.Collect(_executor.Execute(plan, snapshot, stores, CancellationToken.None));
    }

    private static long[] Longs(System.Collections.Generic.List<ReadRow> rows)
    {
        var ids = new long[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            ids[i] = ((TypedValue.LongValue)rows[i].Id).Value;
        }

        return ids;
    }
}

internal static class RowAssertions
{
    public static async Task ShouldAsync(this Task<System.Collections.Generic.List<ReadRow>> rows, params long[] ids)
    {
        var list = await rows;
        var actual = new long[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            actual[i] = ((TypedValue.LongValue)list[i].Id).Value;
        }

        actual.Should().Equal(ids);
    }
}

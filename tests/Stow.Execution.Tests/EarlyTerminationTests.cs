using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Planning;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using Stow.Storage.Kernel;
using FluentAssertions;
using Xunit;

namespace Stow.Execution.Tests;

public sealed class EarlyTerminationTests
{
    private readonly QueryExecutor _executor = new();

    /// <summary>
    /// B3, 2026-09-23: DrainIntersectSide was set true so intersect listed its left
    /// side before yielding. This test failed, and the flag was set back to false.
    /// Expected database.Iterators.Next to be less than 20, but found 1009 (difference of 989).
    /// </summary>
    [Fact]
    public async Task Take_ten_through_intersect_stops_both_iterators()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        var site = catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var flag = catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        await ExecutionHost.SeedEqualityAsync(database, site, 1, 1_000);
        await ExecutionHost.SeedEqualityAsync(database, flag, 1, 1_000);

        database.Iterators.ResetMotion();
        var rows = await RunTake(database, catalog, 10);
        rows.Should().HaveCount(10);
        database.Iterators.Seek.Should().Be(2);
        database.Iterators.Next.Should().BeLessThan(20);
        database.Iterators.Open.Should().Be(0);
        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task Take_ten_over_a_million_entries_still_stops()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        var site = catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var flag = catalog.DeclareIndex("by_flag", "articles", [new FieldSpec(FieldType.Int, Path: "flag")]);
        await ExecutionHost.SeedEqualityAsync(database, site, 1, 1_000_000);
        await ExecutionHost.SeedEqualityAsync(database, flag, 1, 1_000_000);

        database.Iterators.ResetMotion();
        var rows = await RunTake(database, catalog, 10);
        rows.Should().HaveCount(10);
        database.Iterators.Seek.Should().Be(2);
        database.Iterators.Next.Should().BeLessThan(20);
        database.Iterators.Open.Should().Be(0);
        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task Anti_join_reads_its_buffered_side_and_a_free_sort_does_not()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        var category = catalog.DeclareIndex(
            "by_category",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true);

        var documents = new SourceDocument[21];
        documents[0] = ExecutionHost.Doc(0);
        for (var i = 1; i <= 20; i++)
        {
            documents[i] = ExecutionHost.Doc(
                i,
                entries: [("by_category", IndexEntry.Of(new TypedValue.StringValue("news")))]);
        }

        await ExecutionHost.LoadAsync(database, catalog, documents);

        database.Iterators.ResetMotion();
        var absent = await ExecutionHost.Collect(_executor.Execute(
            ExecutionHost.Plan(catalog, ExecutionHost.Query(new Exists("categories", false), take: 1)),
            catalog.Snapshot(),
            ExecutionHost.Open(database),
            CancellationToken.None));
        ((TypedValue.LongValue)absent[0].Id).Value.Should().Be(0);
        database.Iterators.Next.Should().BeGreaterThanOrEqualTo(20);
        database.Iterators.Open.Should().Be(0);

        database.Iterators.ResetMotion();
        var free = await ExecutionHost.Collect(_executor.Execute(
            ExecutionHost.Plan(catalog, ExecutionHost.Query(
                null,
                take: 10,
                sort: new SortKey("id", Algebra.SortDirection.Ascending))),
            catalog.Snapshot(),
            ExecutionHost.Open(database),
            CancellationToken.None));
        free.Should().HaveCount(10);
        database.Iterators.Next.Should().BeLessThan(20);

        database.Iterators.ResetMotion();
        var buffered = await ExecutionHost.Collect(_executor.Execute(
            ExecutionHost.Plan(catalog, ExecutionHost.Query(
                null,
                take: 10,
                sort: new SortKey("id", Algebra.SortDirection.Descending))),
            catalog.Snapshot(),
            ExecutionHost.Open(database),
            CancellationToken.None));
        buffered.Should().HaveCount(10);
        ((TypedValue.LongValue)buffered[0].Id).Value.Should().Be(20);
        database.Iterators.Next.Should().BeGreaterThanOrEqualTo(21);
        database.Iterators.Open.Should().Be(0);
        _ = category;
        ExecutionHost.Delete(path);
    }

    private async Task<System.Collections.Generic.List<ReadRow>> RunTake(
        TestDatabase database,
        Stow.Layout.Catalog.StowCatalog catalog,
        int take)
    {
        var where = new Composition(CompositionKind.All,
        [
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new Compare("flag", CompareOp.Eq, new AlgebraValue.Int(1)),
        ]);
        var plan = ExecutionHost.Plan(catalog, ExecutionHost.Query(where, take: take, select: ["site"]));
        var described = PlanText.Describe(plan.Root);
        described.Should().Contain("take");
        described.Should().Contain("intersect");
        described.Should().Contain("project");
        return await ExecutionHost.Collect(_executor.Execute(
            plan,
            catalog.Snapshot(),
            ExecutionHost.Open(database),
            CancellationToken.None));
    }
}

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Layout.Catalog;
using Stow.Layout.Loading;
using Stow.Layout.Encoding;
using Stow.Storage.Kernel;
using Stow.Layout.Writes;
using FluentAssertions;
using Xunit;
using SortDirection = Stow.Layout.Encoding.SortDirection;

namespace Stow.Execution.Tests;

/// <summary>
/// algebra.md §§ 2–3, V40, V54 (218 K5). Documents are written through the write path, so a
/// document without the array has an Absent marker entry (218 R1.7). Array <c>exists</c> must read only
/// the non-absent region: before K5 it scanned the whole index, and <c>exists true</c> matched every
/// document while <c>exists false</c> matched none.
/// </summary>
public sealed class ArrayExistsTests
{
    private readonly QueryExecutor _executor = new();

    [Theory]
    [InlineData(SortDirection.Ascending)]
    [InlineData(SortDirection.Descending)]
    public async Task Array_exists_follows_the_states_of_section_3_2(SortDirection direction)
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        catalog.DeclareIndex(
            "by_tags",
            "articles",
            [new FieldSpec(FieldType.Int, direction, Path: "tags", IsArray: true)]);
        var writer = new DocumentWriter(database.Kernel, database.Bind(catalog));
        await writer.SaveAsync("articles", new SaveDocumentRequest("1", """{"tags":[1,2]}"""), CancellationToken.None);
        await writer.SaveAsync("articles", new SaveDocumentRequest("2", """{"tags":[]}"""), CancellationToken.None);
        await writer.SaveAsync("articles", new SaveDocumentRequest("3", """{"other":1}"""), CancellationToken.None);
        await writer.SaveAsync("articles", new SaveDocumentRequest("4", """{"tags":[3]}"""), CancellationToken.None);

        (await Ids(catalog, database, new Exists("tags", true))).Should().Equal(1, 2, 4);
        (await Ids(catalog, database, new Exists("tags", false))).Should().Equal(3);
        (await Ids(catalog, database, new ArrayContains("tags", new AlgebraValue.Int(1)))).Should().Equal(1);
        ExecutionHost.Delete(path);
    }

    [Fact]
    public async Task Scalar_exists_counts_an_explicit_null_as_present()
    {
        var path = ExecutionHost.NewPath();
        await using var database = TestDatabase.Open(path);
        var catalog = ExecutionHost.Articles();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var writer = new DocumentWriter(database.Kernel, database.Bind(catalog));
        await writer.SaveAsync("articles", new SaveDocumentRequest("1", """{"site":1}"""), CancellationToken.None);
        await writer.SaveAsync("articles", new SaveDocumentRequest("2", """{"site":null}"""), CancellationToken.None);
        await writer.SaveAsync("articles", new SaveDocumentRequest("3", """{}"""), CancellationToken.None);

        // algebra § 3 (addendum 2026-10-07): present = in the document; null is a value (V24).
        (await Ids(catalog, database, new Exists("site", true))).Should().Equal(1, 2);
        (await Ids(catalog, database, new Exists("site", false))).Should().Equal(3);
        ExecutionHost.Delete(path);
    }

    private async Task<long[]> Ids(StowCatalog catalog, TestDatabase database, Predicate where)
    {
        var plan = ExecutionHost.Plan(catalog, ExecutionHost.Query(where, take: 0));
        var rows = await ExecutionHost.Collect(
            _executor.Execute(plan, catalog.Snapshot(), ExecutionHost.Open(database), CancellationToken.None));
        return rows.Select(row => ((TypedValue.LongValue)row.Id).Value).Order().ToArray();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Stow.Layout.Tests;

public sealed class BulkLoaderTests
{
    private readonly ITestOutputHelper _output;

    public BulkLoaderTests(ITestOutputHelper output) => _output = output;

    private sealed class RecordingWriter : IOrderedWriter
    {
        public List<int> BatchSizes { get; } = new();

        /// <summary>Mutations by the layout tag of their key (235 R3.2): documents, index entries, overflow bodies.</summary>
        public Dictionary<string, int> PerFamily { get; } = new(StringComparer.Ordinal);

        public ValueTask ApplyAsync(OrderedWrite write, CancellationToken cancellationToken)
        {
            BatchSizes.Add(write.Count);
            foreach (var mutation in write.Mutations)
            {
                var tag = mutation.Key[0] switch
                {
                    LayoutKeys.Document => Document,
                    LayoutKeys.Index => Index,
                    _ => Large,
                };
                PerFamily.TryGetValue(tag, out var n);
                PerFamily[tag] = n + 1;
            }

            return ValueTask.CompletedTask;
        }
    }

    private const string Document = "document";
    private const string Index = "index";
    private const string Large = "large";

    private static readonly FieldSpec IdSpec = new(FieldType.Long);

    private static (StowCatalog Catalog, BoxDefinition Box) Corpus(int arrayIndexes = 1)
    {
        var catalog = new StowCatalog();
        var box = catalog.DeclareBox("articles", IdSpec);
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.DeclareIndex("by_article", "articles", [new FieldSpec(FieldType.Long, Path: "article")]);
        for (var i = 0; i < arrayIndexes; i++)
        {
            catalog.DeclareIndex($"by_category{i}", "articles", [new FieldSpec(FieldType.String, Path: "category")], isArray: true);
        }

        return (catalog, box);
    }

    private static async IAsyncEnumerable<SourceDocument> Documents(int count, int categories, int bodyBytes = 64)
    {
        for (var i = 0; i < count; i++)
        {
            var body = new byte[bodyBytes];
            Array.Fill(body, (byte)(i % 251));
            var entries = new Dictionary<string, IReadOnlyList<IndexEntry>>(StringComparer.Ordinal)
            {
                ["by_site"] = [IndexEntry.Of(new TypedValue.IntValue(i % 7))],
                ["by_article"] = [IndexEntry.Of(new TypedValue.LongValue(i))],
                ["by_category0"] = Enumerable.Range(0, categories)
                    .Select(c => IndexEntry.Of(new TypedValue.StringValue($"cat-{(i + c) % 4000}")))
                    .ToList(),
            };

            yield return new SourceDocument(new TypedValue.LongValue(i), body, entries);
            await Task.Yield();
        }
    }

    /// <summary>
    /// 207 D1/D2 — the figure the spec required be recorded <b>even if it is bad</b>.
    /// There is no shared column, so a field in <i>k</i> indexes is encoded and written <i>k</i> times, and an
    /// array index writes one entry per element.
    /// </summary>
    [Fact]
    public async Task Write_amplification_is_measured_and_reported()
    {
        var (catalog, _) = Corpus();
        var writer = new RecordingWriter();
        var loader = new BulkLoader(writer);

        // 16 categories per document is the shape of the real corpus:
        // 28 673 177 array elements over 1 746 080 documents.
        var report = await loader.LoadAsync("articles", catalog.Snapshot(), Documents(1000, categories: 16), CancellationToken.None);

        _output.WriteLine(report.ToString());

        report.Documents.Should().Be(1000);
        report.DocumentEntries.Should().Be(1000, "small bodies are inline, so one entry each");
        report.IndexEntries.Should().Be(1000 * (1 + 1 + 16));
        report.Amplification.Should().BeApproximately(19, 0.01,
            "one document plus two scalar index entries plus sixteen array entries");
    }

    [Fact]
    public async Task A_field_in_more_indexes_costs_proportionally_more_entries()
    {
        var one = await Load(arrayIndexes: 1);
        var two = await Load(arrayIndexes: 2);

        two.IndexEntries.Should().Be(one.IndexEntries + (100 * 4),
            "a second array index over four elements writes four more entries per document");

        static async Task<LoadReport> Load(int arrayIndexes)
        {
            var catalog = new StowCatalog();
            catalog.DeclareBox("articles", IdSpec);
            catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
            catalog.DeclareIndex("by_article", "articles", [new FieldSpec(FieldType.Long, Path: "article")]);
            for (var i = 0; i < arrayIndexes; i++)
            {
                catalog.DeclareIndex($"by_category{i}", "articles", [new FieldSpec(FieldType.String, Path: "category")], isArray: true);
            }

            var docs = Multi(100, 4, arrayIndexes);
            return await new BulkLoader(new RecordingWriter())
                .LoadAsync("articles", catalog.Snapshot(), docs, CancellationToken.None);
        }

        static async IAsyncEnumerable<SourceDocument> Multi(int count, int categories, int arrayIndexes)
        {
            for (var i = 0; i < count; i++)
            {
                var entries = new Dictionary<string, IReadOnlyList<IndexEntry>>(StringComparer.Ordinal)
                {
                    ["by_site"] = [IndexEntry.Of(new TypedValue.IntValue(i % 7))],
                    ["by_article"] = [IndexEntry.Of(new TypedValue.LongValue(i))],
                };

                for (var a = 0; a < arrayIndexes; a++)
                {
                    entries[$"by_category{a}"] = Enumerable.Range(0, categories)
                        .Select(c => IndexEntry.Of(new TypedValue.StringValue($"c{c}")))
                        .ToList();
                }

                yield return new SourceDocument(new TypedValue.LongValue(i), new byte[32], entries);
                await Task.Yield();
            }
        }
    }

    /// <summary>
    /// 207 F1. Document count is not a
    /// memory bound when one document carries thousands of array elements. The bound is
    /// bytes.
    /// </summary>
    [Fact]
    public async Task Batches_are_bounded_by_bytes_not_by_document_count()
    {
        var (catalog, _) = Corpus();
        var writer = new RecordingWriter();
        var options = new BulkLoadOptions { MaxBatchBytes = 32 * 1024, MaxBatchMutations = int.MaxValue };
        var loader = new BulkLoader(writer, options);

        await loader.LoadAsync("articles", catalog.Snapshot(), Documents(200, categories: 8, bodyBytes: 2048), CancellationToken.None);

        writer.BatchSizes.Should().HaveCountGreaterThan(1, "the byte budget must have flushed more than once");
        writer.BatchSizes.Count.Should().BeLessThan(200, "a flush per document would mean the budget did nothing");
    }

    [Fact]
    public async Task A_large_body_is_split_across_two_families()
    {
        var (catalog, _) = Corpus();
        var writer = new RecordingWriter();
        var loader = new BulkLoader(writer);

        var report = await loader.LoadAsync(
            "articles",
            catalog.Snapshot(),
            Documents(10, categories: 1, bodyBytes: DocumentCodec.InlineBodyMaxBytes + 1),
            CancellationToken.None);

        report.DocumentEntries.Should().Be(20, "an overflowing body writes a marker and a payload");
        writer.PerFamily[Large].Should().Be(10);
        writer.PerFamily[Document].Should().Be(10);
    }

    [Fact]
    public async Task An_index_the_document_has_no_entry_for_is_simply_absent()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", IdSpec);
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.DeclareIndex("never_supplied", "articles", [new FieldSpec(FieldType.Long, Path: "article")]);

        var report = await new BulkLoader(new RecordingWriter())
            .LoadAsync("articles", catalog.Snapshot(), Sparse(), CancellationToken.None);

        report.IndexEntries.Should().Be(5, "five documents, one supplied index each");

        static async IAsyncEnumerable<SourceDocument> Sparse()
        {
            for (var i = 0; i < 5; i++)
            {
                yield return new SourceDocument(
                    new TypedValue.LongValue(i),
                    new byte[8],
                    new Dictionary<string, IReadOnlyList<IndexEntry>>(StringComparer.Ordinal)
                    {
                        ["by_site"] = [IndexEntry.Of(new TypedValue.IntValue(i))],
                    });
                await Task.Yield();
            }
        }
    }

    [Fact]
    public async Task A_body_load_builds_entries_through_the_extractor()
    {
        var (catalog, _) = Corpus(arrayIndexes: 0);
        var writer = new RecordingWriter();
        var report = await new BulkLoader(writer).LoadBodiesAsync(
            "articles",
            catalog.Snapshot(),
            Bodies(),
            CancellationToken.None);

        report.Documents.Should().Be(1);
        writer.PerFamily[Index].Should().Be(2, "the present field and the absent marker are both entries");

        static async IAsyncEnumerable<DocumentBody> Bodies()
        {
            yield return new DocumentBody(
                new TypedValue.LongValue(1),
                System.Text.Encoding.UTF8.GetBytes("""{"site":4}"""));
            await Task.CompletedTask;
        }
    }
}

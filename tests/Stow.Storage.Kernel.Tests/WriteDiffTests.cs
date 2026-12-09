using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using Stow.Layout.Writes;
using FluentAssertions;
using Xunit;
using Stow.Layout;

namespace Stow.Storage.Kernel.Tests;

/// <summary>
/// 218 R3: an update writes only what changed. Each change kind writes exactly the predicted
/// document and index mutations, across small, medium and 41 788-element arrays.
/// Correctness only: no timing. The store's write rate is not under test here.
/// </summary>
public sealed class WriteDiffTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(1_188)]
    [InlineData(41_788)]
    public async Task Each_change_kind_writes_only_the_entries_that_changed(int elements)
    {
        foreach (var kind in new[] { "unindexed", "scalar", "array-add", "array-change" })
        {
            var (oldBody, newBody, deletes, puts) = Change(kind, elements);
            await using var box = Open();
            await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", oldBody), CancellationToken.None);
            await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", newBody), CancellationToken.None);
            box.Database.LastBatchMutations.Should().Be(
                Predict(System.Text.Encoding.UTF8.GetByteCount(oldBody), System.Text.Encoding.UTF8.GetByteCount(newBody), deletes, puts),
                $"{kind} at {elements} elements");
        }
    }

    [Fact]
    public async Task Adding_one_element_to_a_41788_element_array_writes_one_index_entry()
    {
        await using var box = Open();
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", Body(1, 41_788, "set")), CancellationToken.None);
        box.Database.LastBatchMutations.Should().Be(Predict(0, System.Text.Encoding.UTF8.GetByteCount(Body(1, 41_788, "set")), 0, 41_788 + 1));
        await box.Writer.SaveAsync("articles", new SaveDocumentRequest("a", Body(1, 41_789, "set")), CancellationToken.None);
        box.Database.LastBatchMutations.Should().Be(3, "the document stub, its overflow body, and one new element entry");
    }

    private static int Predict(int oldLength, int newLength, int deletes, int puts)
    {
        // The document put. The sequence is reserved in blocks outside the batch (218 K4).
        var count = 1;
        if (newLength > DocumentCodec.InlineBodyMaxBytes)
        {
            count++;
        }

        if (oldLength > DocumentCodec.InlineBodyMaxBytes && newLength <= DocumentCodec.InlineBodyMaxBytes)
        {
            count++;
        }

        return count + deletes + puts;
    }

    private static (string Old, string New, int Deletes, int Puts) Change(string kind, int elements) => kind switch
    {
        "unindexed" => (Body(1, elements, "a"), Body(1, elements, "b"), 0, 0),
        "scalar" => (Body(1, elements, "a"), Body(2, elements, "a"), 1, 1),
        "array-add" => (Body(1, elements, "a"), Body(1, elements + 1, "a"), 0, 1),
        "array-change" => (Body(1, elements, "a"), Body(1, elements, "a", changedAt: 0), 1, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Body(int site, int elements, string note, int changedAt = -1)
    {
        var builder = new StringBuilder(elements * 2 + 64);
        builder.Append("{\"site\":").Append(site).Append(",\"note\":\"").Append(note).Append("\",\"categories\":[");
        for (var i = 0; i < elements; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(i == changedAt ? i + 1_000_000 : i);
        }

        builder.Append("]}");
        return builder.ToString();
    }

    private static Box Open()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.DeclareIndex("by_categories", "articles", [new FieldSpec(FieldType.Int, Path: "categories", IsArray: true)]);
        var host = KernelHost.Open();
        return new Box(host, new DocumentWriter(host.Database, host.Bind(catalog)));
    }

    private sealed class Box : IAsyncDisposable
    {
        private readonly KernelHost _host;

        public Box(KernelHost host, DocumentWriter writer)
        {
            _host = host;
            Writer = writer;
        }

        public KernelDatabase Database => _host.Database;
        public DocumentWriter Writer { get; }

        public ValueTask DisposeAsync() => _host.DisposeAsync();
    }
}

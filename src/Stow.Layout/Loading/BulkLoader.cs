using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Writes;

namespace Stow.Layout.Loading;

/// <summary>One index entry of one document: its key values and its covered values.</summary>
public sealed record IndexEntry(IReadOnlyList<TypedValue> Key, IReadOnlyList<TypedValue> Covered)
{
    public static IndexEntry Of(params TypedValue[] key) => new(key, []);
}

/// <summary>
/// A document, already projected. <b>Projection is not this spec's</b> — turning a JSON
/// body into slot values is the surface's job (208). The loader takes the result, which is
/// what keeps the layout testable without a parser.
/// <para>A scalar index contributes one entry; an array index one per element.</para>
/// </summary>
/// <summary>A document the extractor projects. The caller does not build entries.</summary>
public readonly record struct DocumentBody(TypedValue Id, byte[] Body);

public sealed record SourceDocument(
    TypedValue Id,
    byte[] Body,
    IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> Entries);

/// <summary>
/// 207 D1/D2 — what a load cost. <see cref="Amplification"/> is the figure the spec
/// required be recorded <b>even if it is bad</b>: a field in <i>k</i> indexes is encoded and
/// written <i>k</i> times, because every index entry carries its own copy of the key.
/// </summary>
public sealed record LoadReport(
    long Documents,
    long DocumentEntries,
    long IndexEntries,
    long Bytes,
    int Batches,
    TimeSpan Elapsed)
{
    public double Amplification =>
        Documents == 0 ? 0 : (DocumentEntries + IndexEntries) / (double)Documents;

    public override string ToString() =>
        $"{Documents} documents, {IndexEntries} index entries, amplification {Amplification:F2}x, "
        + $"{Bytes} bytes in {Batches} batches, {Elapsed.TotalSeconds:F1}s";
}

public sealed record BulkLoadOptions
{
    /// <summary>
    /// Paging is bounded by <b>bytes, not document count</b>: document count is not a
    /// memory bound when one document carries thousands of array elements.
    /// </summary>
    public long MaxBatchBytes { get; init; } = 8L * 1024 * 1024;

    /// <summary>A second bound, so a pathological run of tiny documents still flushes.</summary>
    public int MaxBatchMutations { get; init; } = 20_000;
}

/// <summary>
/// 207 R6 — populates a stow_box and its declared indexes.
/// <para>
/// <b>This is not a write path, and the boundary is hard.</b> It rebuilds wholesale. There
/// is no incremental index maintenance, no durability policy, no backpressure, no crash
/// recovery, no CAS, and no atomicity guarantee to any caller. <b>Spec 214 owns all of
/// that.</b> If this class grows any of them, it has become 214's problem and must stop.
/// </para>
/// <para>
/// It exists because 210 verifies against the real corpus and 213 benchmarks against it,
/// and nothing between 206 and 210 said how a document reaches the store —
/// <i>a layout you cannot write is a layout you cannot verify</i>.
/// </para>
/// </summary>
public sealed class BulkLoader
{
    private readonly IOrderedWriter _writer;
    private readonly BulkLoadOptions _options;

    public BulkLoader(IOrderedWriter writer, BulkLoadOptions? options = null)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _options = options ?? new BulkLoadOptions();
    }

    /// <summary>
    /// Loads bodies. Entries come from <see cref="DocumentExtractor"/>, not from the caller.
    /// </summary>
    public async Task<LoadReport> LoadBodiesAsync(
        string box,
        CatalogSnapshot catalog,
        IAsyncEnumerable<DocumentBody> documents,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(documents);
        var definition = catalog.Box(box);
        var indexes = new List<IndexDefinition>(catalog.IndexesOf(box));
        var watch = Stopwatch.StartNew();
        var write = new OrderedWrite();
        long docs = 0, docEntries = 0, indexEntries = 0, bytes = 0;
        var batches = 0;

        await foreach (var document in documents.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extracted = DocumentExtractor.Extract(document.Body, indexes);
            docEntries += StageExtracted(write, definition, indexes, document.Id, document.Body, extracted);
            indexEntries += Count(extracted);
            docs++;
            if (write.Bytes >= _options.MaxBatchBytes || write.Count >= _options.MaxBatchMutations)
            {
                bytes += write.Bytes;
                batches++;
                await _writer.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
                write = new OrderedWrite();
            }
        }

        if (write.Count > 0)
        {
            bytes += write.Bytes;
            batches++;
            await _writer.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
        }

        watch.Stop();
        return new LoadReport(docs, docEntries, indexEntries, bytes, batches, watch.Elapsed);
    }

    /// <summary>
    /// Test fixtures only. A load takes a body and the extractor builds the entries (218 R1.6).
    /// </summary>
    [Obsolete("Test fixtures only. A load takes a body and the extractor builds the entries (218 R1.6).")]
    public async Task<LoadReport> LoadAsync(
        string box,
        CatalogSnapshot catalog,
        IAsyncEnumerable<SourceDocument> documents,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(documents);

        var definition = catalog.Box(box);
        var indexes = new List<IndexDefinition>(catalog.IndexesOf(box));
        var watch = Stopwatch.StartNew();
        var write = new OrderedWrite();
        long docs = 0, docEntries = 0, indexEntries = 0, bytes = 0;
        var batches = 0;

        await foreach (var document in documents.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            docEntries += StageDocument(write, definition, document);
            indexEntries += StageIndexes(write, definition, indexes, document);
            docs++;

            if (write.Bytes >= _options.MaxBatchBytes || write.Count >= _options.MaxBatchMutations)
            {
                bytes += write.Bytes;
                batches++;
                await _writer.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
                write = new OrderedWrite();
            }
        }

        if (write.Count > 0)
        {
            bytes += write.Bytes;
            batches++;
            await _writer.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
        }

        watch.Stop();
        return new LoadReport(docs, docEntries, indexEntries, bytes, batches, watch.Elapsed);
    }

    private static int StageExtracted(
        OrderedWrite write,
        BoxDefinition box,
        List<IndexDefinition> indexes,
        TypedValue id,
        byte[] body,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> extracted)
    {
        var key = LayoutKeys.DocumentKey(box.IdSpec, id);
        var documentEntries = 1;
        if (body.Length <= DocumentCodec.InlineBodyMaxBytes)
        {
            write.Put(box.BoxId, key, DocumentCodec.EncodeInline(1, 0, body));
        }
        else
        {
            write.Put(box.BoxId, key, DocumentCodec.EncodeStub(1, 0));
            write.Put(box.BoxId, LayoutKeys.LargeKey(key), body);
            documentEntries = 2;
        }

        foreach (var index in indexes)
        {
            if (!extracted.TryGetValue(index.Name, out var entries))
            {
                continue;
            }

            foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, id, entries))
            {
                write.Put(box.BoxId, encoded.Key, encoded.Value);
            }
        }

        return documentEntries;
    }

    private static long Count(IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> extracted)
    {
        long count = 0;
        foreach (var entries in extracted.Values)
        {
            count += entries.Count;
        }

        return count;
    }

    private static int StageDocument(OrderedWrite write, BoxDefinition box, SourceDocument document)
    {
        var key = LayoutKeys.DocumentKey(box.IdSpec, document.Id);
        if (document.Body.Length <= DocumentCodec.InlineBodyMaxBytes)
        {
            var inline = new byte[document.Body.Length + 1];
            inline[0] = DocumentCodec.Inline;
            document.Body.CopyTo(inline, 1);
            write.Put(box.BoxId, key, inline);
            return 1;
        }

        write.Put(box.BoxId, key, [DocumentCodec.Overflow]);
        write.Put(box.BoxId, LayoutKeys.LargeKey(key), document.Body);
        return 2;
    }

    private static long StageIndexes(
        OrderedWrite write,
        BoxDefinition box,
        List<IndexDefinition> indexes,
        SourceDocument document)
    {
        long staged = 0;
        foreach (var index in indexes)
        {
            if (!document.Entries.TryGetValue(index.Name, out var entries))
            {
                continue;
            }

            foreach (var entry in entries)
            {
                var key = LayoutKeys.IndexKey(index.IndexId, index.Key, box.IdSpec, entry.Key, document.Id);
                var value = index.Covered.Count == 0
                    ? []
                    : OrderPreservingEncoder.Encode(Specs(index.Covered), Values(entry.Covered));
                write.Put(box.BoxId, key, value);
                staged++;
            }
        }

        return staged;
    }

    private static FieldSpec[] Specs(IReadOnlyList<FieldSpec> source)
    {
        var copy = new FieldSpec[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            copy[i] = source[i];
        }

        return copy;
    }

    private static TypedValue[] Values(IReadOnlyList<TypedValue> source)
    {
        var copy = new TypedValue[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            copy[i] = source[i];
        }

        return copy;
    }
}

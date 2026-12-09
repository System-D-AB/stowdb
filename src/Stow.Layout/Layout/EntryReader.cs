using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;

namespace Stow.Layout.Layout;

/// <summary>What one index entry yielded, and whether the body had to be read.</summary>
public sealed record ReadRow(TypedValue Id, TypedValue[] KeyValues, TypedValue[] Covered, byte[]? Body);

/// <summary>
/// 207 R2 — reads index entries, and fetches a document body <b>only</b> when the declared
/// covering does not answer the query.
/// <para>
/// This is the largest lever in the system, and the reason it is worth its own type: on
/// StowDB's production corpus <c>_count</c> is <b>11 ms</b> where the page is <b>77 ms</b>,
/// so ~86 % of a query is body fetch and decode. A better plan attacks the other 14 %.
/// Covering attacks the 86 %.
/// </para>
/// </summary>
public sealed class EntryReader
{
    private readonly IOrderedStore _documents;
    private readonly IOrderedStore _largeDocuments;

    public EntryReader(IOrderedStore documents, IOrderedStore largeDocuments)
    {
        _documents = documents ?? throw new ArgumentNullException(nameof(documents));
        _largeDocuments = largeDocuments ?? throw new ArgumentNullException(nameof(largeDocuments));
    }

    /// <summary>
    /// <paramref name="needsBody"/> is the planner's question, not the reader's guess. When
    /// it is false the document store is never touched — which is what 207 C3 asserts by
    /// counting reads rather than by timing.
    /// </summary>
    public async ValueTask<ReadRow> ReadAsync(
        IndexDefinition index,
        BoxDefinition box,
        byte[] key,
        byte[] value,
        bool needsBody,
        CancellationToken cancellationToken)
    {
        var entry = index.IsUnique
            ? LayoutKeys.ReadUniqueIndexKey(key, index.Key, box.IdSpec, value)
            : LayoutKeys.ReadIndexKey(key, index.Key, box.IdSpec);
        var covered = index.IsUnique || index.Covered.Count == 0 || value.Length == 0
            ? []
            : OrderPreservingEncoder.Decode(value, Specs(index.Covered));

        if (!needsBody)
        {
            return new ReadRow(entry.Id, entry.KeyValues, covered, null);
        }

        var body = await BodyAsync(box, entry.Id, cancellationToken).ConfigureAwait(false);
        return new ReadRow(entry.Id, entry.KeyValues, covered, body);
    }

    /// <summary>
    /// One Get for the document; a second, under the overflow tag, only when the body actually overflowed
    /// (207 A4). That is the whole cost of the inline/overflow split on the read side.
    /// </summary>
    public async ValueTask<byte[]?> BodyAsync(
        BoxDefinition box,
        TypedValue id,
        CancellationToken cancellationToken)
    {
        var key = LayoutKeys.DocumentKey(box.IdSpec, id);
        var stored = await _documents.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (stored is null || stored.Length == 0)
        {
            return null;
        }

        var header = DocumentCodec.Inspect(stored);
        if (!header.Overflow)
        {
            return header.Body;
        }

        return await _largeDocuments.GetAsync(LayoutKeys.LargeKey(key), cancellationToken).ConfigureAwait(false);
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
}

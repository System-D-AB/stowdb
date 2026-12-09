using System;
using System.Collections.Generic;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;

namespace Stow.Layout.Writes;

/// <summary>The bytes the writer puts and the bytes the audit expects. One function, so they cannot drift.</summary>
public static class IndexEntryCodec
{
    public readonly record struct Encoded(string Hex, byte[] Key, byte[] Value);

    public static List<Encoded> Materialise(
        IndexDefinition index,
        FieldSpec idSpec,
        TypedValue id,
        IReadOnlyList<IndexEntry> entries)
    {
        var encoded = new List<Encoded>(entries.Count);
        foreach (var entry in entries)
        {
            var key = index.IsUnique
                ? LayoutKeys.UniqueIndexKey(index.IndexId, index.Key, entry.Key)
                : LayoutKeys.IndexKey(index.IndexId, index.Key, idSpec, entry.Key, id);
            var value = index.IsUnique
                ? OrderPreservingEncoder.Encode([idSpec], [id])
                : index.Covered.Count == 0
                    ? []
                    : OrderPreservingEncoder.Encode(Specs(index.Covered), Specs(entry.Covered));
            encoded.Add(new Encoded(Convert.ToHexString(key), key, value));
        }

        return encoded;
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

    private static TypedValue[] Specs(IReadOnlyList<TypedValue> source)
    {
        var copy = new TypedValue[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            copy[i] = source[i];
        }

        return copy;
    }
}

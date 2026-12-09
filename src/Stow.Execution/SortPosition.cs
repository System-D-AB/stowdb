using System;
using System.Collections.Generic;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Loading;
using Stow.Layout.Writes;

namespace Stow.Execution;

/// <summary>
/// algebra.md § 3: a document's position in a query's total order, and the continuation token that
/// names it (229 R12.6).
/// <list type="bullet">
/// <item><b>Id order</b>: the token is the last id, as StowDB has always returned it.</item>
/// <item><b>Field order</b>: the token is <c>v1.{sort key}.{id}</c>, where the sort key is the field's value
/// encoded ascending (so bytes compare in algebra § 2's order: Absent &lt; Null &lt; values). An id alone does not
/// identify a position under a field sort, so it is never used as one.</item>
/// </list>
/// </summary>
public static class SortPosition
{
    private const string FieldTokenPrefix = "v1.";

    /// <summary>
    /// The sort key of a document for <paramref name="path"/>: the value algebra § 2 gives the declared field,
    /// encoded ascending. The field's declaration comes from any ready or building index of the stow_box that
    /// names the path.
    /// </summary>
    public static byte[] KeyOf(byte[] body, string path, BoxDefinition box, CatalogSnapshot catalog)
    {
        var spec = FieldOf(path, box, catalog) with { Direction = SortDirection.Ascending };
        if (spec.IsArray)
        {
            throw new InvalidOperationException($"'{path}' is an array; sort needs a scalar field (algebra § 3).");
        }

        var probe = new IndexDefinition("sort", 0, box.Name, [spec], [], false);
        var value = DocumentExtractor.Extract(body, [probe])["sort"][0].Key[0];

        // algebra.md § 3, sort ranks: under sort, missing and null are one rank, "no value".
        return OrderPreservingEncoder.Encode([spec], [value is TypedValue.NullValue ? TypedValue.Absent : value]);
    }

    public static string Token(Algebra.SortKey? sort, TypedValue id, byte[]? sortKey) =>
        IsIdOrder(sort)
            ? DocumentIds.Format(id)
            : FieldTokenPrefix + Convert.ToHexString(sortKey ?? throw new ArgumentNullException(nameof(sortKey))) + "." + DocumentIds.Format(id);

    /// <summary>Reads a token produced by <see cref="Token"/> for the same query shape.</summary>
    public static (byte[]? SortKey, string Id) Parse(string token, Algebra.SortKey? sort)
    {
        if (IsIdOrder(sort))
        {
            return (null, token);
        }

        if (!token.StartsWith(FieldTokenPrefix, StringComparison.Ordinal))
        {
            throw new FormatException($"Continuation '{token}' does not name a position under a sort on '{sort!.Path}'.");
        }

        var rest = token[FieldTokenPrefix.Length..];
        var dot = rest.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            throw new FormatException($"Continuation '{token}' is not a position.");
        }

        return (Convert.FromHexString(rest[..dot]), rest[(dot + 1)..]);
    }

    public static bool IsIdOrder(Algebra.SortKey? sort) => sort is null || sort.Path == "id";

    private static FieldSpec FieldOf(string path, BoxDefinition box, CatalogSnapshot catalog)
    {
        foreach (var index in catalog.IndexesOf(box.Name))
        {
            foreach (var field in index.Key)
            {
                if (string.Equals(field.Path, path, StringComparison.Ordinal))
                {
                    return field;
                }
            }
        }

        throw new InvalidOperationException($"'{path}' is in no relation: no index declares it (algebra § 1).");
    }
}

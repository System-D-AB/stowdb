using System;

namespace Stow.Engine;

/// <summary>
/// Catalog tokens for <c>stow_index_field.collation</c> (spec 034).
/// Case-insensitive equality is fold-at-write: the index entry holds the folded bytes, compared as binary.
/// </summary>
public static class IndexCollation
{
    public const string Binary = "BINARY";
    public const string FoldInvariant = "FOLD_INVARIANT";

    public static bool IsFoldInvariant(string collation) =>
        string.Equals(collation, FoldInvariant, StringComparison.OrdinalIgnoreCase);

    public static bool IsKnownToken(string collation) =>
        string.Equals(collation, Binary, StringComparison.OrdinalIgnoreCase)
        || string.Equals(collation, FoldInvariant, StringComparison.OrdinalIgnoreCase);

    public static string Canonical(string collation)
    {
        if (string.IsNullOrWhiteSpace(collation))
        {
            return Binary;
        }

        if (string.Equals(collation, FoldInvariant, StringComparison.OrdinalIgnoreCase))
        {
            return FoldInvariant;
        }

        if (string.Equals(collation, Binary, StringComparison.OrdinalIgnoreCase))
        {
            return Binary;
        }

        throw new CollationNotSupportedException(collation);
    }

    /// <summary>Whether the declared type is <c>string</c> (spec 011 R3.2: one name, no aliases; a missing type is a string).</summary>
    public static bool IsStringDeclaredType(string declaredType, bool isArray) =>
        string.IsNullOrEmpty(declaredType) || declaredType == IndexFieldTypes.String;

    /// <summary>Invariant fold used on write and on query bind. Never culture-sensitive.</summary>
    public static string Fold(string value) =>
        value == null ? null : value.ToLowerInvariant();
}

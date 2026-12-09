using System;

namespace Stow.Layout.Encoding;

/// <summary>
/// Spec 034 collation tokens. Crystal cannot reference <c>Stow.*</c>, so this is a copy.
/// <see cref="Fold"/> is a byte-for-byte copy of
/// <c>Stow.Engine/Engine/IndexCollation.Fold</c> (<c>ToLowerInvariant</c>).
/// It is a contract: changing it changes every fold-invariant key, which is an
/// <see cref="EncoderVersion"/> bump and a rebuild, not a silent drift.
/// </summary>
public static class TextCollation
{
    public const string Binary = "BINARY";
    public const string FoldInvariant = "FOLD_INVARIANT";

    /// <summary>Published wire cap. Crystal may raise it; it must not lower it.</summary>
    public const int IgnoreCaseSlotMaxBytes = 255;

    public static bool IsFoldInvariant(string collation) =>
        string.Equals(collation, FoldInvariant, StringComparison.OrdinalIgnoreCase);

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

    /// <summary>
    /// Copy of <c>Stow.Engine/Engine/IndexCollation.Fold</c>.
    /// Applied on write and on the query side, before encoding.
    /// </summary>
    public static string Fold(string value) =>
        value.ToLowerInvariant();
}

/// <summary>
/// Running encoder identity. Lives in the index catalog entry, not in each key.
/// The fold in <see cref="TextCollation.Fold"/> is part of this number (205 C4c).
/// </summary>
public static class EncoderVersion
{
    public const int Current = 1;

    public static void RequireMatch(string indexName, int storedVersion, int runningVersion = Current)
    {
        if (storedVersion == runningVersion)
        {
            return;
        }

        throw new EncoderMismatchException(
            $"index '{indexName}' was built with encoder v{storedVersion}, this build writes v{runningVersion}; rebuild required");
    }
}

/// <summary>NaN and anything else that has no total order. Refused at write time.</summary>
public sealed class NotEncodableException : Exception
{
    public NotEncodableException(string message)
        : base(message)
    {
    }
}

/// <summary>A catalog token other than <c>BINARY</c> or <c>FOLD_INVARIANT</c>.</summary>
public sealed class CollationNotSupportedException : Exception
{
    public string Collation { get; }

    public CollationNotSupportedException(string collation)
        : base($"Collation '{collation}' is not supported. Case-insensitive indexes use ignoreCase: true (invariant fold into OCTETS slots). UNICODE_CI / culture tags are refused.")
    {
        Collation = collation;
    }
}

/// <summary>
/// The index was built with a different encoder. Reading it would return wrong rows
/// without throwing, so the read is refused and the remedy is a rebuild.
/// </summary>
public sealed class EncoderMismatchException : Exception
{
    public EncoderMismatchException(string message)
        : base(message)
    {
    }
}

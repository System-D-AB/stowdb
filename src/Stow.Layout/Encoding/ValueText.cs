using System;
using System.Globalization;

namespace Stow.Layout.Encoding;

/// <summary>
/// Spec 011 R2.4, R2.5: the text forms of a timestamp and a Guid, shared by the write path (the extractor) and the
/// query path (the translator) so a stored value and a compared one are read alike. The reference evaluator keeps
/// its own copy of the rule: the definition shares no code with what it judges (algebra.md § 6).
/// </summary>
public static class ValueText
{
    // ISO-8601 with a date, a time and a designator: Z or a numeric offset. A time without one names no instant.
    private static readonly string[] UtcForms = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];
    private static readonly string[] OffsetForms = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"];

    /// <summary>The instant <paramref name="text"/> names, in UTC; false for any text that names none.</summary>
    public static bool TryParseInstant(string? text, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (DateTimeOffset.TryParseExact(text, UtcForms, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var zulu)
            || DateTimeOffset.TryParseExact(text, OffsetForms, CultureInfo.InvariantCulture, DateTimeStyles.None, out zulu))
        {
            utc = zulu.UtcDateTime;
            return true;
        }

        return false;
    }

    /// <summary>A Guid in any standard spelling (32 hex, hyphenated, braced or parenthesised; any letter case).</summary>
    public static bool TryParseGuid(string? text, out Guid guid) => Guid.TryParse(text, out guid);

    public const string InstantRemedy =
        "Write an instant in ISO-8601 with Z or an offset, for example \"2026-10-24T10:00:00Z\" or \"2026-10-24T12:00:00+02:00\".";
}

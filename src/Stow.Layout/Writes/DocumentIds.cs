using System;
using System.Globalization;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;

namespace Stow.Layout.Writes;

/// <summary>
/// 229 D1. The one place an id's text becomes a key value and back. The writer, the reader, the scan and
/// (229 G) the executor all use it, so one id is spelled one way everywhere: a Guid in <c>N</c> or <c>D</c>
/// form is the same document, and is always written back as 32 lowercase hex characters (D27.1).
/// <para>
/// Guid keys are encoded big-endian, so they sort in the id's text order, which for UUIDv7 is creation
/// order: the same order StowDB's current engine returns.
/// </para>
/// </summary>
public static class DocumentIds
{
    public const int DefaultMaxStringIdBytes = 255;

    public static TypedValue Parse(string text, BoxDefinition box)
    {
        ArgumentNullException.ThrowIfNull(box);
        switch (box.IdSpec.Type)
        {
            case FieldType.Guid:
                if (string.IsNullOrWhiteSpace(text) || !Guid.TryParse(text, out var guid))
                {
                    throw new InvalidIdException(
                        $"The value '{text}' is not a valid UUID/Guid ID.",
                        "Provide a valid 32-character hex UUIDv7 string (e.g. \"018f...\") for boxes with Guid primary keys.");
                }

                return new TypedValue.GuidValue(guid);

            case FieldType.Long:
                if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    throw new InvalidIdException(
                        $"The value '{text}' is not a valid 64-bit integer ID.",
                        "Provide a valid 64-bit integer for boxes with Long primary keys.");
                }

                return new TypedValue.LongValue(number);

            case FieldType.String:
                var max = box.StringIdLength ?? DefaultMaxStringIdBytes;
                var bytes = string.IsNullOrEmpty(text) ? 0 : global::System.Text.Encoding.UTF8.GetByteCount(text);
                if (bytes == 0 || bytes > max)
                {
                    throw new InvalidIdException(
                        $"The id '{text}' is {bytes} bytes; box '{box.Name}' takes string ids of 1 to {max} bytes.",
                        $"Use an id of at most {max} UTF-8 bytes.");
                }

                return new TypedValue.StringValue(text);

            default:
                throw new InvalidIdException($"Box '{box.Name}' has id type {box.IdSpec.Type}, which is not a document id.", null);
        }
    }

    public static string Format(TypedValue id) => id switch
    {
        TypedValue.GuidValue guid => guid.Value.ToString("N"),
        TypedValue.LongValue number => number.Value.ToString(CultureInfo.InvariantCulture),
        TypedValue.IntValue number => number.Value.ToString(CultureInfo.InvariantCulture),
        TypedValue.StringValue text => text.Value,
        _ => throw new InvalidIdException($"{id} is not a document id.", null),
    };
}

/// <summary>An id that does not fit its stow_box's id type. The adapter reports it as StowDB's invalid-parameter refusal.</summary>
public sealed class InvalidIdException : Exception
{
    public InvalidIdException(string message, string? remedy)
        : base(message)
    {
        Remedy = remedy;
    }

    public string? Remedy { get; }
}

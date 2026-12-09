using System;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// Turns the text in a URL or a JSON field into a <see cref="StowId"/> (spec 010 R1.1, R1.2).
///
/// Every document id is a UUIDv7: any standard UUID spelling is accepted (hyphenated, braced, upper-case, the 32-hex
/// form) and stored canonically, and anything else is refused. There is no per-stow_box id type, so nothing about the
/// stow_box changes how the text is read.
///
/// On the wire an id is always a JSON string: JSON has no UUID type, so a client in any language sends the same bytes.
/// </summary>
public static class DocumentId
{
    public const string Remedy = "Use Guid.CreateVersion7(), or leave the id empty to have one made.";

    /// <summary>
    /// Parses <paramref name="text"/>. Throws <see cref="InvalidParameterException"/>, surfacing as
    /// <c>400 invalid_parameter</c>, when it is not a UUIDv7: storing it would create a document nobody can address the
    /// same way twice.
    /// </summary>
    public static StowId Parse(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            throw new InvalidParameterException("A document id is required.", field: "id", remedy: Remedy);
        }

        if (!Guid.TryParse(text, out var guid))
        {
            throw new InvalidParameterException(
                $"'{text}' is not a valid id. A StowDB id is a UUIDv7, for example '0193a1b2c3d47e5f8a9b0c1d2e3f4a5b'.",
                field: "id", remedy: Remedy);
        }

        if (!StowId.IsUuidV7(guid))
        {
            throw new InvalidParameterException(
                $"'{text}' is a UUID but not version 7. A StowDB id is always a UUIDv7.", field: "id", remedy: Remedy);
        }

        return StowId.From(guid);
    }
}

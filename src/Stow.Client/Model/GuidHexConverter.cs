using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Client;

/// <summary>
/// Handles serialization and deserialization of Guids to/from the canonical D27.1 32-character
/// lowercase unhyphenated hex format ("N" format), while accepting any valid UUID format on read.
/// </summary>
public sealed class GuidHexConverter : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var str = reader.GetString();
            if (string.IsNullOrEmpty(str)) return Guid.Empty;
            if (Guid.TryParse(str, out var g)) return g;
        }

        throw new JsonException($"The JSON value could not be converted to System.Guid.");
    }

    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString("N"));
    }
}

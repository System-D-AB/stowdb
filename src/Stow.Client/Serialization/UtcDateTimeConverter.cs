using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Client.Serialization;

/// <summary>
/// The fixed rule for <see cref="DateTime"/> (spec 010 R4.5): an instant is written in UTC with <c>Z</c>. A value of kind
/// Local is converted; a value of kind Unspecified has no time zone, and guessing one is how an instant moves by hours,
/// so it is refused. <see cref="DateTime.MinValue"/> and <see cref="DateTime.MaxValue"/> are sentinels, not instants, and
/// are written as UTC. Reading refuses text without an offset for the same reason.
/// </summary>
internal sealed class UtcDateTimeConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        if (text is null || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
        {
            throw new JsonException($"'{text}' is not an ISO-8601 instant.");
        }

        if (value.Kind == DateTimeKind.Unspecified && value != DateTime.MinValue && value != DateTime.MaxValue)
        {
            throw new JsonException($"'{text}' has no offset. An instant is stored with 'Z' or an offset (spec 010 R4.5).");
        }

        return DateTime.SpecifyKind(value.Kind == DateTimeKind.Unspecified ? value : value.ToUniversalTime(), DateTimeKind.Utc);
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        if (value == DateTime.MinValue || value == DateTime.MaxValue)
        {
            writer.WriteStringValue(DateTime.SpecifyKind(value, DateTimeKind.Utc));
            return;
        }

        if (value.Kind == DateTimeKind.Unspecified)
        {
            throw new JsonException(
                "A DateTime of kind Unspecified has no time zone and cannot be stored as an instant. Set its Kind to Utc or "
                + "Local, or use DateTimeOffset (spec 010 R4.5).");
        }

        writer.WriteStringValue(value.ToUniversalTime());
    }
}

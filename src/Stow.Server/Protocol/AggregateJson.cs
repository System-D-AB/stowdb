using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// 230 R2.3–R2.4: an aggregate's answer as JSON. Keys keep their declared type: strings, numbers in their shortest
/// exact form, booleans, timestamps as ISO 8601 UTC, guids as 32 lowercase hex (D27.1), and <c>null</c> for no value.
/// </summary>
public static class AggregateJson
{
    public static byte[] Write(AggregateResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("aggregate", Name(result.Operation));
            writer.WriteString("field", result.Field);
            switch (result.Operation)
            {
                case AggregateOperation.GroupBy:
                    writer.WriteStartArray("groups");
                    foreach (var group in result.Groups)
                    {
                        writer.WriteStartObject();
                        writer.WritePropertyName("key");
                        WriteValue(writer, group.Key);
                        writer.WriteNumber("count", group.Count);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    break;
                case AggregateOperation.Distinct:
                    writer.WriteStartArray("values");
                    foreach (var value in result.Values)
                    {
                        WriteValue(writer, value);
                    }

                    writer.WriteEndArray();
                    break;
                default:
                    writer.WritePropertyName("value");
                    WriteValue(writer, result.Value);
                    break;
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    public static string Name(AggregateOperation operation) => operation switch
    {
        AggregateOperation.GroupBy => "groupBy",
        AggregateOperation.Distinct => "distinct",
        AggregateOperation.Min => "min",
        _ => "max",
    };

    public static void WriteValue(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case decimal number:
                // The shortest exact form: 1500.00 is written 1500, 0.10 as 0.1.
                writer.WriteRawValue(Shortest(number));
                break;
            case DateTime timestamp:
                writer.WriteStringValue(DateTime.SpecifyKind(timestamp.ToUniversalTime(), DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture));
                break;
            case Guid guid:
                writer.WriteStringValue(guid.ToString("N"));
                break;
            case long whole:
                writer.WriteNumberValue(whole);
                break;
            case int small:
                writer.WriteNumberValue(small);
                break;
            case double real:
                writer.WriteNumberValue(real);
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    public static string Shortest(decimal number)
    {
        var text = number.ToString(CultureInfo.InvariantCulture);
        if (text.Contains('.', StringComparison.Ordinal))
        {
            text = text.TrimEnd('0').TrimEnd('.');
        }

        return text.Length == 0 || text == "-" ? "0" : text;
    }
}

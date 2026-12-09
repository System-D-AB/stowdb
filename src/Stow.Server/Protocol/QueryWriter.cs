#nullable enable

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// Spec 015 R4.1: writes a parsed <see cref="Stow.Engine.Query"/> back as canonical JSON
/// (<c>all</c>/<c>any</c>, shorthand, and operator-object forms). Inverse of <see cref="QueryParser"/> over canonical JSON.
/// </summary>
internal static class QueryWriter
{
    public static JsonElement ToCanonicalJson(Stow.Engine.Query query, string? rawAfter = null)
    {
        var utf8 = WriteUtf8(query, rawAfter);
        using var doc = JsonDocument.Parse(utf8);
        return doc.RootElement.Clone();
    }

    public static string ToCanonicalJsonString(Stow.Engine.Query query, string? rawAfter = null) =>
        Encoding.UTF8.GetString(WriteUtf8(query, rawAfter));

    private static byte[] WriteUtf8(Stow.Engine.Query query, string? rawAfter)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();

            if (query.Where is not null)
            {
                writer.WritePropertyName("where");
                WriteFilter(writer, query.Where);
            }

            if (query.Sort is { } sort)
            {
                writer.WritePropertyName("sort");
                writer.WriteStartObject();
                var dir = sort.Direction == SortDirection.Descending ? "desc" : "asc";
                if (sort.Path == "field")
                {
                    writer.WriteString("field", sort.Path);
                    writer.WriteString("direction", dir);
                }
                else
                {
                    writer.WriteString(sort.Path, dir);
                }
                writer.WriteEndObject();
            }

            writer.WriteNumber("take", query.Take);

            if (query.After is not null)
            {
                writer.WriteString("after", rawAfter ?? query.After);
            }

            if (query.Select is { } select)
            {
                writer.WriteStartArray("select");
                foreach (var s in select)
                {
                    writer.WriteStringValue(s);
                }
                writer.WriteEndArray();
            }

            if (query.Ids is { } ids)
            {
                writer.WriteStartArray("ids");
                foreach (var id in ids)
                {
                    WriteValue(writer, id);
                }
                writer.WriteEndArray();
            }

            if (query.Explain)
            {
                writer.WriteBoolean("explain", true);
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteFilter(Utf8JsonWriter writer, Filter filter)
    {
        switch (filter)
        {
            case Predicate p:
                WritePredicate(writer, p);
                break;

            case RangePredicate r:
                WriteRangePredicate(writer, r);
                break;

            case AllOf all:
                writer.WriteStartObject();
                writer.WriteStartArray("all");
                foreach (var child in all.Children)
                {
                    WriteFilter(writer, child);
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
                break;

            case AnyOf any:
                writer.WriteStartObject();
                writer.WriteStartArray("any");
                foreach (var child in any.Children)
                {
                    WriteFilter(writer, child);
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
                break;

            default:
                throw new InvalidOperationException($"Unsupported filter node '{filter.GetType().Name}'.");
        }
    }

    private static void WritePredicate(Utf8JsonWriter writer, Predicate p)
    {
        writer.WriteStartObject();

        var opName = OperatorName(p.Op);
        if (IsReservedFilterKey(p.Path))
        {
            writer.WriteString("field", p.Path);
            writer.WriteString("operator", opName);
            writer.WritePropertyName("value");
            WriteValue(writer, p.Value);
        }
        else if (p.Op == QueryOperator.Eq)
        {
            writer.WritePropertyName(p.Path);
            WriteValue(writer, p.Value);
        }
        else
        {
            writer.WritePropertyName(p.Path);
            writer.WriteStartObject();
            writer.WritePropertyName(opName);
            WriteValue(writer, p.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteRangePredicate(Utf8JsonWriter writer, RangePredicate r)
    {
        writer.WriteStartObject();

        if (IsReservedFilterKey(r.Path))
        {
            writer.WriteString("field", r.Path);
            writer.WriteString("operator", "range");
            WriteBounds(writer, r);
        }
        else
        {
            writer.WritePropertyName(r.Path);
            writer.WriteStartObject();
            WriteBounds(writer, r);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteBounds(Utf8JsonWriter writer, RangePredicate r)
    {
        if (r.Lower is { } lower)
        {
            writer.WritePropertyName(lower.Inclusive ? "gte" : "gt");
            WriteValue(writer, lower.Value);
        }

        if (r.Upper is { } upper)
        {
            writer.WritePropertyName(upper.Inclusive ? "lte" : "lt");
            WriteValue(writer, upper.Value);
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, QueryValue value)
    {
        switch (value)
        {
            case StringValue s:
                writer.WriteStringValue(s.Value);
                break;
            case NumberValue n:
                writer.WriteRawValue(AggregateJson.Shortest(n.Value));
                break;
            case BoolValue b:
                writer.WriteBooleanValue(b.Value);
                break;
            case ListValue list:
                writer.WriteStartArray();
                foreach (var item in list.Items)
                {
                    WriteValue(writer, item);
                }
                writer.WriteEndArray();
                break;
            default:
                throw new InvalidOperationException($"Unsupported query value '{value.GetType().Name}'.");
        }
    }

    private static string OperatorName(QueryOperator op) => op switch
    {
        QueryOperator.Eq => "eq",
        QueryOperator.In => "in",
        QueryOperator.Prefix => "prefix",
        QueryOperator.Gt => "gt",
        QueryOperator.Gte => "gte",
        QueryOperator.Lt => "lt",
        QueryOperator.Lte => "lte",
        QueryOperator.Exists => "exists",
        QueryOperator.Contains => "contains",
        _ => op.ToString().ToLowerInvariant(),
    };

    private static bool IsReservedFilterKey(string path) =>
        path is "field" or "operator" or "all" or "any" or "and" or "or" or "ALL" or "ANY" or "AND" or "OR"
        || path.Equals("not", StringComparison.OrdinalIgnoreCase)
        || path.Equals("ne", StringComparison.OrdinalIgnoreCase)
        || path.Equals("nin", StringComparison.OrdinalIgnoreCase)
        || path.Equals("regex", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith('$');
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Loading;

namespace Stow.Layout.Writes;

/// <summary>
/// The one function that turns a body into index entries. The write path and the
/// audit both call it. A second copy would be a second chance to orphan a key.
/// This file is the only place under <c>src</c> that constructs an <see cref="IndexEntry"/>.
/// </summary>
public static class DocumentExtractor
{
    public const int MaxIndexedStringBytes = 255;

    public static IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> Extract(
        string json,
        IReadOnlyList<IndexDefinition> indexes) =>
        Extract(global::System.Text.Encoding.UTF8.GetBytes(json), indexes);

    public static IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> Extract(
        ReadOnlyMemory<byte> body,
        IReadOnlyList<IndexDefinition> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var result = new Dictionary<string, IReadOnlyList<IndexEntry>>(indexes.Count, StringComparer.Ordinal);
        foreach (var index in indexes)
        {
            result[index.Name] = Entries(root, index);
        }

        return result;
    }

    private static IReadOnlyList<IndexEntry> Entries(JsonElement root, IndexDefinition index)
    {
        var arrayAt = -1;
        for (var i = 0; i < index.Key.Count; i++)
        {
            if (!index.Key[i].IsArray)
            {
                continue;
            }

            if (arrayAt >= 0)
            {
                throw new MultipleArrayFieldsNotSupportedException(index.Name);
            }

            arrayAt = i;
        }

        var scalars = new TypedValue[index.Key.Count];
        IReadOnlyList<TypedValue>? arrayValues = null;
        for (var i = 0; i < index.Key.Count; i++)
        {
            if (i == arrayAt)
            {
                arrayValues = ArrayValues(root, index.Key[i]);
            }
            else
            {
                scalars[i] = Scalar(root, index.Key[i]);
            }
        }

        var covered = new TypedValue[index.Covered.Count];
        for (var i = 0; i < index.Covered.Count; i++)
        {
            covered[i] = Scalar(root, index.Covered[i]);
        }

        if (arrayValues == null)
        {
            return [new IndexEntry(scalars, covered)];
        }

        var entries = new IndexEntry[arrayValues.Count];
        for (var n = 0; n < arrayValues.Count; n++)
        {
            var key = (TypedValue[])scalars.Clone();
            key[arrayAt] = arrayValues[n];
            entries[n] = new IndexEntry(key, covered);
        }

        return entries;
    }

    private static TypedValue Scalar(JsonElement root, FieldSpec field)
    {
        var walk = Walk(root, field.Path ?? "");
        if (walk.CrossedArray)
        {
            throw new PathCrossesArrayException(field.Path ?? "", walk.CrossedAt!, walk.Suggested);
        }

        if (!walk.Exists)
        {
            return TypedValue.Absent;
        }

        if (walk.Element.ValueKind == JsonValueKind.Null)
        {
            return TypedValue.Null;
        }

        return Value(field, walk.Element);
    }

    private static IReadOnlyList<TypedValue> ArrayValues(JsonElement root, FieldSpec field)
    {
        var path = field.Path ?? "";
        var marker = path.IndexOf("[]", StringComparison.Ordinal);
        string arrayPath;
        string? subPath = null;
        if (marker >= 0)
        {
            arrayPath = path[..marker];
            if (path.Length > marker + 2)
            {
                subPath = path[(marker + 2)..].TrimStart('.');
            }
        }
        else
        {
            arrayPath = path;
        }

        var walk = Walk(root, arrayPath);
        if (walk.CrossedArray)
        {
            if (marker < 0)
            {
                throw new PathCrossesArrayException(path, walk.CrossedAt!, walk.Suggested);
            }

            throw new NestedArrayNotSupportedException(path);
        }

        if (!walk.Exists)
        {
            return [TypedValue.Absent];
        }

        if (walk.Element.ValueKind == JsonValueKind.Null)
        {
            // V54: a declared array is [] or holds values, never null.
            throw new ArrayNullException(arrayPath);
        }

        if (walk.Element.ValueKind == JsonValueKind.Array && walk.Element.GetArrayLength() == 0)
        {
            // algebra § 2: [] is Empty, present with no elements. A path into the elements
            // (items[].sku) saw no element that has the field: that is Absent.
            return string.IsNullOrEmpty(subPath) ? [TypedValue.Empty] : [TypedValue.Absent];
        }

        if (walk.Element.ValueKind != JsonValueKind.Array)
        {
            throw new DocumentTypeException(path, "array", walk.Element.GetRawText());
        }

        var seen = new HashSet<TypedValue>();
        var values = new List<TypedValue>();
        foreach (var item in walk.Element.EnumerateArray())
        {
            var target = item;
            if (!string.IsNullOrEmpty(subPath))
            {
                var sub = Walk(item, subPath);
                if (sub.CrossedArray)
                {
                    throw new NestedArrayNotSupportedException(path);
                }

                if (!sub.Exists)
                {
                    continue;
                }

                target = sub.Element;
            }

            if (target.ValueKind == JsonValueKind.Array)
            {
                throw new NestedArrayNotSupportedException(path + "[]");
            }

            if (target.ValueKind == JsonValueKind.Null)
            {
                // V54: no null elements, and no null value at a path into elements.
                throw new ArrayNullException(path);
            }

            var value = Value(field, target);
            if (seen.Add(value))
            {
                values.Add(value);
            }
        }

        return values.Count == 0 ? [TypedValue.Absent] : values;
    }

    private static TypedValue Value(FieldSpec field, JsonElement element)
    {
        switch (field.Type)
        {
            case FieldType.String:
                // Spec 011 R2.1: a string field takes strings only; 5 is never "5".
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw TypeMismatch(field, "string", element);
                }

                var text = element.GetString() ?? "";
                if (field.FoldInvariant && text.Length > 0)
                {
                    text = TextCollation.Fold(text);
                }

                return new TypedValue.StringValue(global::System.Text.Encoding.UTF8.GetString(TruncateUtf8(text, MaxIndexedStringBytes)));

            case FieldType.Int:
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var intValue))
                {
                    throw TypeMismatch(field, "number", element);
                }

                return new TypedValue.IntValue(intValue);

            case FieldType.Long:
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var longValue))
                {
                    throw TypeMismatch(field, "number", element);
                }

                return new TypedValue.LongValue(longValue);

            case FieldType.Double:
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var doubleValue))
                {
                    throw TypeMismatch(field, "number", element);
                }

                return new TypedValue.DoubleValue(doubleValue);

            case FieldType.Decimal:
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetDecimal(out var decimalValue))
                {
                    throw TypeMismatch(field, "number", element);
                }

                return new TypedValue.DecimalValue(decimalValue);

            case FieldType.Bool:
                if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw TypeMismatch(field, "boolean", element);
                }

                return new TypedValue.BoolValue(element.GetBoolean());

            case FieldType.DateTime:
                // Spec 011 R2.4: an instant, with Z or an offset; a time without one is never read in a local zone.
                if (element.ValueKind != JsonValueKind.String || !ValueText.TryParseInstant(element.GetString(), out var timestamp))
                {
                    throw TypeMismatch(field, "timestamp", element);
                }

                return new TypedValue.DateTimeValue(timestamp);

            case FieldType.Guid:
                if (element.ValueKind != JsonValueKind.String || !ValueText.TryParseGuid(element.GetString(), out var guid))
                {
                    throw TypeMismatch(field, "guid", element);
                }

                return new TypedValue.GuidValue(guid);

            default:
                throw TypeMismatch(field, field.Type.ToString(), element);
        }
    }

    /// <summary>
    /// The refusal for a value of the wrong type, with the remedy the current engine gives (039 D-14, R1.3): object
    /// elements under a scalar-typed array index want a field inside them; an array under a scalar index wants
    /// <c>"isArray": true</c>, or a field inside its elements when they are objects.
    /// </summary>
    private static DocumentTypeException TypeMismatch(FieldSpec field, string expected, JsonElement element)
    {
        var path = field.Path ?? "";
        string? remedy = null;
        if (element.ValueKind == JsonValueKind.Object && field.IsArray)
        {
            var marker = path.IndexOf("[]", StringComparison.Ordinal);
            remedy = ObjectElementRemedy(marker >= 0 ? path[..marker] : path, element);
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var firstObject = element.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);
            remedy = firstObject.ValueKind == JsonValueKind.Object
                ? ObjectElementRemedy(path, firstObject)
                : $"'{path}' is an array in this document. Declare the index with \"isArray\": true.";
        }

        if (remedy is null && expected == "timestamp")
        {
            remedy = ValueText.InstantRemedy;
        }

        return new DocumentTypeException(path, expected, element.GetRawText(), remedy);
    }

    private static string ObjectElementRemedy(string arrayPath, JsonElement element)
    {
        var example = element.EnumerateObject().Select(p => p.Name).FirstOrDefault() ?? "field";
        return $"The elements of '{arrayPath}' are objects. Index a field inside them, for example '{arrayPath}[].{example}' with \"isArray\": true.";
    }

    private readonly record struct PathWalk(JsonElement Element, bool Exists, string? CrossedAt, string? Remainder)
    {
        public bool CrossedArray => CrossedAt != null;

        public string Suggested => $"{CrossedAt}[].{Remainder}";
    }

    private static PathWalk Walk(JsonElement root, string path)
    {
        if (path.Length == 0)
        {
            return new PathWalk(root, true, null, null);
        }

        var parts = path.Split('.');
        var current = root;
        for (var i = 0; i < parts.Length; i++)
        {
            if (current.ValueKind == JsonValueKind.Array)
            {
                return new PathWalk(
                    default,
                    false,
                    string.Join('.', parts, 0, i),
                    string.Join('.', parts, i, parts.Length - i));
            }

            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(parts[i], out var next))
            {
                return new PathWalk(default, false, null, null);
            }

            current = next;
        }

        return new PathWalk(current, true, null, null);
    }

    /// <summary>Same cut as <c>ModelSExtractor.TruncateUtf8Bytes</c>: fold first, then bytes, and do not split a code point.</summary>
    public static byte[] TruncateUtf8(string value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        var full = global::System.Text.Encoding.UTF8.GetBytes(value);
        if (full.Length <= maxBytes)
        {
            return full;
        }

        var length = maxBytes;
        while (length > 0 && (full[length] & 0xC0) == 0x80)
        {
            length--;
        }

        var result = new byte[length];
        Buffer.BlockCopy(full, 0, result, 0, length);
        return result;
    }
}

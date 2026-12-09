using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Stow.Algebra;

namespace Stow.Algebra.Reference;

/// <summary>The declared type of an indexed field, as the algebra sees it (algebra.md § 2).</summary>
public enum FieldKind
{
    String,
    Number,
    Boolean,
    Timestamp,
    Guid,
}

/// <summary>A declared field: what makes a path nameable by the algebra.</summary>
public sealed record DeclaredField(string Path, FieldKind Kind, bool IsArray = false, bool IgnoreCase = false);

/// <summary>The document id's type; it decides how ids compare.</summary>
public enum IdKind
{
    Guid,
    Long,
    String,
}

/// <summary>A stored document: its id (as text, in its stow_box's id type) and its JSON body.</summary>
public sealed record ReferenceDocument(string Id, string Body);

/// <summary>algebra § 2's four states.</summary>
public enum FieldState
{
    Absent,
    Null,
    Empty,
    Values,
}

/// <summary>The value of one declared field in one document: its state, and its values when it has them.</summary>
public sealed record FieldValue(FieldState State, IReadOnlyList<object> Values);

/// <summary>One group of an aggregate: an algebra value (<c>string</c>, <c>decimal</c>, <c>bool</c>, UTC <c>DateTime</c>), or null for no value.</summary>
public sealed record ReferenceGroup(object? Key, long Count);

/// <summary>
/// algebra § 7's answer: <see cref="Groups"/> for <c>groupBy</c> and <c>distinct</c> (whose counts are not part of its
/// answer), <see cref="Value"/> for <c>min</c> and <c>max</c>.
/// </summary>
public sealed record ReferenceAggregate(IReadOnlyList<ReferenceGroup> Groups, object? Value);

/// <summary>A query that names a field in no relation, or an operator its relation does not support (algebra § 5.1).</summary>
public sealed class IllTypedQueryException : Exception
{
    public IllTypedQueryException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// algebra.md §§ 2–3 evaluated directly over documents (229 Q2, algebra.md § 6). No index, no key, no plan, no
/// statistics, and no call into the extractor: it implements algebra § 2 itself, so a plan or the extractor that
/// disagrees with it is wrong, never both right by construction.
/// <para>
/// <see cref="Answer"/> returns every matching id in the query's total order, ignoring <c>take</c> and
/// <c>after</c>: a page is correct when it is the matching slice of this list.
/// </para>
/// </summary>
public static class ReferenceEvaluator
{
    public const int MaxIndexedStringBytes = 255;

    public static IReadOnlyList<string> Answer(
        AlgebraQuery query,
        IReadOnlyList<ReferenceDocument> documents,
        IReadOnlyList<DeclaredField> fields,
        IdKind idKind)
    {
        ArgumentNullException.ThrowIfNull(query);
        var byPath = fields.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var rows = new List<(ReferenceDocument Document, JsonElement Root)>(documents.Count);
        var parsed = new List<JsonDocument>(documents.Count);
        try
        {
            foreach (var document in documents)
            {
                var json = JsonDocument.Parse(document.Body);
                parsed.Add(json);
                rows.Add((document, json.RootElement));
            }

            var matching = rows.Where(row => query.Where is null || Matches(query.Where, row.Document, row.Root, byPath, idKind)).ToList();
            var idComparer = IdComparer(idKind);
            if (query.Sort is null || string.Equals(query.Sort.Path, "id", StringComparison.Ordinal))
            {
                var descending = query.Sort?.Direction == SortDirection.Descending;
                matching.Sort((a, b) => descending
                    ? idComparer.Compare(b.Document.Id, a.Document.Id)
                    : idComparer.Compare(a.Document.Id, b.Document.Id));
            }
            else
            {
                var field = Require(byPath, query.Sort.Path);
                if (field.IsArray)
                {
                    throw new IllTypedQueryException($"'{field.Path}' is an array; sort needs a scalar field.");
                }

                var descending = query.Sort.Direction == SortDirection.Descending;
                matching.Sort((a, b) =>
                {
                    var order = CompareForSort(ValueOf(a.Root, field), ValueOf(b.Root, field), field.Kind);
                    if (descending)
                    {
                        order = -order;
                    }

                    // algebra § 3: ties are broken by id ascending in both directions.
                    return order != 0 ? order : idComparer.Compare(a.Document.Id, b.Document.Id);
                });
            }

            return matching.Select(row => row.Document.Id).ToList();
        }
        finally
        {
            foreach (var json in parsed)
            {
                json.Dispose();
            }
        }
    }

    /// <summary>
    /// algebra.md § 7 evaluated directly: σ by <see cref="Answer"/>'s own code, then <c>vals(d)</c> by § 2's own code, then
    /// the groups. No index, no plan, no limits: the definition has none (limits belong to plans, § 7.4).
    /// </summary>
    public static ReferenceAggregate Aggregate(
        AggregateQuery query,
        IReadOnlyList<ReferenceDocument> documents,
        IReadOnlyList<DeclaredField> fields,
        IdKind idKind)
    {
        ArgumentNullException.ThrowIfNull(query);
        var byPath = fields.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var field = Require(byPath, query.Field);
        var selected = new HashSet<string>(
            Answer(new AlgebraQuery(query.Where, null, 0, null, query.Box), documents, fields, idKind),
            StringComparer.Ordinal);

        // § 7.3: one group per key, counting each document once per key (its value set is already distinct);
        // the null group counts the documents with no value. Keys compare as algebra values, so folded and cut
        // strings, and 1 and 1.0, are one key.
        var groups = new SortedDictionary<object, long>(Comparer<object>.Create((a, b) => CompareValues(a, b, field.Kind)));
        long none = 0;
        foreach (var document in documents)
        {
            if (!selected.Contains(document.Id))
            {
                continue;
            }

            using var json = JsonDocument.Parse(document.Body);
            var value = ValueOf(json.RootElement, field);
            if (value.State != FieldState.Values)
            {
                none++;
                continue;
            }

            foreach (var key in value.Values)
            {
                groups[key] = groups.TryGetValue(key, out var count) ? count + 1 : 1;
            }
        }

        var ordered = new List<ReferenceGroup>(groups.Count + 1);
        if (none > 0)
        {
            ordered.Add(new ReferenceGroup(null, none));
        }

        ordered.AddRange(groups.Select(pair => new ReferenceGroup(pair.Key, pair.Value)));
        return query.Op switch
        {
            AggregateOp.GroupBy or AggregateOp.Distinct => new ReferenceAggregate(ordered, null),
            AggregateOp.Min => new ReferenceAggregate([], groups.Count == 0 ? null : groups.Keys.First()),
            AggregateOp.Max => new ReferenceAggregate([], groups.Count == 0 ? null : groups.Keys.Last()),
            _ => throw new IllTypedQueryException($"{query.Op} is not an aggregate of algebra § 7."),
        };
    }

    /// <summary>algebra § 2: the state and values of <paramref name="field"/> in a document, independently of the extractor.</summary>
    public static FieldValue ValueOf(JsonElement root, DeclaredField field)
    {
        var path = field.Path;
        var marker = path.IndexOf("[]", StringComparison.Ordinal);
        if (marker < 0 && !field.IsArray)
        {
            if (!TryWalk(root, path, out var element))
            {
                return new FieldValue(FieldState.Absent, []);
            }

            return element.ValueKind == JsonValueKind.Null
                ? new FieldValue(FieldState.Null, [])
                : new FieldValue(FieldState.Values, [Convert(element, field)]);
        }

        var arrayPath = marker < 0 ? path : path[..marker];
        var subPath = marker < 0 ? null : path[(marker + 2)..].TrimStart('.');
        if (!TryWalk(root, arrayPath, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return new FieldValue(FieldState.Absent, []);
        }

        var values = new List<object>();
        foreach (var item in array.EnumerateArray())
        {
            var target = item;
            if (!string.IsNullOrEmpty(subPath) && !TryWalk(item, subPath, out target))
            {
                continue;
            }

            var value = Convert(target, field);
            if (!values.Any(existing => CompareValues(existing, value, field.Kind) == 0))
            {
                values.Add(value);
            }
        }

        if (values.Count > 0)
        {
            return new FieldValue(FieldState.Values, values);
        }

        // [] on the array itself is Empty; a path into elements that no element has is Absent (algebra § 2).
        return string.IsNullOrEmpty(subPath) && array.GetArrayLength() == 0
            ? new FieldValue(FieldState.Empty, [])
            : new FieldValue(FieldState.Absent, []);
    }

    private static bool Matches(
        Predicate predicate,
        ReferenceDocument document,
        JsonElement root,
        IReadOnlyDictionary<string, DeclaredField> fields,
        IdKind idKind)
    {
        switch (predicate)
        {
            case Composition { Kind: CompositionKind.All } all:
                return all.Operands.All(p => Matches(p, document, root, fields, idKind));
            case Composition { Kind: CompositionKind.Any } any:
                return any.Operands.Any(p => Matches(p, document, root, fields, idKind));
            case IdList ids:
                var comparer = IdComparer(idKind);
                return ids.Values.Any(v => comparer.Compare(IdText(v), document.Id) == 0);
            case Compare compare:
            {
                var field = Require(fields, compare.Path);
                var value = ValueOf(root, field);
                if (field.IsArray && compare.Op != CompareOp.Eq)
                {
                    throw new IllTypedQueryException($"Operator '{compare.Op}' is not supported on '{field.Path}', which is indexed as an array.");
                }

                // algebra § 3: eq on an array field means contains. Absent, Null and Empty never match.
                if (value.State != FieldState.Values)
                {
                    return false;
                }

                var probe = ProbeValue(compare.Value, field);
                return value.Values.Any(v => CompareHolds(compare.Op, CompareValues(v, probe, field.Kind)));
            }

            case InList list:
            {
                var field = Require(fields, list.Path);
                var value = ValueOf(root, field);
                return value.State == FieldState.Values
                    && list.Values.Any(probe => value.Values.Any(v => CompareValues(v, ProbeValue(probe, field), field.Kind) == 0));
            }

            case PrefixMatch prefix:
            {
                var field = Require(fields, prefix.Path);
                if (field.Kind != FieldKind.String || field.IsArray)
                {
                    throw new IllTypedQueryException($"prefix needs a scalar string field; '{field.Path}' is not one.");
                }

                var value = ValueOf(root, field);
                if (value.State != FieldState.Values)
                {
                    return false;
                }

                var wanted = Utf8(Cut(Fold(prefix.Prefix, field)));
                return Utf8((string)value.Values[0]).AsSpan().StartsWith(wanted);
            }

            case Exists exists:
            {
                var field = Require(fields, exists.Path);
                var state = ValueOf(root, field).State;

                // algebra § 3: present means in the document; only Absent is not present.
                return (state != FieldState.Absent) == exists.Present;
            }

            case ArrayContains contains:
            {
                var field = Require(fields, contains.Path);
                if (!field.IsArray || contains.Value is null)
                {
                    throw new IllTypedQueryException($"contains needs an array field and a value; '{field.Path}' is not.");
                }

                var value = ValueOf(root, field);
                var probe = ProbeValue(contains.Value, field);
                return value.State == FieldState.Values && value.Values.Any(v => CompareValues(v, probe, field.Kind) == 0);
            }

            default:
                throw new IllTypedQueryException($"{predicate.GetType().Name} is outside the algebra (algebra § 4).");
        }
    }

    // algebra § 2 (spec 011): a timestamp is an ISO-8601 instant with Z or an offset. This is the definition's own copy
    // of the rule; the reference shares no code with what it judges.
    private static readonly string[] Instants =
    [
        "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
    ];

    private static DateTime Instant(string? text, DeclaredField field) =>
        text is not null && DateTimeOffset.TryParseExact(text, Instants, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant)
            ? instant.UtcDateTime
            : throw new IllTypedQueryException($"'{field.Path}': '{text}' names no instant (an offset or Z is required).");

    private static DeclaredField Require(IReadOnlyDictionary<string, DeclaredField> fields, string path) =>
        fields.TryGetValue(path, out var field)
            ? field
            : throw new IllTypedQueryException($"'{path}' is in no relation: no declared index names it (algebra § 1).");

    private static object Convert(JsonElement element, DeclaredField field)
    {
        switch (field.Kind)
        {
            case FieldKind.String:
                // algebra § 2 (spec 011): a string field holds strings only; a number is never its text.
                return element.ValueKind == JsonValueKind.String
                    ? Cut(Fold(element.GetString() ?? "", field))
                    : throw new IllTypedQueryException($"'{field.Path}' holds a {element.ValueKind}, not a string.");
            case FieldKind.Number:
                return element.GetDecimal();
            case FieldKind.Boolean:
                return element.GetBoolean();
            case FieldKind.Timestamp:
                return Instant(element.GetString(), field);
            case FieldKind.Guid:
                return System.Guid.TryParse(element.GetString(), out var guid)
                    ? guid
                    : throw new IllTypedQueryException($"'{field.Path}' holds '{element.GetRawText()}', not a Guid.");
            default:
                throw new IllTypedQueryException($"Unknown kind {field.Kind}.");
        }
    }

    private static object ProbeValue(AlgebraValue value, DeclaredField field) => (field.Kind, value) switch
    {
        (FieldKind.String, AlgebraValue.String s) => Cut(Fold(s.Value, field)),
        (FieldKind.Number, AlgebraValue.Int i) => (decimal)i.Value,
        (FieldKind.Number, AlgebraValue.Long l) => (decimal)l.Value,
        (FieldKind.Number, AlgebraValue.Decimal d) => d.Value,
        (FieldKind.Number, AlgebraValue.Double d) => (decimal)d.Value,
        (FieldKind.Boolean, AlgebraValue.Bool b) => b.Value,
        (FieldKind.Timestamp, AlgebraValue.DateTime t) => t.Value.Kind == DateTimeKind.Utc
            ? t.Value
            : throw new IllTypedQueryException($"A timestamp compared with '{field.Path}' must be UTC."),
        (FieldKind.Timestamp, AlgebraValue.String s) => Instant(s.Value, field),
        (FieldKind.Guid, AlgebraValue.Guid g) => g.Value,
        (FieldKind.Guid, AlgebraValue.String s) when System.Guid.TryParse(s.Value, out var parsed) => parsed,
        _ => throw new IllTypedQueryException($"A {value.GetType().Name} cannot be compared with '{field.Path}' ({field.Kind})."),
    };

    private static bool CompareHolds(CompareOp op, int order) => op switch
    {
        CompareOp.Eq => order == 0,
        CompareOp.Gt => order > 0,
        CompareOp.Gte => order >= 0,
        CompareOp.Lt => order < 0,
        CompareOp.Lte => order <= 0,
        _ => false,
    };

    /// <summary>algebra § 2's order of values within a kind. Strings compare by UTF-8 bytes.</summary>
    private static int CompareValues(object left, object right, FieldKind kind) => kind switch
    {
        FieldKind.String => Utf8((string)left).AsSpan().SequenceCompareTo(Utf8((string)right)),
        FieldKind.Number => ((decimal)left).CompareTo((decimal)right),
        FieldKind.Boolean => ((bool)left).CompareTo((bool)right),
        FieldKind.Timestamp => ((DateTime)left).Ticks.CompareTo(((DateTime)right).Ticks),
        // algebra § 2: Guids by their big-endian bytes, which is the order of their 32-hex text.
        FieldKind.Guid => string.CompareOrdinal(((System.Guid)left).ToString("N"), ((System.Guid)right).ToString("N")),
        _ => 0,
    };

    /// <summary>The order of states under sort (§ 3 addendum 2026-10-07): Absent and Null are one rank, before values.</summary>
    private static int CompareForSort(FieldValue left, FieldValue right, FieldKind kind)
    {
        var rank = Rank(left.State).CompareTo(Rank(right.State));
        if (rank != 0 || left.State != FieldState.Values)
        {
            return rank;
        }

        return CompareValues(left.Values[0], right.Values[0], kind);
    }

    private static int Rank(FieldState state) => state switch
    {
        FieldState.Absent => 0,
        FieldState.Null => 0,
        FieldState.Empty => 0,
        _ => 1,
    };

    private static IComparer<string> IdComparer(IdKind kind) => Comparer<string>.Create((a, b) => kind switch
    {
        IdKind.Guid => GuidBytes(a).AsSpan().SequenceCompareTo(GuidBytes(b)),
        IdKind.Long => long.Parse(a, CultureInfo.InvariantCulture).CompareTo(long.Parse(b, CultureInfo.InvariantCulture)),
        _ => Utf8(a).AsSpan().SequenceCompareTo(Utf8(b)),
    });

    private static byte[] GuidBytes(string id)
    {
        var bytes = new byte[16];
        Guid.Parse(id).TryWriteBytes(bytes, bigEndian: true, out _);
        return bytes;
    }

    private static string IdText(AlgebraValue value) => value switch
    {
        AlgebraValue.Guid g => g.Value.ToString("N"),
        AlgebraValue.Long l => l.Value.ToString(CultureInfo.InvariantCulture),
        AlgebraValue.Int i => i.Value.ToString(CultureInfo.InvariantCulture),
        AlgebraValue.String s => s.Value,
        _ => throw new IllTypedQueryException($"{value.GetType().Name} is not an id."),
    };

    private static string Fold(string value, DeclaredField field) =>
        field.IgnoreCase ? value.ToLowerInvariant() : value;

    /// <summary>algebra § 2: the first 255 UTF-8 bytes, never splitting a character.</summary>
    private static string Cut(string value)
    {
        var bytes = Utf8(value);
        if (bytes.Length <= MaxIndexedStringBytes)
        {
            return value;
        }

        var length = MaxIndexedStringBytes;
        while (length > 0 && (bytes[length] & 0xC0) == 0x80)
        {
            length--;
        }

        return Encoding.UTF8.GetString(bytes, 0, length);
    }

    private static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);

    private static bool TryWalk(JsonElement root, string path, out JsonElement element)
    {
        element = root;
        if (path.Length == 0)
        {
            return true;
        }

        foreach (var part in path.Split('.'))
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out var next))
            {
                element = default;
                return false;
            }

            element = next;
        }

        return true;
    }
}

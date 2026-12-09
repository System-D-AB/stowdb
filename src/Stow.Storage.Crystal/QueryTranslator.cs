using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Stow.Algebra;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Engine;
using AlgebraSortDirection = Stow.Algebra.SortDirection;
using AlgebraSortKey = Stow.Algebra.SortKey;
using StowSortDirection = Stow.Engine.SortDirection;
using Predicate = Stow.Algebra.Predicate;

namespace Stow.Storage.Crystal;

/// <summary>
/// 229 G1–G2. StowDB's <see cref="Query"/> becomes an <see cref="AlgebraQuery"/>, and everything StowDB's surface
/// refuses today is refused here first, with the current engine's exception types and messages: unindexed
/// fields, operators a field does not support, the id's operators, empty <c>in</c>, and the sort rules.
/// <para>
/// Values are typed by the declared field (algebra.md § 2): numbers become decimals, timestamps are parsed
/// as stored ones are, and strings are folded (for an <c>ignoreCase</c> field) and cut to 255 UTF-8 bytes,
/// exactly as stored values are, so <c>eq</c> and <c>prefix</c> agree with the definition (algebra § 3).
/// </para>
/// </summary>
internal sealed class QueryTranslator
{
    private const int MaxIndexedStringBytes = 255;
    private readonly IReadOnlyList<IndexDefinition> _ready;
    private readonly bool _forCount;

    private QueryTranslator(IReadOnlyList<IndexDefinition> ready, bool forCount)
    {
        _ready = ready;
        _forCount = forCount;
    }

    /// <param name="ready">The stow_box's ready indexes: the relations the query may name (algebra § 1).</param>
    public static AlgebraQuery Translate(Query query, string box, IReadOnlyList<IndexDefinition> ready, bool forCount = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        var translator = new QueryTranslator(ready, forCount);
        if (forCount && query.Where is null && (query.Ids is null || query.Ids.Count == 0))
        {
            // 230 R10.2: in StowDB's words. Counting every document reads all of them; there is no maintained
            // counter (V43), so the 50 ms promise (V32) needs a filter.
            throw new UnindexedQueryException(
                "where",
                "Counting every document of a box reads all of it, which the 50 ms promise (V32) does not allow. Filter the count on an indexed field.");
        }

        Predicate? where;
        if (query.Ids is { Count: > 0 })
        {
            // As today: a point lookup by ids answers the ids, whatever else the query says.
            where = new IdList(query.Ids.Select(IdValue).Where(v => v is not null).Select(v => v!).ToList());
        }
        else
        {
            where = query.Where is null ? null : translator.Filter(query.Where);
        }

        AlgebraSortKey? sort = null;
        if (query.Sort is { } requested)
        {
            if (IsId(requested.Path))
            {
                sort = new AlgebraSortKey("id", Direction(requested.Direction));
            }
            else
            {
                var field = translator.Field(requested.Path);
                translator.RequireSortSurface(query.Where, field.Path!, requested.Direction);
                sort = new AlgebraSortKey(field.Path!, Direction(requested.Direction));
            }
        }

        return new AlgebraQuery(
            where,
            sort,
            Math.Max(0, query.Take),
            string.IsNullOrEmpty(query.After) ? null : query.After,
            Box: box,
            Select: query.Select is { Count: > 0 } ? query.Select : null);
    }

    /// <summary>
    /// 230: an aggregate in the algebra (algebra.md § 7). The field and every filtered field must be in a relation,
    /// or the aggregate is ill-typed and refused naming the index to declare; the filter is the query grammar's.
    /// </summary>
    public static AggregateQuery TranslateAggregate(AggregateRequest request, string box, IReadOnlyList<IndexDefinition> ready)
    {
        ArgumentNullException.ThrowIfNull(request);
        var translator = new QueryTranslator(ready, forCount: false);
        if (!ready.Any(i => i.Key.Any(k => string.Equals(k.Path, request.Field, StringComparison.Ordinal))))
        {
            throw new UnindexedQueryException(
                request.Field,
                $"Aggregates are answered from indexes. Declare an index on '{request.Field}' to aggregate it.");
        }

        var field = translator.Field(request.Field);
        var where = request.Where is null ? null : translator.Filter(request.Where);
        var op = request.Operation switch
        {
            AggregateOperation.GroupBy => AggregateOp.GroupBy,
            AggregateOperation.Distinct => AggregateOp.Distinct,
            AggregateOperation.Min => AggregateOp.Min,
            _ => AggregateOp.Max,
        };
        return new AggregateQuery(op, field.Path!, where, box);
    }

    private Predicate Filter(Filter filter) => filter switch
    {
        AllOf all => new Composition(CompositionKind.All, all.Children.Select(Filter).ToList()),
        AnyOf any => new Composition(CompositionKind.Any, any.Children.Select(Filter).ToList()),
        global::Stow.Engine.Predicate p => Single(p),
        RangePredicate range => Range(range),
        _ => throw new InvalidParameterException(
            $"Filter '{filter.GetType().Name}' is not supported.", remedy: "Use a predicate, a range, all or any."),
    };

    private Predicate Single(global::Stow.Engine.Predicate p)
    {
        if (IsId(p.Path))
        {
            return p.Op switch
            {
                QueryOperator.Eq => new IdList([IdValue(p.Value) ?? throw IdOperator("eq")]),
                QueryOperator.In when p.Value is ListValue list && list.Items.Count > 0 =>
                    new IdList(list.Items.Select(IdValue).Where(v => v is not null).Select(v => v!).ToList()),
                QueryOperator.In => throw new InvalidParameterException(
                    "'in' on 'id' requires at least one value.", field: "id", remedy: "Send at least one id."),
                _ => throw IdOperator(p.Op.ToString().ToLowerInvariant()),
            };
        }

        var field = Field(p.Path);
        var path = field.Path!;
        if (field.IsArray)
        {
            return p.Op switch
            {
                QueryOperator.Exists => new Exists(path, Present(p.Value)),
                QueryOperator.Contains or QueryOperator.Eq => new ArrayContains(path, Value(p.Value, field)),
                _ => throw ArrayOperator(p.Op.ToString().ToLowerInvariant(), path),
            };
        }

        return p.Op switch
        {
            QueryOperator.Eq => new Compare(path, CompareOp.Eq, Value(p.Value, field)),
            QueryOperator.Gt => new Compare(path, CompareOp.Gt, Value(p.Value, field)),
            QueryOperator.Gte => new Compare(path, CompareOp.Gte, Value(p.Value, field)),
            QueryOperator.Lt => new Compare(path, CompareOp.Lt, Value(p.Value, field)),
            QueryOperator.Lte => new Compare(path, CompareOp.Lte, Value(p.Value, field)),
            QueryOperator.Exists => new Exists(path, Present(p.Value)),
            QueryOperator.In => In(p.Value, field),
            QueryOperator.Prefix when field.Type == FieldType.String =>
                new PrefixMatch(path, ((AlgebraValue.String)Value(p.Value, field)).Value),
            QueryOperator.Contains => throw new InvalidParameterException(
                $"Operator 'contains' is not supported on '{p.Path}', which is not indexed as an array.",
                field: p.Path,
                remedy: $"Use 'eq' for equality comparison on scalar fields, for example {{\"field\":\"{p.Path}\",\"operator\":\"eq\",\"value\":…}}."),
            _ => throw new InvalidParameterException(
                $"Operator '{p.Op.ToString().ToLowerInvariant()}' is not supported on scalar field '{p.Path}'.",
                field: p.Path,
                remedy: p.Op == QueryOperator.Prefix
                    ? $"prefix answers string fields; '{p.Path}' is indexed as {CrystalDatabase.DeclaredTypeOf(field.Type)}. Use gte and lt for a range."
                    : $"See _queryable for the operators '{p.Path}' supports."),
        };
    }

    private Predicate Range(RangePredicate range)
    {
        if (IsId(range.Path))
        {
            throw IdOperator(range.Lower != null ? (range.Lower.Inclusive ? "gte" : "gt") : (range.Upper!.Inclusive ? "lte" : "lt"));
        }

        var field = Field(range.Path);
        if (field.IsArray)
        {
            throw ArrayOperator("range", range.Path);
        }

        var parts = new List<Predicate>(2);
        if (range.Lower is { } lower)
        {
            parts.Add(new Compare(field.Path!, lower.Inclusive ? CompareOp.Gte : CompareOp.Gt, Value(lower.Value, field)));
        }

        if (range.Upper is { } upper)
        {
            parts.Add(new Compare(field.Path!, upper.Inclusive ? CompareOp.Lte : CompareOp.Lt, Value(upper.Value, field)));
        }

        return parts.Count == 1 ? parts[0] : new Composition(CompositionKind.All, parts);
    }

    private Predicate In(QueryValue value, FieldSpec field)
    {
        if (value is not ListValue list || list.Items.Count == 0)
        {
            throw new InvalidParameterException(
                $"'in' on '{field.Path}' requires at least one value.",
                field: field.Path,
                remedy: $"Send at least one value, for example {{\"field\":\"{field.Path}\",\"operator\":\"in\",\"value\":[…]}}.");
        }

        return new InList(field.Path!, list.Items.Select(item => Value(item, field)).ToList());
    }

    /// <summary>
    /// The declared field a query path names, by its exact path (spec 011 R1.1): <c>UserName</c> never names
    /// <c>userName</c>. A path declared only in another case is named in the refusal (R1.2); that lookup only shapes
    /// the message.
    /// </summary>
    private FieldSpec Field(string path)
    {
        foreach (var index in _ready)
        {
            foreach (var field in index.Key)
            {
                if (string.Equals(field.Path, path, StringComparison.Ordinal))
                {
                    return field;
                }
            }
        }

        var other = _ready.SelectMany(i => i.Key).Select(k => k.Path)
            .FirstOrDefault(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        var hint = other is not null
            ? $" An index exists on '{other}'; field names are exact."
            : string.Equals(path, "id", StringComparison.OrdinalIgnoreCase) ? " The id is written 'id'." : "";
        throw new UnindexedQueryException(
            path,
            (_forCount
                ? $"Aggregate count on unindexed field '{path}' is refused (V30). Declare an index on '{path}' to count."
                : $"Query on unindexed field '{path}' is refused (V30). Declare an index on '{path}' to query.") + hint);
    }

    /// <summary>StowDB's sort surface (V32, V33.1), refused with the current engine's messages.</summary>
    private void RequireSortSurface(Filter? where, string sortField, StowSortDirection sortDir)
    {
        var remedyDir = sortDir == StowSortDirection.Descending ? "desc" : "asc";
        if (where != null)
        {
            if (where is global::Stow.Engine.Predicate { Op: QueryOperator.Eq } p && !IsId(p.Path))
            {
                var compound = _ready.FirstOrDefault(i =>
                    i.Key.Count >= 2
                    && string.Equals(i.Key[0].Path, p.Path, StringComparison.Ordinal)
                    && string.Equals(i.Key[1].Path, sortField, StringComparison.Ordinal));
                if (compound == null)
                {
                    var single = _ready.Any(i => i.Key.Count == 1 && string.Equals(i.Key[0].Path, p.Path, StringComparison.Ordinal));
                    throw single
                        ? new UnindexedQueryException(
                            sortField,
                            $"Query with filter on '{p.Path}' and sort on '{sortField}' requires a covering compound index on ({p.Path} asc, {sortField} {remedyDir}) to guarantee < 50ms (V32, 023 K1). Declare covering compound index.")
                        : new UnindexedQueryException(
                            p.Path,
                            $"Query requires a covering compound index on ({p.Path} asc, {sortField} {remedyDir}) to guarantee < 50ms (V32). Declare covering compound index.");
                }

                var declared = DirectionOf(compound);
                if (declared != sortDir)
                {
                    throw new WrongDirectionSortException(
                        sortField,
                        sortDir,
                        $"Covering compound index '{CrystalDatabase.PublicIndexName(compound.Name)}' is declared {declared}. Declare compound index with SortDirection.{sortDir} (V33.1).");
                }

                return;
            }

            throw new UnindexedQueryException(
                sortField,
                $"Query with filter and sort on '{sortField}' requires a covering compound index (V32). Declare covering compound index.");
        }

        var index = _ready.FirstOrDefault(i => i.Key.Count == 1 && string.Equals(i.Key[0].Path, sortField, StringComparison.Ordinal));
        if (index == null)
        {
            throw new UnindexedQueryException(
                sortField,
                $"Sort on unindexed field '{sortField}' is refused (V30). Declare an index on '{sortField}' with SortDirection.{sortDir} to sort.");
        }

        if (DirectionOf(index) != sortDir)
        {
            throw new WrongDirectionSortException(
                sortField,
                sortDir,
                $"Index '{CrystalDatabase.PublicIndexName(index.Name)}' on '{sortField}' is declared {DirectionOf(index)}. Declare index with SortDirection.{sortDir} to sort (V33.1).");
        }
    }

    /// <summary>
    /// A query value typed by the declared field (algebra § 2), by the rules a stored value is held to (spec 011 R2):
    /// no coercion between types. Strings are folded, then cut, as stored ones are.
    /// </summary>
    private static AlgebraValue Value(QueryValue value, FieldSpec field)
    {
        switch (field.Type)
        {
            case FieldType.String:
                var text = value is StringValue s ? s.Value : throw Mismatch(field, "string");
                if (field.FoldInvariant)
                {
                    text = IndexCollation.Fold(text);
                }

                return new AlgebraValue.String(Cut(text));
            case FieldType.Decimal:
                return value is NumberValue number ? new AlgebraValue.Decimal(number.Value) : throw Mismatch(field, "number");
            case FieldType.Bool:
                return value is BoolValue flag ? new AlgebraValue.Bool(flag.Value) : throw Mismatch(field, "boolean");
            case FieldType.DateTime:
                if (value is StringValue stamp && ValueText.TryParseInstant(stamp.Value, out var instant))
                {
                    return new AlgebraValue.DateTime(instant);
                }

                throw Mismatch(field, "timestamp", ValueText.InstantRemedy);
            case FieldType.Guid:
                return value is StringValue g && ValueText.TryParseGuid(g.Value, out var guid)
                    ? new AlgebraValue.Guid(guid)
                    : throw Mismatch(field, "guid");
            default:
                throw Mismatch(field, field.Type.ToString().ToLowerInvariant());
        }
    }

    private static AlgebraValue? IdValue(QueryValue value)
    {
        var text = value.ToClrValue() switch
        {
            decimal d => d.ToString(CultureInfo.InvariantCulture),
            null => null,
            var other => other.ToString(),
        };
        return string.IsNullOrEmpty(text) ? null : new AlgebraValue.String(text);
    }

    private static bool Present(QueryValue value) => value is not BoolValue flag || flag.Value;

    private static bool IsId(string path) => string.Equals(path, "id", StringComparison.Ordinal);

    private static AlgebraSortDirection Direction(StowSortDirection direction) =>
        direction == StowSortDirection.Descending ? AlgebraSortDirection.Descending : AlgebraSortDirection.Ascending;

    private static StowSortDirection DirectionOf(IndexDefinition index) =>
        index.Key.Count > 0 && index.Key[0].Direction == global::Stow.Layout.Encoding.SortDirection.Descending
            ? StowSortDirection.Descending
            : StowSortDirection.Ascending;

    private static InvalidParameterException IdOperator(string op) => new(
        $"Operator '{op}' is not supported on 'id'.",
        field: "id",
        remedy: "The id is a primary key: use eq for a point lookup, or in for several.");

    private static InvalidParameterException ArrayOperator(string op, string path) => new(
        $"Operator '{op}' is not supported on '{path}', which is indexed as an array.",
        field: path,
        remedy: $"Use contains to match one element, for example {{\"field\":\"{path}\",\"operator\":\"contains\",\"value\":…}}.");

    private static InvalidParameterException Mismatch(FieldSpec field, string expected, string? remedy = null) => new(
        $"Value for '{field.Path}' must be a {expected}: the field is indexed as {expected}.",
        field: field.Path,
        remedy: remedy ?? $"Send a {expected} value for '{field.Path}'.");

    /// <summary>algebra § 2: the first 255 UTF-8 bytes, never splitting a character.</summary>
    private static string Cut(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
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
}

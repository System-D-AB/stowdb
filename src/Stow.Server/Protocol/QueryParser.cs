using System;
using System.Collections.Generic;
using System.Text.Json;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// A single, authoritative query parser turning request JSON into a typed Query tree (R1.1, R2).
/// It is pure, synchronous, and has no database or server dependencies.
/// </summary>
public static class QueryParser
{
    private static readonly string[] AllowedTopLevelQuery = ["where", "sort", "take", "after", "select", "ids"];
    private static readonly string[] AllowedTopLevelCount = ["where"];
    private static readonly string[] AllowedTopLevelExplain = ["where", "sort", "take", "after", "select", "ids", "explain"];

    internal static readonly Dictionary<string, QueryOperator> OperatorMap = new(StringComparer.Ordinal)
    {
        ["eq"] = QueryOperator.Eq,
        ["in"] = QueryOperator.In,
        ["prefix"] = QueryOperator.Prefix,
        ["gt"] = QueryOperator.Gt,
        ["gte"] = QueryOperator.Gte,
        ["lt"] = QueryOperator.Lt,
        ["lte"] = QueryOperator.Lte,
        ["exists"] = QueryOperator.Exists,
        ["contains"] = QueryOperator.Contains
    };

    internal static readonly string[] SupportedOperators =
    [
        "eq", "in", "prefix", "gt", "gte", "lt", "lte", "exists", "contains"
    ];

    private static readonly string[] SupportedDirections = ["asc", "desc", "ascending", "descending"];

    internal const int MaxDepth = 8;
    internal const int MaxFanout = 32;
    internal const int MaxLeaves = 64;

    /// <summary>
    /// Parses a JSON query string into an immutable typed <see cref="Query"/> AST.
    /// </summary>
    public static Query Parse(string json, QueryParseMode mode = QueryParseMode.Query, string? queryStringPage = null)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        return Parse(doc.RootElement, mode, queryStringPage);
    }

    /// <summary>
    /// Parses a JSON query body into an immutable typed <see cref="Query"/> AST.
    /// </summary>
    public static Query Parse(JsonElement root, QueryParseMode mode = QueryParseMode.Query, string? queryStringPage = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new QueryParseException(
                "invalid_parameter",
                "The query body must be a JSON object.",
                "$",
                remedy: "Send a JSON object, e.g. {\"where\": { ... }}.");
        }

        var allowedKeys = mode switch
        {
            QueryParseMode.Count => AllowedTopLevelCount,
            QueryParseMode.Explain => AllowedTopLevelExplain,
            _ => AllowedTopLevelQuery
        };

        // 1. Validate top-level keys
        foreach (var prop in root.EnumerateObject())
        {
            if (mode == QueryParseMode.Count && !prop.NameEquals("where"))
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"The '_count' endpoint accepts only 'where'. Extra key '{prop.Name}' is not permitted.",
                    prop.Name,
                    remedy: $"Remove '{prop.Name}' from the '_count' request.");
            }

            if (!IsAllowed(prop.Name, allowedKeys))
            {
                var suggestion = FindSuggestion(prop.Name, allowedKeys);
                var remedy = suggestion is not null
                    ? $"Did you mean '{suggestion}'?"
                    : $"Allowed top-level keys are: {string.Join(", ", allowedKeys)}.";

                throw new QueryParseException(
                    "invalid_parameter",
                    $"Unknown top-level key '{prop.Name}'.",
                    prop.Name,
                    remedy);
            }
        }

        // 2. Parse take
        int take = 50;
        if (root.TryGetProperty("take", out var takeEl))
        {
            if (takeEl.ValueKind != JsonValueKind.Number || !takeEl.TryGetInt32(out var tVal))
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'take' parameter must be an integer between 1 and 1000.",
                    "take",
                    remedy: "Supply an integer between 1 and 1000.");
            }

            if (tVal <= 0)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"The 'take' parameter must be an integer between 1 and 1000. Got {tVal}.",
                    "take",
                    remedy: "Supply a positive integer between 1 and 1000.");
            }

            if (tVal > 1000)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"The 'take' parameter cannot exceed the ceiling of 1000. Got {tVal}.",
                    "take",
                    remedy: "Supply an integer between 1 and 1000.");
            }

            take = tVal;
        }

        // 3. Parse after
        string? after = null;
        bool hasBodyAfter = root.TryGetProperty("after", out var afterEl);
        if (hasBodyAfter && !string.IsNullOrEmpty(queryStringPage))
        {
            throw new QueryParseException(
                "invalid_parameter",
                "Cannot supply both '?page=' query parameter and body 'after'.",
                "after",
                remedy: "Use either body 'after' or '?page=', not both.");
        }

        if (hasBodyAfter)
        {
            if (afterEl.ValueKind != JsonValueKind.String)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'after' parameter must be a non-empty string.",
                    "after",
                    remedy: "Provide a valid continuation token or document ID string.");
            }
            var s = afterEl.GetString();
            if (string.IsNullOrWhiteSpace(s))
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'after' parameter must be a non-empty string.",
                    "after",
                    remedy: "Provide a valid continuation token or document ID string.");
            }
            after = DecodeContinuationToken(s);
        }
        else if (!string.IsNullOrEmpty(queryStringPage))
        {
            after = DecodeContinuationToken(queryStringPage);
        }

        // 4. Parse select
        List<string>? select = null;
        if (root.TryGetProperty("select", out var selectEl))
        {
            if (selectEl.ValueKind != JsonValueKind.Array)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'select' parameter must be an array of field paths.",
                    "select",
                    remedy: "Provide an array of field names, e.g. [\"status\", \"tier\"].");
            }

            select = new List<string>();
            int idx = 0;
            foreach (var item in selectEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "Each element in 'select' must be a non-empty field path string.",
                        $"select[{idx}]",
                        remedy: "Ensure all elements in 'select' are non-empty strings.");
                }
                select.Add(item.GetString()!);
                idx++;
            }
        }

        // 5. Parse ids
        List<QueryValue>? ids = null;
        if (root.TryGetProperty("ids", out var idsEl))
        {
            if (idsEl.ValueKind != JsonValueKind.Array)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'ids' parameter must be an array of document IDs.",
                    "ids",
                    remedy: "Provide an array of document IDs, e.g. [\"id1\", \"id2\"].");
            }

            var count = idsEl.GetArrayLength();
            if (count == 0)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'ids' parameter must not be empty.",
                    "ids",
                    remedy: "Provide at least one document ID in 'ids'.");
            }

            ids = new List<QueryValue>(count);
            int idx = 0;
            foreach (var item in idsEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString();
                    if (string.IsNullOrWhiteSpace(s))
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            "Each element in 'ids' must be a non-empty string or integer document ID.",
                            $"ids[{idx}]",
                            remedy: "Provide valid document ID strings or integers.");
                    }
                    ids.Add(new StringValue(s));
                }
                else if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var num))
                {
                    ids.Add(new NumberValue(num));
                }
                else
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "Each element in 'ids' must be a non-empty string or integer document ID.",
                        $"ids[{idx}]",
                        remedy: "Provide valid document ID strings or integers.");
                }
                idx++;
            }
        }

        // 6. Parse explain
        bool explain = false;
        if (root.TryGetProperty("explain", out var explainEl))
        {
            if (explainEl.ValueKind != JsonValueKind.True && explainEl.ValueKind != JsonValueKind.False)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'explain' parameter must be a boolean.",
                    "explain",
                    remedy: "Send 'explain': true or omit 'explain'.");
            }
            explain = explainEl.GetBoolean();
        }

        // 7. Parse sort
        SortKey? sort = null;
        if (root.TryGetProperty("sort", out var sortEl) && sortEl.ValueKind != JsonValueKind.Null)
        {
            sort = ParseSort(sortEl, "sort");
        }

        // 8. Parse where
        Filter? where = null;
        if (root.TryGetProperty("where", out var whereEl) && whereEl.ValueKind != JsonValueKind.Null)
        {
            int leafCount = 0;
            if (whereEl.ValueKind == JsonValueKind.String)
            {
                where = WhereText.Parse(whereEl.GetString()!, "where", ref leafCount);
            }
            else if (whereEl.ValueKind == JsonValueKind.Object)
            {
                where = ParseFilterObject(whereEl, "where", depth: 1, ref leafCount);
            }
            else
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'where' parameter must be a JSON object or a text predicate string.",
                    "where",
                    remedy: "Send a JSON object (e.g. {\"status\": \"paid\"}) or a text predicate (e.g. \"status eq paid\").");
            }
        }

        // R2.8: ids and where cannot combine
        if (ids is not null && where is not null)
        {
            throw new QueryParseException(
                "invalid_parameter",
                "The 'ids' parameter cannot be combined with 'where'.",
                "ids",
                remedy: "Query by IDs alone, or use 'where' for predicate queries.");
        }

        return new Query(where, sort, take, after, select, ids, explain);
    }

    private static Filter? ParseFilterObject(JsonElement el, string path, int depth, ref int leafCount)
    {
        if (depth > MaxDepth)
        {
            throw new QueryParseException(
                "shape_refused",
                $"Query exceeds the maximum predicate nesting depth of {MaxDepth}.",
                path,
                remedy: $"Flatten nested conditions to depth {MaxDepth} or less.");
        }

        var propCount = 0;
        string? compositionKey = null;
        JsonElement compositionEl = default;
        bool isLongForm = false;

        foreach (var prop in el.EnumerateObject())
        {
            propCount++;
            var name = prop.Name;

            if (name is "all" or "any" or "and" or "or")
            {
                if (compositionKey is not null)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "Cannot mix multiple composition keys in the same object.",
                        $"{path}.{name}",
                        remedy: "Use a single composition key ('and', 'or', 'all', 'any') per object.");
                }
                compositionKey = name;
                compositionEl = prop.Value;
            }
            else if (name is "ALL" or "ANY" or "AND" or "OR")
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Unknown key '{name}'. StowDB grammar keys are lowercase only.",
                    $"{path}.{name}",
                    remedy: $"Did you mean '{name.ToLowerInvariant()}'?");
            }
            else if (name is "field" or "operator")
            {
                // Long form is anchored on 'field' or 'operator' — deliberately **not** on 'value'.
                // Including 'value' made a document field actually named `value` unqueryable in
                // shorthand: {"where":{"value":1.5}} was read as a long-form predicate and refused
                // with "Predicate must specify 'field'". The 043 HTTP soak hit that on 4,06 % of its
                // reads — one indexed field in twenty-four (`telemetry.metrics.value`).
                // 'operator' is kept because a long form missing its 'field' is far more likely than
                // a document field named `operator`, and keeping it preserves the diagnosable
                // refusal for {"operator":"eq","value":…} (Stow.Server.Tests long_form_missing_field).
                // Residual, accepted and narrow: a document field named `field` or `operator`
                // still reads as long form and cannot be queried in shorthand.
                isLongForm = true;
            }
        }

        if (propCount == 0)
        {
            return null;
        }

        // Composition form
        if (compositionKey is not null)
        {
            if (propCount > 1)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Cannot mix composition key '{compositionKey}' with other properties in the same object.",
                    path,
                    remedy: "Place sibling conditions inside the composition array or combine them under an 'and'/'all'.");
            }

            return ParseComposition(compositionKey, compositionEl, $"{path}.{compositionKey}", depth, ref leafCount);
        }

        // Long form: {"field":"...","operator":"...","value":...}
        if (isLongForm)
        {
            return ParseLongForm(el, path, ref leafCount);
        }

        // Shorthand / Operator object form
        var filters = new List<Filter>();
        foreach (var prop in el.EnumerateObject())
        {
            var fieldName = prop.Name;
            var fieldPath = $"{path}.{fieldName}";

            // Check if user passed an operator at field position (e.g. {"where":{"not":...}})
            CheckUnsupportedOperator(fieldName, fieldPath);

            var filter = ParseFieldPredicate(fieldName, prop.Value, fieldPath, ref leafCount);
            filters.Add(filter);
        }

        if (filters.Count == 0) return null;
        if (filters.Count == 1) return filters[0];

        // Multi-field shorthand is an AND (D-J)
        return new AllOf(filters);
    }

    private static Filter ParseComposition(string key, JsonElement el, string path, int depth, ref int leafCount)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"The '{key}' composition key requires an array of where objects.",
                path,
                remedy: $"Provide an array of objects, e.g. {{\"{key}\": [ {{ ... }} ]}}.");
        }

        var count = el.GetArrayLength();
        if (count == 0)
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"The '{key}' array cannot be empty.",
                path,
                remedy: "Provide at least one condition in the composition array.");
        }

        if (count > MaxFanout)
        {
            throw new QueryParseException(
                "shape_refused",
                $"Query fanout of {count} exceeds the maximum allowed fanout of {MaxFanout}.",
                path,
                remedy: $"Reduce the number of conditions under '{key}' to {MaxFanout} or fewer.");
        }

        var children = new List<Filter>(count);
        int idx = 0;
        foreach (var item in el.EnumerateArray())
        {
            var childPath = $"{path}[{idx}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Each element in '{key}' must be a JSON object.",
                    childPath,
                    remedy: "Provide a JSON object for each element in the composition array.");
            }

            var childFilter = ParseFilterObject(item, childPath, depth + 1, ref leafCount);
            if (childFilter is not null)
            {
                children.Add(childFilter);
            }
            idx++;
        }

        if (children.Count == 1)
        {
            // Normalization: 1-child composition is the child itself (R4.2)
            return children[0];
        }

        return key is "all" or "and" ? new AllOf(children) : new AnyOf(children);
    }

    private static Filter ParseLongForm(JsonElement el, string path, ref int leafCount)
    {
        string? field = null;
        string? op = null;
        bool hasValue = false;
        JsonElement valueEl = default;
        var bounds = new Dictionary<string, (bool Inclusive, QueryValue Val)>(StringComparer.Ordinal);

        foreach (var prop in el.EnumerateObject())
        {
            var name = prop.Name;
            if (name.Equals("field", StringComparison.Ordinal))
            {
                if (prop.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.Value.GetString()))
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "Predicate 'field' must be a non-empty string.",
                        $"{path}.field",
                        remedy: "Specify a non-empty string for 'field'.");
                }
                field = prop.Value.GetString()!;
            }
            else if (name.Equals("operator", StringComparison.Ordinal))
            {
                if (prop.Value.ValueKind != JsonValueKind.String)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "Predicate 'operator' must be a string.",
                        $"{path}.operator",
                        remedy: "Specify an operator string, e.g. 'eq', 'in', 'range', etc.");
                }
                op = prop.Value.GetString()!;
            }
            else if (name.Equals("value", StringComparison.Ordinal))
            {
                hasValue = true;
                valueEl = prop.Value;
            }
            else if (name is "gt" or "gte" or "lt" or "lte")
            {
                var val = ParseScalarQueryValue(prop.Value, $"{path}.{name}", allowBoolean: false);
                bounds[name] = (name is "gte" or "lte", val);
            }
            else
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Unknown property '{name}' in predicate.",
                    $"{path}.{name}",
                    remedy: "Allowed long-form predicate properties are 'field', 'operator', 'value', 'gt', 'gte', 'lt', 'lte'.");
            }
        }

        if (field is null)
        {
            throw new QueryParseException(
                "invalid_parameter",
                "Predicate must specify 'field'.",
                $"{path}.field",
                remedy: "Specify 'field' in the predicate object.");
        }

        if (op is null)
        {
            throw new QueryParseException(
                "invalid_parameter",
                "Predicate must specify 'operator'.",
                $"{path}.operator",
                remedy: "Specify 'operator' (e.g. 'eq', 'in', 'range') in the predicate object.");
        }

        CheckUnsupportedOperator(op, $"{path}.operator");

        if (op.Equals("range", StringComparison.Ordinal))
        {
            IncrementLeaves(ref leafCount, path);
            Bound? lower = null;
            Bound? upper = null;

            if (bounds.TryGetValue("gte", out var gte)) lower = new Bound(gte.Inclusive, gte.Val);
            else if (bounds.TryGetValue("gt", out var gt)) lower = new Bound(gt.Inclusive, gt.Val);

            if (bounds.TryGetValue("lte", out var lte)) upper = new Bound(lte.Inclusive, lte.Val);
            else if (bounds.TryGetValue("lt", out var lt)) upper = new Bound(lt.Inclusive, lt.Val);

            if (lower is null && upper is null)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "Range predicate requires at least one bound ('gt', 'gte', 'lt', or 'lte').",
                    path,
                    remedy: "Specify at least one bound ('gt', 'gte', 'lt', or 'lte').");
            }

            return new RangePredicate(field, lower, upper);
        }

        var qOp = ParseOperatorName(op, $"{path}.operator");

        QueryValue queryVal;
        if (!hasValue)
        {
            if (qOp == QueryOperator.Exists)
            {
                queryVal = new BoolValue(true);
            }
            else
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Operator '{op}' requires a 'value' property.",
                    $"{path}.value",
                    remedy: $"Specify 'value' for operator '{op}'.");
            }
        }
        else
        {
            queryVal = ValidateAndConvertValue(field, qOp, valueEl, $"{path}.value");
        }
        IncrementLeaves(ref leafCount, path);

        if (qOp is QueryOperator.Gt or QueryOperator.Gte)
        {
            return new RangePredicate(field, new Bound(qOp == QueryOperator.Gte, queryVal), null);
        }
        if (qOp is QueryOperator.Lt or QueryOperator.Lte)
        {
            return new RangePredicate(field, null, new Bound(qOp == QueryOperator.Lte, queryVal));
        }

        return new Predicate(field, qOp, queryVal);
    }

    private static Filter ParseFieldPredicate(string field, JsonElement valEl, string path, ref int leafCount)
    {
        // Shorthand equality: string, number, bool
        if (valEl.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
        {
            IncrementLeaves(ref leafCount, path);
            var queryVal = ParseScalarQueryValue(valEl, path, allowBoolean: true);
            return new Predicate(field, QueryOperator.Eq, queryVal);
        }

        if (valEl.ValueKind == JsonValueKind.Null)
        {
            // D-L: eq null refuses with remedy exists
            throw new QueryParseException(
                "invalid_parameter",
                $"Equality comparison to null on field '{field}' is not supported.",
                path,
                remedy: "Use the 'exists' operator: true for present (including explicit null), false for absent.");
        }

        if (valEl.ValueKind == JsonValueKind.Array)
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"Array value is not supported for shorthand equality on '{field}'.",
                path,
                remedy: "Use the 'in' or 'contains' operator.");
        }

        if (valEl.ValueKind != JsonValueKind.Object)
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"Invalid value for field '{field}'.",
                path,
                remedy: "Provide a scalar value or operator object for this field.");
        }

        // Operator object: {"amount":{"gte":10,"lt":50}}
        var opCount = 0;
        var ops = new List<(string Name, JsonElement Value)>();

        foreach (var opProp in valEl.EnumerateObject())
        {
            opCount++;
            ops.Add((opProp.Name, opProp.Value));
        }

        if (opCount == 0)
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"Operator object for field '{field}' cannot be empty.",
                path,
                remedy: "Specify at least one operator in the operator object, e.g. {\"eq\": ...}.");
        }

        // Validate each operator
        foreach (var (opName, _) in ops)
        {
            CheckUnsupportedOperator(opName, $"{path}.{opName}");
        }

        if (opCount == 1)
        {
            var (opName, opValEl) = ops[0];
            var qOp = ParseOperatorName(opName, $"{path}.{opName}");
            var qVal = ValidateAndConvertValue(field, qOp, opValEl, $"{path}.{opName}");
            IncrementLeaves(ref leafCount, path);

            if (qOp is QueryOperator.Gt or QueryOperator.Gte)
            {
                return new RangePredicate(field, new Bound(qOp == QueryOperator.Gte, qVal), null);
            }
            if (qOp is QueryOperator.Lt or QueryOperator.Lte)
            {
                return new RangePredicate(field, null, new Bound(qOp == QueryOperator.Lte, qVal));
            }

            return new Predicate(field, qOp, qVal);
        }

        // Multiple operators on one field are allowed ONLY as a range
        Bound? lower = null;
        Bound? upper = null;

        foreach (var (opName, opValEl) in ops)
        {
            var qOp = ParseOperatorName(opName, $"{path}.{opName}");
            if (qOp is not (QueryOperator.Gt or QueryOperator.Gte or QueryOperator.Lt or QueryOperator.Lte))
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Conflicting operators on field '{field}'. Multiple operators on one field are allowed only as a range ('gt'/'gte' and 'lt'/'lte').",
                    path,
                    remedy: "Specify at most one lower bound ('gt'/'gte') and one upper bound ('lt'/'lte').");
            }

            var qVal = ValidateAndConvertValue(field, qOp, opValEl, $"{path}.{opName}");

            if (qOp is QueryOperator.Gt or QueryOperator.Gte)
            {
                if (lower is not null)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"Multiple lower bounds specified on field '{field}'.",
                        $"{path}.{opName}",
                        remedy: "Specify either 'gt' or 'gte', not both.");
                }
                lower = new Bound(qOp == QueryOperator.Gte, qVal);
            }
            else
            {
                if (upper is not null)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"Multiple upper bounds specified on field '{field}'.",
                        $"{path}.{opName}",
                        remedy: "Specify either 'lt' or 'lte', not both.");
                }
                upper = new Bound(qOp == QueryOperator.Lte, qVal);
            }
        }

        IncrementLeaves(ref leafCount, path);
        return new RangePredicate(field, lower, upper);
    }

    private static QueryOperator ParseOperatorName(string opName, string path)
    {
        if (OperatorMap.TryGetValue(opName, out var op))
        {
            return op;
        }

        var lower = opName.ToLowerInvariant();
        if (OperatorMap.ContainsKey(lower))
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"Unknown operator '{opName}'. Operators must be lowercase.",
                path,
                remedy: $"Did you mean '{lower}'?");
        }

        var suggestion = FindSuggestion(opName, SupportedOperators);
        var remedy = suggestion is not null
            ? $"Did you mean '{suggestion}'?"
            : $"Supported operators are: {string.Join(", ", SupportedOperators)}.";

        throw new QueryParseException(
            "invalid_parameter",
            $"Unknown operator '{opName}'.",
            path,
            remedy);
    }

    internal static void CheckUnsupportedOperator(string name, string path, int? position = null, string? token = null)
    {
        if (name.Equals("not", StringComparison.OrdinalIgnoreCase))
        {
            throw new QueryParseException(
                "shape_refused",
                "Inverted query operator 'not' is not supported.",
                path,
                remedy: "StowDB has a closed query surface (V30). Inverted queries ('not') cannot be answered by an index; query positive states instead or filter on the client.",
                position: position,
                token: token);
        }

        if (name.Equals("ne", StringComparison.OrdinalIgnoreCase))
        {
            throw new QueryParseException(
                "shape_refused",
                "Inequality operator 'ne' is not supported.",
                path,
                remedy: "StowDB has a closed query surface (V30). Inequality queries ('ne') cannot be answered by an index; query positive states or use 'in' for known alternatives.",
                position: position,
                token: token);
        }

        if (name.Equals("nin", StringComparison.OrdinalIgnoreCase))
        {
            throw new QueryParseException(
                "shape_refused",
                "Not-in operator 'nin' is not supported.",
                path,
                remedy: "StowDB has a closed query surface (V30). 'nin' cannot be answered by an index; query positive states or filter on the client.",
                position: position,
                token: token);
        }

        if (name.Equals("regex", StringComparison.OrdinalIgnoreCase))
        {
            throw new QueryParseException(
                "shape_refused",
                "Regular expression operator 'regex' is not supported.",
                path,
                remedy: "Regex queries are not supported on the indexed surface. Use 'prefix' for prefix matching.",
                position: position,
                token: token);
        }

        if (name.StartsWith('$'))
        {
            throw new QueryParseException(
                "shape_refused",
                $"Operator '{token ?? name}' is not supported: StowDB operators do not begin with '$'.",
                path,
                remedy: $"Use StowDB operators: {string.Join(", ", SupportedOperators)}.",
                position: position,
                token: token);
        }
    }

    private static QueryValue ValidateAndConvertValue(string field, QueryOperator op, JsonElement el, string path)
    {
        switch (op)
        {
            case QueryOperator.Eq:
                if (el.ValueKind == JsonValueKind.Null)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"Equality comparison to null on field '{field}' is not supported.",
                        path,
                        remedy: "Use the 'exists' operator: true for present (including explicit null), false for absent.");
                }
                return ParseScalarQueryValue(el, path, allowBoolean: true);

            case QueryOperator.In:
                if (el.ValueKind != JsonValueKind.Array)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"The 'in' operator requires a non-empty array of values.",
                        path,
                        remedy: "Provide a non-empty array of strings, numbers, or booleans.");
                }
                var len = el.GetArrayLength();
                if (len == 0)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"The 'in' operator requires a non-empty array with at least one value.",
                        path,
                        remedy: "Provide an array with at least one element.");
                }

                var items = new List<QueryValue>(len);
                JsonValueKind? kind = null;
                int idx = 0;
                foreach (var item in el.EnumerateArray())
                {
                    if (item.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            $"Elements of 'in' array must be scalar values (string, number, or boolean).",
                            $"{path}[{idx}]",
                            remedy: "Ensure all elements in the 'in' array are strings, numbers, or booleans.");
                    }

                    var itemKind = item.ValueKind is JsonValueKind.True or JsonValueKind.False ? JsonValueKind.True : item.ValueKind;
                    if (kind is null)
                    {
                        kind = itemKind;
                    }
                    else if (kind != itemKind)
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            "All elements in an 'in' array must be of the same type.",
                            path,
                            remedy: "Ensure all elements in the 'in' array have the same type.");
                    }

                    items.Add(ParseScalarQueryValue(item, $"{path}[{idx}]", allowBoolean: true));
                    idx++;
                }
                return new ListValue(items);

            case QueryOperator.Prefix:
                if (el.ValueKind != JsonValueKind.String)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "The 'prefix' operator requires a non-empty string value.",
                        path,
                        remedy: "Provide a non-empty string prefix.");
                }
                var s = el.GetString();
                if (string.IsNullOrEmpty(s))
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "The 'prefix' operator requires a non-empty string value.",
                        path,
                        remedy: "Provide a non-empty string prefix.");
                }
                return new StringValue(s);

            case QueryOperator.Gt:
            case QueryOperator.Gte:
            case QueryOperator.Lt:
            case QueryOperator.Lte:
                return ParseScalarQueryValue(el, path, allowBoolean: false);

            case QueryOperator.Exists:
                if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    var rawVal = el.ValueKind == JsonValueKind.String ? el.GetString() : el.GetRawText();
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"The 'exists' operator on '{field}' takes true or false, not '{rawVal}'.",
                        path,
                        remedy: $"Use {{\"field\":\"{field}\",\"operator\":\"exists\",\"value\":true}} to find documents that have the field, or {{\"field\":\"{field}\",\"operator\":\"eq\",\"value\":\"{rawVal}\"}} to match that value.");
                }
                return new BoolValue(el.GetBoolean());

            case QueryOperator.Contains:
                return ParseScalarQueryValue(el, path, allowBoolean: true);

            default:
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Unsupported operator '{op}'.",
                    path,
                    remedy: $"Supported operators are: {string.Join(", ", SupportedOperators)}.");
        }
    }

    private static QueryValue ParseScalarQueryValue(JsonElement el, string path, bool allowBoolean)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            return new StringValue(el.GetString()!);
        }

        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetDecimal(out var d))
            {
                return new NumberValue(d);
            }
            throw new QueryParseException("invalid_parameter", "Invalid number format.", path, remedy: "Provide a valid decimal or integer number.");
        }

        if (allowBoolean && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return new BoolValue(el.GetBoolean());
        }

        var expected = allowBoolean ? "string, number, or boolean" : "string or number";
        throw new QueryParseException(
            "invalid_parameter",
            $"Expected scalar value ({expected}).",
            path,
            remedy: $"Provide a {expected}.");
    }

    private static SortKey? ParseSort(JsonElement el, string path)
    {
        // 1. Array form
        if (el.ValueKind == JsonValueKind.Array)
        {
            var len = el.GetArrayLength();
            if (len == 0) return null;
            if (len > 1)
            {
                throw new QueryParseException(
                    "shape_refused",
                    "StowDB supports sorting by at most one key.",
                    path,
                    remedy: "Specify at most one sort field.");
            }

            int i = 0;
            foreach (var item in el.EnumerateArray())
            {
                return ParseSortItem(item, $"{path}[{i}]");
            }
            return null;
        }

        return ParseSortItem(el, path);
    }

    private static SortKey ParseSortItem(JsonElement el, string path)
    {
        // 1. String form: "status" or "-status"
        if (el.ValueKind == JsonValueKind.String)
        {
            var str = el.GetString();
            if (string.IsNullOrWhiteSpace(str) || str == "-")
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "Sort field name cannot be empty.",
                    path,
                    remedy: "Provide a valid field name to sort by.");
            }

            if (str.StartsWith('-'))
            {
                return new SortKey(str[1..], SortDirection.Descending);
            }
            return new SortKey(str, SortDirection.Ascending);
        }

        // 2. Object form: {"field":"status","direction":"desc"} or {"status":"desc"}
        if (el.ValueKind == JsonValueKind.Object)
        {
            bool hasField = false;
            string? fieldName = null;
            string? directionStr = null;
            int propCount = 0;

            foreach (var prop in el.EnumerateObject())
            {
                propCount++;
                if (prop.NameEquals("field"))
                {
                    hasField = true;
                    if (prop.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.Value.GetString()))
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            "Sort 'field' must be a non-empty string.",
                            $"{path}.field",
                            remedy: "Provide a non-empty field name.");
                    }
                    fieldName = prop.Value.GetString()!;
                }
                else if (prop.NameEquals("direction"))
                {
                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            "Sort 'direction' must be a string.",
                            $"{path}.direction",
                            remedy: "Specify direction as 'asc' or 'desc'.");
                    }
                    directionStr = prop.Value.GetString()!;
                }
            }

            if (hasField)
            {
                // Long form
                foreach (var prop in el.EnumerateObject())
                {
                    if (!prop.NameEquals("field") && !prop.NameEquals("direction"))
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            $"Unknown property '{prop.Name}' in sort object.",
                            $"{path}.{prop.Name}",
                            remedy: "Allowed properties in sort object are 'field' and 'direction'.");
                    }
                }

                var dir = ParseSortDirection(directionStr ?? "asc", $"{path}.direction");
                return new SortKey(fieldName!, dir);
            }

            // Field map: {"status":"desc"}
            if (propCount > 1)
            {
                throw new QueryParseException(
                    "shape_refused",
                    "StowDB supports sorting by at most one key.",
                    path,
                    remedy: "Specify at most one sort field.");
            }

            foreach (var prop in el.EnumerateObject())
            {
                var f = prop.Name;
                if (prop.Value.ValueKind != JsonValueKind.String)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "Sort direction must be a string ('asc' or 'desc').",
                        $"{path}.{f}",
                        remedy: "Specify direction as 'asc' or 'desc'.");
                }
                var dir = ParseSortDirection(prop.Value.GetString()!, $"{path}.{f}");
                return new SortKey(f, dir);
            }
        }

        throw new QueryParseException(
            "invalid_parameter",
            "The 'sort' parameter must be a string, sort object, or single-element array.",
            path,
            remedy: "Specify sort as a field string (e.g. \"status\"), object, or single-element array.");
    }

    private static SortDirection ParseSortDirection(string dirStr, string path)
    {
        var lower = dirStr.Trim().ToLowerInvariant();
        if (lower is "asc" or "ascending") return SortDirection.Ascending;
        if (lower is "desc" or "descending") return SortDirection.Descending;

        var suggestion = FindSuggestion(lower, SupportedDirections);
        var remedy = suggestion is not null ? $"Did you mean '{suggestion}'?" : "Allowed directions are 'asc' or 'desc'.";

        throw new QueryParseException(
            "invalid_parameter",
            $"Unknown sort direction '{dirStr}'.",
            path,
            remedy);
    }

    private static string DecodeContinuationToken(string token)
    {
        try
        {
            var bytes = Convert.FromBase64String(token);
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("lastId", out var lastId) &&
                lastId.ValueKind == JsonValueKind.String)
            {
                return lastId.GetString()!;
            }
        }
        catch
        {
            // Not a base64 continuation token; treat as raw ID
        }

        return token;
    }

    internal static void IncrementLeaves(ref int count, string path, int? position = null, string? token = null)
    {
        count++;
        if (count > MaxLeaves)
        {
            throw new QueryParseException(
                "shape_refused",
                $"Query exceeds the maximum allowed leaf conditions of {MaxLeaves}.",
                path,
                remedy: $"Reduce the number of query conditions to {MaxLeaves} or fewer.",
                position: position,
                token: token);
        }
    }

    private static bool IsAllowed(string name, string[] allowed)
    {
        for (int i = 0; i < allowed.Length; i++)
        {
            if (name.Equals(allowed[i], StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static string? FindSuggestion(string input, string[] candidates)
    {
        string? bestMatch = null;
        int bestDistance = int.MaxValue;

        var lowerInput = input.ToLowerInvariant();
        foreach (var candidate in candidates)
        {
            var dist = LevenshteinDistance(lowerInput, candidate.ToLowerInvariant());
            if (dist <= 2 && dist < bestDistance)
            {
                bestDistance = dist;
                bestMatch = candidate;
            }
        }

        return bestMatch;
    }

    public static int LevenshteinDistance(string s, string t)
    {
        if (string.IsNullOrEmpty(s)) return t?.Length ?? 0;
        if (string.IsNullOrEmpty(t)) return s.Length;

        int n = s.Length;
        int m = t.Length;
        int[,] d = new int[n + 1, m + 1];

        for (int i = 0; i <= n; d[i, 0] = i++) { }
        for (int j = 0; j <= m; d[0, j] = j++) { }

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                int cost = (t[j - 1] == s[i - 1]) ? 0 : 1;
                d[i, j] = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);
        }
    }

    return d[n, m];
    }
}

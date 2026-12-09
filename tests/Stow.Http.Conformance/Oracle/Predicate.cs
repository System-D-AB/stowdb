using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Stow.Http.Conformance.Oracle;

/// <summary>
/// Independent predicate evaluator implemented strictly according to Spec 036 Design § 3.2.
/// Shares NO code with the StowDB server engine.
/// </summary>
public static class Predicate
{
    public static bool Matches(JsonElement docRoot, JsonElement whereElement, bool ignoreCase = false, string assignedId = null)
    {
        if (whereElement.ValueKind != JsonValueKind.Object)
            return true;

        // Composition: "all" / "and"
        if ((whereElement.TryGetProperty("all", out var allEl) || whereElement.TryGetProperty("and", out allEl)) && allEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var clause in allEl.EnumerateArray())
            {
                if (!Matches(docRoot, clause, ignoreCase, assignedId))
                    return false;
            }
            return true;
        }

        // Composition: "any" / "or"
        if ((whereElement.TryGetProperty("any", out var anyEl) || whereElement.TryGetProperty("or", out anyEl)) && anyEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var clause in anyEl.EnumerateArray())
            {
                if (Matches(docRoot, clause, ignoreCase, assignedId))
                    return true;
            }
            return false;
        }

        // Shorthand predicate (038 Group D, 040 R5.2): an object with no "field" key is the
        // compact wire form used by all/any branches and short queries — { "name": value } or
        // { "name": { "gt": value } } or multi-field conjunction { "f1": v1, "f2": v2 }.
        // Each property is one predicate; the object is their conjunction.
        if (!whereElement.TryGetProperty("field", out _))
        {
            foreach (var prop in whereElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var inner in prop.Value.EnumerateObject())
                    {
                        var op = inner.Name;
                        var sval = inner.Value.Clone();
                        using var clauseDoc = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object>
                        {
                            ["field"] = prop.Name,
                            ["operator"] = op,
                            ["value"] = sval
                        }));
                        if (!Matches(docRoot, clauseDoc.RootElement, ignoreCase, assignedId))
                            return false;
                    }
                }
                else
                {
                    var sval = prop.Value.Clone();
                    using var clauseDoc = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        ["field"] = prop.Name,
                        ["operator"] = "eq",
                        ["value"] = sval
                    }));
                    if (!Matches(docRoot, clauseDoc.RootElement, ignoreCase, assignedId))
                        return false;
                }
            }
            return true;
        }

        // Simple clause: { "field": "...", "operator": "...", "value": ... }
        // Or { "field": "...", "eq": ... } shorthand or standard wire format
        string field = null;
        string op2 = null;
        JsonElement val = default;
        bool hasVal = false;

        if (whereElement.TryGetProperty("field", out var fEl))
        {
            field = fEl.GetString();
        }

        if (whereElement.TryGetProperty("operator", out var opEl))
        {
            op2 = opEl.GetString();
        }

        if (whereElement.TryGetProperty("value", out var vEl))
        {
            val = vEl;
            hasVal = true;
        }

        if (string.IsNullOrEmpty(field) || string.IsNullOrEmpty(op2))
            return true;

        bool isPresent = TryGetNestedProperty(docRoot, field, out var docVal, assignedId);

        return EvaluateOperator(op2.ToLowerInvariant(), isPresent, docVal, hasVal ? val : default, ignoreCase);
    }

    private static bool EvaluateOperator(string op, bool isPresent, JsonElement docVal, JsonElement queryVal, bool ignoreCase)
    {
        switch (op)
        {
            case "exists":
            {
                bool expected = queryVal.ValueKind != JsonValueKind.False;
                if (!isPresent)
                    return !expected;

                // Spec 041 / V40 (2026-09-17): an array is present — [] is present, like
                // any other value. (Before V40 this rule read an empty array as absent, per 024 § 13.2.)
                // exists: true -> present with value, [] or present and null (V24)
                // exists: false -> field absent from document
                return expected;
            }

            case "eq":
            {
                if (!isPresent || docVal.ValueKind == JsonValueKind.Null)
                    return false;

                if (docVal.ValueKind == JsonValueKind.Array)
                {
                    // Array eq: an element equals the query value
                    foreach (var item in docVal.EnumerateArray())
                    {
                        if (ValuesEqual(item, queryVal, ignoreCase))
                            return true;
                    }
                    return false;
                }

                return ValuesEqual(docVal, queryVal, ignoreCase);
            }

            case "contains":
            {
                if (!isPresent || docVal.ValueKind != JsonValueKind.Array)
                    return false;

                foreach (var item in docVal.EnumerateArray())
                {
                    if (ValuesEqual(item, queryVal, ignoreCase))
                        return true;
                }
                return false;
            }

            case "in":
            {
                if (!isPresent || docVal.ValueKind == JsonValueKind.Null)
                    return false;

                if (queryVal.ValueKind != JsonValueKind.Array)
                    return false;

                if (docVal.ValueKind == JsonValueKind.Array)
                {
                    foreach (var docItem in docVal.EnumerateArray())
                    {
                        foreach (var target in queryVal.EnumerateArray())
                        {
                            if (ValuesEqual(docItem, target, ignoreCase))
                                return true;
                        }
                    }
                    return false;
                }

                foreach (var target in queryVal.EnumerateArray())
                {
                    if (ValuesEqual(docVal, target, ignoreCase))
                        return true;
                }
                return false;
            }

            case "prefix":
            {
                if (!isPresent || docVal.ValueKind != JsonValueKind.String || queryVal.ValueKind != JsonValueKind.String)
                    return false;

                var str = docVal.GetString()!;
                var prefix = queryVal.GetString()!;

                if (DateTimeOffset.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtDoc) &&
                    DateTimeOffset.TryParse(prefix, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtPrefix))
                {
                    return dtDoc.ToUniversalTime() == dtPrefix.ToUniversalTime();
                }

                return ignoreCase
                    ? str.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    : str.StartsWith(prefix, StringComparison.Ordinal);
            }

            case "gt":
            case "gte":
            case "lt":
            case "lte":
            {
                if (!isPresent || docVal.ValueKind == JsonValueKind.Null)
                    return false;

                int? cmp = CompareElements(docVal, queryVal, ignoreCase);
                if (!cmp.HasValue)
                    return false;

                return op switch
                {
                    "gt" => cmp.Value > 0,
                    "gte" => cmp.Value >= 0,
                    "lt" => cmp.Value < 0,
                    "lte" => cmp.Value <= 0,
                    _ => false
                };
            }

            default:
                return false;
        }
    }

    private static bool ValuesEqual(JsonElement a, JsonElement b, bool ignoreCase)
    {
        if (a.ValueKind == JsonValueKind.Null && b.ValueKind == JsonValueKind.Null)
            return true;

        if (a.ValueKind == JsonValueKind.String && b.ValueKind == JsonValueKind.String)
        {
            var strA = a.GetString()!;
            var strB = b.GetString()!;

            // Check if both are RFC3339 timestamps
            if (DateTimeOffset.TryParse(strA, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtA) &&
                DateTimeOffset.TryParse(strB, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtB))
            {
                return dtA.ToUniversalTime() == dtB.ToUniversalTime();
            }

            return ignoreCase
                ? string.Equals(strA, strB, StringComparison.OrdinalIgnoreCase)
                : string.Equals(strA, strB, StringComparison.Ordinal);
        }

        if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
        {
            return a.GetDecimal() == b.GetDecimal();
        }

        if ((a.ValueKind is JsonValueKind.True or JsonValueKind.False) &&
            (b.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            return a.GetBoolean() == b.GetBoolean();
        }

        return false;
    }

    private static int? CompareElements(JsonElement a, JsonElement b, bool ignoreCase)
    {
        if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
        {
            return a.GetDecimal().CompareTo(b.GetDecimal());
        }

        if ((a.ValueKind is JsonValueKind.True or JsonValueKind.False) &&
            (b.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            return a.GetBoolean().CompareTo(b.GetBoolean());
        }

        if (a.ValueKind == JsonValueKind.String && b.ValueKind == JsonValueKind.String)
        {
            var strA = a.GetString()!;
            var strB = b.GetString()!;

            if (DateTimeOffset.TryParse(strA, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtA) &&
                DateTimeOffset.TryParse(strB, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtB))
            {
                return dtA.ToUniversalTime().CompareTo(dtB.ToUniversalTime());
            }

            return ignoreCase
                ? string.Compare(strA.ToLowerInvariant(), strB.ToLowerInvariant(), StringComparison.Ordinal)
                : string.Compare(strA, strB, StringComparison.Ordinal);
        }

        return null; // Cross-type comparison matches nothing
    }

    public static bool TryGetNestedProperty(JsonElement element, string path, out JsonElement result, string assignedId = null)
    {
        result = default;

        if (string.Equals(path, "id", StringComparison.OrdinalIgnoreCase))
        {
            if (element.TryGetProperty("id", out var idProp) || element.TryGetProperty("Id", out idProp))
            {
                result = idProp;
                return true;
            }

            if (!string.IsNullOrEmpty(assignedId))
            {
                using var idDoc = JsonDocument.Parse($"\"{assignedId}\"");
                result = idDoc.RootElement.Clone();
                return true;
            }
        }

        if (element.ValueKind != JsonValueKind.Object)
            return false;

        var parts = path.Split('.');
        var current = element;

        foreach (var part in parts)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out var next))
            {
                return false;
            }
            current = next;
        }

        result = current;
        return true;
    }
}

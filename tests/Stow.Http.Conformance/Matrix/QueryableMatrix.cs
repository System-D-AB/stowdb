using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Stow.Http.Conformance.Corpus;

namespace Stow.Http.Conformance.Matrix;

public sealed record QueryShape(
    string Box,
    string Field,
    string Operator,
    object Value,
    bool IsAdvertised,
    bool IgnoreCase,
    string StableId,
    string RequestJson,
    bool IsSorted = false);

public static class QueryableMatrix
{
    private static readonly string[] AllCandidateOperators =
    {
        "eq", "in", "prefix", "gt", "gte", "lt", "lte", "exists", "contains"
    };

    public static async Task<IReadOnlyList<QueryShape>> GenerateForBoxAsync(
        HttpClient client,
        string boxName,
        IReadOnlyList<CorpusDocument> corpus,
        IReadOnlyDictionary<string, string> idToKey = null)
    {
        // 1. Fetch _queryable from server
        var reply = await client.GetAsync($"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{boxName}/_queryable");
        if (!reply.IsSuccessStatusCode)
        {
            var err = await reply.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Failed to GET _queryable for '{boxName}': {err}");
        }

        var json = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);

        var advertisedOperatorsByField = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var fieldTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fieldIsArray = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var fieldIgnoreCase = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.TryGetProperty("fields", out var fieldsEl) && fieldsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fieldsEl.EnumerateArray())
            {
                var path = f.GetProperty("path").GetString()!;
                var type = f.GetProperty("type").GetString()!;
                var isArr = f.TryGetProperty("isArray", out var aEl) && aEl.GetBoolean();
                var isIc = f.TryGetProperty("ignoreCase", out var icEl) && icEl.GetBoolean();

                fieldTypes[path] = type;
                fieldIsArray[path] = isArr;
                fieldIgnoreCase[path] = isIc;

                var ops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (f.TryGetProperty("supportedOperators", out var opsEl) && opsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var op in opsEl.EnumerateArray())
                    {
                        ops.Add(op.GetString()!);
                    }
                }
                advertisedOperatorsByField[path] = ops;
            }
        }

        var indexDirections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var compoundIndexMap = new List<(List<string> Fields, string Direction)>();
        if (doc.RootElement.TryGetProperty("indexes", out var indexesEl) && indexesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var idx in indexesEl.EnumerateArray())
            {
                var dir = idx.TryGetProperty("direction", out var dEl) ? dEl.GetString() : "Ascending";
                if (idx.TryGetProperty("fields", out var fArr) && fArr.ValueKind == JsonValueKind.Array)
                {
                    var fList = fArr.EnumerateArray().Select(x => x.GetString()!).ToList();
                    compoundIndexMap.Add((fList, dir ?? "Ascending"));
                    if (fList.Count == 1)
                    {
                        indexDirections[fList[0]] = dir ?? "Ascending";
                    }
                }
            }
        }

        // 2. Extract candidate argument values from corpus
        var sampleValuesByField = ExtractSampleValues(corpus, fieldTypes, idToKey);

        var shapes = new List<QueryShape>();

        foreach (var (field, type) in fieldTypes)
        {
            var advertisedOps = advertisedOperatorsByField.GetValueOrDefault(field) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var isArray = fieldIsArray.GetValueOrDefault(field);
            var isIc = fieldIgnoreCase.GetValueOrDefault(field);
            var values = sampleValuesByField.GetValueOrDefault(field) ?? GetDefaultFallbackValues(type, isArray);

            foreach (var op in AllCandidateOperators)
            {
                bool isAdv = advertisedOps.Contains(op);

                if (op == "exists")
                {
                    // Test exists: true and exists: false
                    AddShape(shapes, boxName, field, op, true, isAdv, isIc, idToKey);
                    AddShape(shapes, boxName, field, op, false, isAdv, isIc, idToKey);
                }
                else if (op == "in")
                {
                    // Test IN with 2 elements
                    if (values.Count >= 2)
                    {
                        AddShape(shapes, boxName, field, op, new[] { values[0], values[1] }, isAdv, isIc, idToKey);
                    }
                    else if (values.Count == 1)
                    {
                        AddShape(shapes, boxName, field, op, new[] { values[0] }, isAdv, isIc, idToKey);
                    }
                }
                else
                {
                    foreach (var val in values)
                    {
                        AddShape(shapes, boxName, field, op, val, isAdv, isIc, idToKey);
                    }
                }
            }

            // Generate Sort Shapes for scalar fields
            if (!isArray && !field.Equals("id", StringComparison.OrdinalIgnoreCase))
            {
                bool isAscAdv = compoundIndexMap.Any(idx =>
                    idx.Fields.Count == 1 &&
                    idx.Fields[0].Equals(field, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(idx.Direction, "Ascending", StringComparison.OrdinalIgnoreCase));

                bool isDescAdv = compoundIndexMap.Any(idx =>
                    idx.Fields.Count == 1 &&
                    idx.Fields[0].Equals(field, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(idx.Direction, "Descending", StringComparison.OrdinalIgnoreCase));

                // Standalone Sort Shapes
                AddSortShape(shapes, boxName, field, "asc", isAscAdv, isIc);
                AddSortShape(shapes, boxName, field, "desc", isDescAdv, isIc);

                // Combined Eq Filter + Sort Shapes
                if (values.Count > 0)
                {
                    bool isFilteredAscAdv = compoundIndexMap.Any(idx =>
                        idx.Fields.Count >= 2 &&
                        idx.Fields[0].Equals(field, StringComparison.OrdinalIgnoreCase) &&
                        idx.Fields[1].Equals(field, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(idx.Direction, "Ascending", StringComparison.OrdinalIgnoreCase));

                    bool isFilteredDescAdv = compoundIndexMap.Any(idx =>
                        idx.Fields.Count >= 2 &&
                        idx.Fields[0].Equals(field, StringComparison.OrdinalIgnoreCase) &&
                        idx.Fields[1].Equals(field, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(idx.Direction, "Descending", StringComparison.OrdinalIgnoreCase));

                    AddFilteredSortShape(shapes, boxName, field, "asc", values[0], isFilteredAscAdv, isIc, idToKey);
                    AddFilteredSortShape(shapes, boxName, field, "desc", values[0], isFilteredDescAdv, isIc, idToKey);
                }
            }
        }

        // Generate multi-field shorthand and nested composition shapes (Spec 040 Task E2 / R5.2, R6.4)
        var scalarCandidateFields = fieldTypes
            .Where(kvp => !fieldIsArray[kvp.Key] && !kvp.Key.Equals("id", StringComparison.OrdinalIgnoreCase) && sampleValuesByField.ContainsKey(kvp.Key) && sampleValuesByField[kvp.Key].Count > 0)
            .Select(kvp => kvp.Key)
            .ToList();

        if (scalarCandidateFields.Count >= 2)
        {
            var f1 = scalarCandidateFields[0];
            var f2 = scalarCandidateFields[1];
            var v1 = sampleValuesByField[f1][0];
            var v2 = sampleValuesByField[f2][0];
            var v1Str = FormatValueForId(v1, idToKey);
            var v2Str = FormatValueForId(v2, idToKey);

            // 1. Multi-field shorthand: {"where":{"f1":v1,"f2":v2},"take":1000}
            var shorthandId = $"{boxName}.{f1}+{f2}.shorthand";
            var shorthandJson = JsonSerializer.Serialize(new
            {
                where = new Dictionary<string, object>
                {
                    [f1] = v1,
                    [f2] = v2
                },
                take = 1000
            });
            shapes.Add(new QueryShape(boxName, $"{f1}+{f2}", "shorthand", $"{v1Str}+{v2Str}", true, false, shorthandId, shorthandJson, IsSorted: false));

            // 2. Nested composition (all of any): {"where":{"all":[{"f1":v1},{"any":[{"f2":v2}]}]},"take":1000}
            var nestedId = $"{boxName}.{f1}+{f2}.nested.all_any";
            var nestedJson = JsonSerializer.Serialize(new
            {
                where = new Dictionary<string, object>
                {
                    ["all"] = new object[]
                    {
                        new Dictionary<string, object> { [f1] = v1 },
                        new Dictionary<string, object>
                        {
                            ["any"] = new object[]
                            {
                                new Dictionary<string, object> { [f2] = v2 }
                            }
                        }
                    }
                },
                take = 1000
            });
            shapes.Add(new QueryShape(boxName, $"{f1}+{f2}", "nested-all-any", $"{v1Str}+{v2Str}", true, false, nestedId, nestedJson, IsSorted: false));

            // 3. Synonym and/or: {"where":{"and":[{"f1":v1},{"or":[{"f2":v2}]}]},"take":1000}
            var synonymId = $"{boxName}.{f1}+{f2}.nested.and_or";
            var synonymJson = JsonSerializer.Serialize(new
            {
                where = new Dictionary<string, object>
                {
                    ["and"] = new object[]
                    {
                        new Dictionary<string, object> { [f1] = v1 },
                        new Dictionary<string, object>
                        {
                            ["or"] = new object[]
                            {
                                new Dictionary<string, object> { [f2] = v2 }
                            }
                        }
                    }
                },
                take = 1000
            });
            shapes.Add(new QueryShape(boxName, $"{f1}+{f2}", "nested-and-or", $"{v1Str}+{v2Str}", true, false, synonymId, synonymJson, IsSorted: false));
        }

        return shapes;
    }

    private static void AddShape(
        List<QueryShape> shapes,
        string box,
        string field,
        string op,
        object val,
        bool isAdv,
        bool isIc,
        IReadOnlyDictionary<string, string> idToKey)
    {
        var valStr = FormatValueForId(val, idToKey);
        var stableId = $"{box}.{field}.{op}.{valStr}";

        var requestObj = new
        {
            where = new
            {
                field = field,
                @operator = op,
                value = val
            },
            take = 1000
        };

        var reqJson = JsonSerializer.Serialize(requestObj);
        shapes.Add(new QueryShape(box, field, op, val, isAdv, isIc, stableId, reqJson, IsSorted: false));
    }

    private static void AddSortShape(
        List<QueryShape> shapes,
        string box,
        string field,
        string direction,
        bool isAdv,
        bool isIc)
    {
        var stableId = $"{box}.{field}.sort.{direction}";
        var requestObj = new
        {
            sort = new { field = field, direction = direction },
            take = 1000
        };
        var reqJson = JsonSerializer.Serialize(requestObj);
        shapes.Add(new QueryShape(box, field, "sort", direction, isAdv, isIc, stableId, reqJson, IsSorted: true));
    }

    private static void AddFilteredSortShape(
        List<QueryShape> shapes,
        string box,
        string field,
        string direction,
        object filterValue,
        bool isAdv,
        bool isIc,
        IReadOnlyDictionary<string, string> idToKey)
    {
        var valStr = FormatValueForId(filterValue, idToKey);
        var stableId = $"{box}.{field}.eq.{valStr}.sort.{direction}";
        var requestObj = new
        {
            where = new
            {
                field = field,
                @operator = "eq",
                value = filterValue
            },
            sort = new { field = field, direction = direction },
            take = 1000
        };
        var reqJson = JsonSerializer.Serialize(requestObj);
        shapes.Add(new QueryShape(box, field, "eq+sort", filterValue, isAdv, isIc, stableId, reqJson, IsSorted: true));
    }

    private static string FormatValueForId(object val, IReadOnlyDictionary<string, string> idToKey = null)
    {
        if (val is null) return "null";
        if (val is string s)
        {
            if (idToKey != null && idToKey.TryGetValue(s, out var logicalKey))
            {
                return $"\"{logicalKey}\"";
            }
            return $"\"{s.Replace("\"", "\\\"")}\"";
        }
        if (val is Array arr)
        {
            var items = new List<string>();
            foreach (var item in arr) items.Add(FormatValueForId(item, idToKey));
            return $"[{string.Join(",", items)}]";
        }
        return val.ToString();
    }

    private static Dictionary<string, List<object>> ExtractSampleValues(
        IReadOnlyList<CorpusDocument> corpus,
        IReadOnlyDictionary<string, string> fieldTypes,
        IReadOnlyDictionary<string, string> idToKey)
    {
        var dict = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);

        // Include ID values if available
        if (idToKey != null && idToKey.Count > 0)
        {
            dict["id"] = new List<object>();
            foreach (var id in idToKey.Keys.Take(2))
            {
                if (long.TryParse(id, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var longVal))
                    dict["id"].Add(longVal);
                else
                    dict["id"].Add(id);
            }
        }

        foreach (var doc in corpus)
        {
            using var j = JsonDocument.Parse(doc.Json);
            foreach (var prop in j.RootElement.EnumerateObject())
            {
                if (!dict.ContainsKey(prop.Name))
                    dict[prop.Name] = new List<object>();

                if (prop.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in prop.Value.EnumerateArray())
                    {
                        var obj = ConvertJsonElement(item);
                        if (obj != null && !dict[prop.Name].Contains(obj))
                            dict[prop.Name].Add(obj);
                    }
                }
                else if (prop.Value.ValueKind != JsonValueKind.Null)
                {
                    var obj = ConvertJsonElement(prop.Value);
                    if (obj != null && !dict[prop.Name].Contains(obj))
                        dict[prop.Name].Add(obj);
                }
            }
        }

        // Add a non-existing value per field to test empty matches
        foreach (var (k, list) in dict)
        {
            var type = fieldTypes.GetValueOrDefault(k)?.ToLowerInvariant();

            if (k.Equals("id", StringComparison.OrdinalIgnoreCase))
            {
                if (list.Count > 0 && list[0] is long)
                    list.Add(999999999L);
                else
                    list.Add("00000000000000000000000000000000");
            }
            else if (type == "timestamp")
            {
                list.Add("1999-01-01T00:00:00Z");
            }
            else if (type == "numeric" || (list.Count > 0 && list[0] is decimal))
            {
                list.Add(99999999.99m);
            }
            else if (type == "boolean")
            {
                // Booleans have true and false
            }
            else
            {
                list.Add("non_existent_value_xyz");
            }
        }

        return dict;
    }

    private static object ConvertJsonElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static List<object> GetDefaultFallbackValues(string type, bool isArray)
    {
        return type.ToLowerInvariant() switch
        {
            "numeric" => new List<object> { 0m, 100m, 999999m },
            "boolean" => new List<object> { true, false },
            "timestamp" => new List<object> { "2026-01-01T00:00:00Z" },
            _ => new List<object> { "sample", "test" }
        };
    }
}

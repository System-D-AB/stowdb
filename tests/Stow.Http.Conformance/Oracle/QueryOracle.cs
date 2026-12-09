using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Stow.Http.Conformance.Corpus;

namespace Stow.Http.Conformance.Oracle;

/// <summary>
/// Independent query oracle evaluating JSON documents against query requests (R1.1, R1.2, R1.3).
/// Returns ordered corpus Keys (or IDs if mapped).
/// </summary>
public static class QueryOracle
{
    public static IReadOnlyList<string> Evaluate(
        IEnumerable<CorpusDocument> corpus,
        JsonElement queryBody,
        bool ignoreCase = false,
        IReadOnlyDictionary<string, string> keyToId = null)
    {
        var matches = new List<(CorpusDocument Doc, JsonDocument Parsed)>();

        JsonElement whereClause = default;
        bool hasWhere = queryBody.ValueKind == JsonValueKind.Object && queryBody.TryGetProperty("where", out whereClause);

        foreach (var doc in corpus)
        {
            var parsed = JsonDocument.Parse(doc.Json);
            string assignedId = keyToId != null && keyToId.TryGetValue(doc.Key, out var id) ? id : null;
            if (!hasWhere || Predicate.Matches(parsed.RootElement, whereClause, ignoreCase, assignedId))
            {
                matches.Add((doc, parsed));
            }
        }

        // Without a sort, results are in id order (protocol: paging is `WHERE id > @after ORDER BY id`). Insertion
        // order is not id order: two UUIDv7 ids minted in the same millisecond differ only in random bits.
        matches.Sort((a, b) =>
        {
            var idA = keyToId != null && keyToId.TryGetValue(a.Doc.Key, out var valIdA) ? valIdA : a.Doc.Key;
            var idB = keyToId != null && keyToId.TryGetValue(b.Doc.Key, out var valIdB) ? valIdB : b.Doc.Key;
            return string.Compare(idA, idB, StringComparison.OrdinalIgnoreCase);
        });

        // Apply Sort if present
        if (queryBody.ValueKind == JsonValueKind.Object && queryBody.TryGetProperty("sort", out var sortEl))
        {
            string sortField = null;
            string sortDir = "asc";

            if (sortEl.ValueKind == JsonValueKind.String)
            {
                sortField = sortEl.GetString();
            }
            else if (sortEl.ValueKind == JsonValueKind.Object)
            {
                if (sortEl.TryGetProperty("field", out var fEl))
                    sortField = fEl.GetString();
                if (sortEl.TryGetProperty("direction", out var dEl))
                    sortDir = dEl.GetString() ?? "asc";
            }
            else if (sortEl.ValueKind == JsonValueKind.Array && sortEl.GetArrayLength() > 0)
            {
                var first = sortEl[0];
                if (first.ValueKind == JsonValueKind.Object)
                {
                    if (first.TryGetProperty("field", out var fEl))
                        sortField = fEl.GetString();
                    if (first.TryGetProperty("direction", out var dEl))
                        sortDir = dEl.GetString() ?? "asc";
                }
                else if (first.ValueKind == JsonValueKind.String)
                {
                    sortField = first.GetString();
                }
            }

            if (!string.IsNullOrEmpty(sortField))
            {
                bool isDesc = string.Equals(sortDir, "desc", StringComparison.OrdinalIgnoreCase);

                matches.Sort((a, b) =>
                {
                    bool hasA = Predicate.TryGetNestedProperty(a.Parsed.RootElement, sortField, out var valA) && valA.ValueKind != JsonValueKind.Null;
                    bool hasB = Predicate.TryGetNestedProperty(b.Parsed.RootElement, sortField, out var valB) && valB.ValueKind != JsonValueKind.Null;

                    int cmp;
                    if (!hasA && !hasB) cmp = 0;
                    else if (!hasA) cmp = -1;
                    else if (!hasB) cmp = 1;
                    else
                    {
                        cmp = CompareSortElements(valA, valB, ignoreCase);
                    }

                    if (cmp != 0)
                    {
                        return isDesc ? -cmp : cmp;
                    }

                    var idA = keyToId != null && keyToId.TryGetValue(a.Doc.Key, out var valIdA) ? valIdA : a.Doc.Key;
                    var idB = keyToId != null && keyToId.TryGetValue(b.Doc.Key, out var valIdB) ? valIdB : b.Doc.Key;
                    return string.Compare(idA, idB, StringComparison.OrdinalIgnoreCase);
                });
            }
        }

        // Apply Take
        IEnumerable<(CorpusDocument Doc, JsonDocument Parsed)> finalSequence = matches;
        if (queryBody.ValueKind == JsonValueKind.Object && queryBody.TryGetProperty("take", out var takeEl) && takeEl.TryGetInt32(out var take))
        {
            if (take >= 0)
            {
                finalSequence = finalSequence.Take(take);
            }
        }

        var results = finalSequence.Select(m => m.Doc.Key).ToList();

        // Dispose JsonDocuments
        foreach (var m in matches)
        {
            m.Parsed.Dispose();
        }

        return results;
    }

    private static int CompareSortElements(JsonElement a, JsonElement b, bool ignoreCase)
    {
        if (a.ValueKind == JsonValueKind.Null && b.ValueKind == JsonValueKind.Null) return 0;
        if (a.ValueKind == JsonValueKind.Null) return -1;
        if (b.ValueKind == JsonValueKind.Null) return 1;

        if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
        {
            return a.GetDecimal().CompareTo(b.GetDecimal());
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
                ? string.Compare(strA, strB, StringComparison.OrdinalIgnoreCase)
                : string.Compare(strA, strB, StringComparison.Ordinal);
        }

        if ((a.ValueKind is JsonValueKind.True or JsonValueKind.False) &&
            (b.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            return a.GetBoolean().CompareTo(b.GetBoolean());
        }

        return 0;
    }
}

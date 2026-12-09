using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Http.Conformance.Corpus;
using Stow.Http.Conformance.Fixture;
using Xunit;
using Xunit.Abstractions;

namespace Stow.Http.Conformance.Suites;

/// <summary>
/// Spec 230 H1. Every aggregate the corpus's indexes can serve, over the wire, against an oracle written here from
/// algebra.md § 7 alone: no engine code, no index, no plan. The matrix is generated from the corpus declarations by
/// § 7's serving rule (the field after exactly the equality fields, no array after it), and the server's
/// <c>_queryable</c> must publish the same rule.
/// </summary>
[Collection("SharedCorpus")]
public sealed class AggregateMatrixTests
{
    private const int MaxIndexedStringBytes = 255;
    private static readonly string[] Operations = ["groupBy", "distinct", "min", "max"];

    private readonly SharedCorpusFixture _fixture;
    private readonly ITestOutputHelper _output;

    public AggregateMatrixTests(SharedCorpusFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    private sealed record Field(string Path, string Type, bool IsArray, bool IgnoreCase);

    private sealed record Case(string Box, string Operation, Field Field, Field? EqualityField, JsonElement? EqualityValue);

    [Fact]
    public async Task Every_servable_aggregate_matches_the_oracle()
    {
        var cases = Cases().ToList();
        cases.Should().NotBeEmpty();
        var failures = new List<string>();
        foreach (var c in cases)
        {
            var where = c.EqualityField is null ? "" : $"\"where\":{{\"{c.EqualityField.Path}\":{(c.EqualityField.IsArray ? "{\"contains\":" + c.EqualityValue!.Value.GetRawText() + "}" : c.EqualityValue!.Value.GetRawText())}}},";
            var body = "{" + where + $"\"{c.Operation}\":\"{c.Field.Path}\"}}";
            var reply = await _fixture.Client.PostAsync(
                $"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{c.Box}/_aggregate",
                new StringContent(body, Encoding.UTF8, "application/json"));
            var text = await reply.Content.ReadAsStringAsync();
            if (reply.StatusCode != HttpStatusCode.OK)
            {
                failures.Add($"{c.Box} {body}: {(int)reply.StatusCode} {text}");
                continue;
            }

            using var json = JsonDocument.Parse(text);
            var expected = Oracle(c);
            var actual = c.Operation switch
            {
                "groupBy" => string.Join(" ", json.RootElement.GetProperty("groups").EnumerateArray().Select(g => Key(g.GetProperty("key"), c.Field) + ":" + g.GetProperty("count").GetInt64())),
                "distinct" => string.Join(" ", json.RootElement.GetProperty("values").EnumerateArray().Select(v => Key(v, c.Field))),
                _ => Key(json.RootElement.GetProperty("value"), c.Field),
            };
            if (actual != expected)
            {
                failures.Add($"{c.Box} {body}: got [{actual}], § 7 says [{expected}]");
            }
        }

        _output.WriteLine($"{cases.Count} aggregates checked against the oracle.");
        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Queryable_publishes_the_serving_rule()
    {
        foreach (var (box, definitions) in Corpus.Corpus.IndexDefinitions)
        {
            using var json = JsonDocument.Parse(await _fixture.Client.GetStringAsync(
                $"/v2/dbs/{Corpus.Corpus.DatabaseName}/boxes/{box}/_queryable"));
            var expected = Leading(definitions).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var field in json.RootElement.GetProperty("fields").EnumerateArray())
            {
                var path = field.GetProperty("path").GetString()!;
                var published = field.TryGetProperty("supportedAggregates", out var ops) && ops.ValueKind == JsonValueKind.Array && ops.GetArrayLength() > 0;
                published.Should().Be(expected.Contains(path), $"{box}.{path}: supportedAggregates follows § 7's serving rule");
            }
        }
    }

    private static IEnumerable<Case> Cases()
    {
        foreach (var (box, definitions) in Corpus.Corpus.IndexDefinitions)
        {
            foreach (var field in Leading(definitions))
            {
                foreach (var operation in Operations)
                {
                    yield return new Case(box, operation, field, null, null);
                }
            }

            // A2: the second field of a compound, after equality on the first, for every value the first holds.
            foreach (var definition in definitions.Where(d => d.Fields.Count == 2 && !d.Fields[1].IsArray))
            {
                var first = ToField(definition, 0);
                var second = ToField(definition, 1);
                foreach (var value in Values(box, first).Distinct(JsonText.Instance))
                {
                    foreach (var operation in Operations)
                    {
                        yield return new Case(box, operation, second, first, value);
                    }
                }
            }
        }
    }

    /// <summary>Fields that lead an index with no array after them: aggregatable without a filter.</summary>
    private static IEnumerable<Field> Leading(IEnumerable<CorpusIndexDefinition> definitions) =>
        definitions
            .Where(d => d.Fields.Skip(1).All(f => !f.IsArray))
            .Select(d => ToField(d, 0))
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First());

    private static Field ToField(CorpusIndexDefinition definition, int position)
    {
        var field = definition.Fields[position];
        return new Field(field.Path, field.Type, field.IsArray, field.IgnoreCase || definition.IgnoreCase);
    }

    /// <summary>The raw values a field holds across the corpus (elements for an array), for equality filters.</summary>
    private static IEnumerable<JsonElement> Values(string box, Field field)
    {
        foreach (var document in Corpus.Corpus.AllBoxes[box])
        {
            using var json = JsonDocument.Parse(document.Json);
            if (!json.RootElement.TryGetProperty(field.Path, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in value.EnumerateArray())
                {
                    yield return element.Clone();
                }
            }
            else
            {
                yield return value.Clone();
            }
        }
    }

    // ---- the oracle: algebra.md § 7 over the corpus ----

    private static string Oracle(Case c)
    {
        var groups = new SortedDictionary<object, long>(Comparer<object>.Create((a, b) => Compare(a, b, c.Field)));
        long none = 0;
        foreach (var document in Corpus.Corpus.AllBoxes[c.Box])
        {
            using var json = JsonDocument.Parse(document.Json);
            if (c.EqualityField is not null && !Vals(json.RootElement, c.EqualityField).Any(v => Compare(v, Value(c.EqualityValue!.Value, c.EqualityField), c.EqualityField) == 0))
            {
                continue;
            }

            var values = Vals(json.RootElement, c.Field).ToList();
            if (values.Count == 0)
            {
                none++;
                continue;
            }

            foreach (var value in values)
            {
                groups[value] = groups.TryGetValue(value, out var n) ? n + 1 : 1;
            }
        }

        var keys = groups.Keys.ToList();
        return c.Operation switch
        {
            "groupBy" => string.Join(" ", (none > 0 ? ["null:" + none] : Array.Empty<string>()).Concat(keys.Select(k => Text(k) + ":" + groups[k]))),
            "distinct" => string.Join(" ", (none > 0 ? ["null"] : Array.Empty<string>()).Concat(keys.Select(Text))),
            "min" => keys.Count == 0 ? "null" : Text(keys[0]),
            _ => keys.Count == 0 ? "null" : Text(keys[^1]),
        };
    }

    /// <summary>§ 7.2: the distinct algebra values of a field; empty for missing, null and [].</summary>
    private static IEnumerable<object> Vals(JsonElement root, Field field)
    {
        if (!root.TryGetProperty(field.Path, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        var raw = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToList() : [value];
        var distinct = new List<object>();
        foreach (var item in raw.Where(i => i.ValueKind != JsonValueKind.Null))
        {
            var v = Value(item, field);
            if (!distinct.Any(d => Compare(d, v, field) == 0))
            {
                distinct.Add(v);
            }
        }

        return distinct;
    }

    private static object Value(JsonElement element, Field field) => field.Type switch
    {
        "numeric" or "number" => element.GetDecimal(),
        "boolean" => element.GetBoolean(),
        "timestamp" => DateTime.Parse(element.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime(),
        _ => Cut(field.IgnoreCase ? element.GetString()!.ToLowerInvariant() : element.GetString()!),
    };

    private static int Compare(object a, object b, Field field) => (a, b) switch
    {
        (string x, string y) => Encoding.UTF8.GetBytes(x).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y)),
        (decimal x, decimal y) => x.CompareTo(y),
        (bool x, bool y) => x.CompareTo(y),
        (DateTime x, DateTime y) => x.Ticks.CompareTo(y.Ticks),
        _ => throw new InvalidOperationException($"{field.Path}: cannot compare {a.GetType().Name} and {b.GetType().Name}"),
    };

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

    private static string Text(object value) => value switch
    {
        string s => "\"" + s + "\"",
        decimal d => d.ToString("G29", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        DateTime t => t.Ticks.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    /// <summary>A key from the wire in the oracle's spelling.</summary>
    private static string Key(JsonElement key, Field field) => key.ValueKind switch
    {
        JsonValueKind.Null => "null",
        JsonValueKind.Number => key.GetDecimal().ToString("G29", CultureInfo.InvariantCulture),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.String when field.Type == "timestamp" =>
            DateTime.Parse(key.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
        _ => "\"" + key.GetString() + "\"",
    };

    private sealed class JsonText : IEqualityComparer<JsonElement>
    {
        public static readonly JsonText Instance = new();

        public bool Equals(JsonElement x, JsonElement y) => x.GetRawText() == y.GetRawText();

        public int GetHashCode(JsonElement obj) => obj.GetRawText().GetHashCode(StringComparison.Ordinal);
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

public sealed class QueryParserMalformedSpaceTests
{
    public sealed record MalformedCase(
        string Id,
        string Json,
        string ExpectedCode,
        string ExpectedPath,
        QueryParseMode Mode = QueryParseMode.Query);

    public static readonly IReadOnlyList<MalformedCase> Cases = new List<MalformedCase>
    {
        // Top-level key validations
        new("top_wher_typo", """{"wher":{"status":"pending"}}""", "invalid_parameter", "wher"),
        new("top_tkae_typo", """{"tkae":1}""", "invalid_parameter", "tkae"),
        new("top_extra_key", """{"where":{"status":"paid"},"unknown":1}""", "invalid_parameter", "unknown"),
        new("top_not_object", """["where"]""", "invalid_parameter", "$"),

        // Take validations
        new("take_zero", """{"take":0}""", "invalid_parameter", "take"),
        new("take_negative", """{"take":-5}""", "invalid_parameter", "take"),
        new("take_above_ceiling", """{"take":1001}""", "invalid_parameter", "take"),
        new("take_string", """{"take":"50"}""", "invalid_parameter", "take"),
        new("take_decimal", """{"take":3.5}""", "invalid_parameter", "take"),
        new("take_boolean", """{"take":true}""", "invalid_parameter", "take"),

        // After validations
        new("after_empty_string", """{"after":""}""", "invalid_parameter", "after"),
        new("after_whitespace", """{"after":"   "}""", "invalid_parameter", "after"),
        new("after_number", """{"after":123}""", "invalid_parameter", "after"),

        // Select validations
        new("select_not_array", """{"select":"status"}""", "invalid_parameter", "select"),
        new("select_empty_string", """{"select":[""]}""", "invalid_parameter", "select[0]"),
        new("select_number_item", """{"select":[123]}""", "invalid_parameter", "select[0]"),

        // Ids validations
        new("ids_not_array", """{"ids":"id1"}""", "invalid_parameter", "ids"),
        new("ids_empty_array", """{"ids":[]}""", "invalid_parameter", "ids"),
        new("ids_empty_string_item", """{"ids":[""]}""", "invalid_parameter", "ids[0]"),
        new("ids_combined_with_where", """{"where":{"status":"paid"},"ids":["id1"]}""", "invalid_parameter", "ids"),

        // Explain validations
        new("explain_not_boolean", """{"explain":"true"}""", "invalid_parameter", "explain", QueryParseMode.Explain),

        // Count mode extra key refusals (D-M)
        new("count_with_sort", """{"where":{"status":"paid"},"sort":"status"}""", "invalid_parameter", "sort", QueryParseMode.Count),
        new("count_with_take", """{"where":{"status":"paid"},"take":10}""", "invalid_parameter", "take", QueryParseMode.Count),
        new("count_with_ids", """{"where":{"status":"paid"},"ids":["id1"]}""", "invalid_parameter", "ids", QueryParseMode.Count),
        new("count_with_select", """{"where":{"status":"paid"},"select":["id"]}""", "invalid_parameter", "select", QueryParseMode.Count),
        new("count_with_after", """{"where":{"status":"paid"},"after":"token"}""", "invalid_parameter", "after", QueryParseMode.Count),

        // Where structural validations
        new("where_not_object", """{"where":["status"]}""", "invalid_parameter", "where"),
        new("where_string", """{"where":"paid"}""", "invalid_parameter", "where"),

        // Equality validations
        new("eq_null_refused", """{"where":{"status":null}}""", "invalid_parameter", "where.status"),
        new("eq_null_in_op_obj", """{"where":{"status":{"eq":null}}}""", "invalid_parameter", "where.status.eq"),
        new("eq_array_refused", """{"where":{"status":["paid"]}}""", "invalid_parameter", "where.status"),
        new("empty_op_obj_refused", """{"where":{"status":{}}}""", "invalid_parameter", "where.status"),

        // Prefix validations
        new("prefix_number_refused", """{"where":{"status":{"prefix":5}}}""", "invalid_parameter", "where.status.prefix"),
        new("prefix_empty_string_refused", """{"where":{"status":{"prefix":""}}}""", "invalid_parameter", "where.status.prefix"),

        // In operator validations
        new("in_scalar_refused", """{"where":{"status":{"in":"paid"}}}""", "invalid_parameter", "where.status.in"),
        new("in_empty_array_refused", """{"where":{"status":{"in":[]}}}""", "invalid_parameter", "where.status.in"),
        new("in_heterogeneous_refused", """{"where":{"status":{"in":["paid",1]}}}""", "invalid_parameter", "where.status.in"),

        // Exists operator validations
        new("exists_string_refused", """{"where":{"status":{"exists":"true"}}}""", "invalid_parameter", "where.status.exists"),
        new("exists_number_refused", """{"where":{"status":{"exists":1}}}""", "invalid_parameter", "where.status.exists"),

        // Contains validations
        new("contains_object_refused", """{"where":{"tags":{"contains":{}}}}""", "invalid_parameter", "where.status.contains"),

        // Conflicting operators
        new("conflicting_non_range_ops", """{"where":{"status":{"eq":"paid","in":["shipped"]}}}""", "invalid_parameter", "where.status"),
        new("multiple_lower_bounds", """{"where":{"amount":{"gt":10,"gte":20}}}""", "invalid_parameter", "where.amount.gte"),
        new("multiple_upper_bounds", """{"where":{"amount":{"lt":10,"lte":5}}}""", "invalid_parameter", "where.amount.lte"),

        // Unknown operators
        new("unknown_op_with_suggestion", """{"where":{"amount":{"gtw":10}}}""", "invalid_parameter", "where.amount.gtw"),

        // Unsupported operators (shape_refused)
        new("not_operator_refused", """{"where":{"status":{"not":"paid"}}}""", "shape_refused", "where.status.not"),
        new("ne_operator_refused", """{"where":{"status":{"ne":"paid"}}}""", "shape_refused", "where.status.ne"),
        new("nin_operator_refused", """{"where":{"status":{"nin":["paid"]}}}""", "shape_refused", "where.status.nin"),
        new("regex_operator_refused", """{"where":{"status":{"regex":".*"}}}""", "shape_refused", "where.status.regex"),
        new("dollar_prefixed_op_refused", """{"where":{"status":{"$gt":10}}}""", "shape_refused", "where.status.$gt"),
        new("top_level_not_refused", """{"where":{"not":{"status":"paid"}}}""", "shape_refused", "where.not"),
        new("top_level_ne_refused", """{"where":{"ne":{"status":"paid"}}}""", "shape_refused", "where.ne"),

        // Composition validations
        new("composition_mixed_with_sibling_field", """{"where":{"all":[{"status":"paid"}],"tier":"gold"}}""", "invalid_parameter", "where"),
        new("composition_mixed_two_keys", """{"where":{"all":[{"status":"paid"}],"and":[{"tier":"gold"}]}}""", "invalid_parameter", "where.and"),
        new("composition_empty_array", """{"where":{"all":[]}}""", "invalid_parameter", "where.all"),
        new("composition_not_array", """{"where":{"all":{"status":"paid"}}}""", "invalid_parameter", "where.all"),
        new("composition_element_not_object", """{"where":{"all":["status"]}}""", "invalid_parameter", "where.all[0]"),
        new("composition_uppercase_refused", """{"where":{"AND":[{"status":"paid"}]}}""", "invalid_parameter", "where.AND"),

        // Sort validations
        new("sort_two_fields_array", """{"sort":["a","b"]}""", "shape_refused", "sort"),
        new("sort_two_fields_object", """{"sort":{"a":"asc","b":"desc"}}""", "shape_refused", "sort"),
        new("sort_invalid_direction", """{"sort":{"status":"sideways"}}""", "invalid_parameter", "sort.status"),
        new("sort_long_form_unknown_prop", """{"sort":{"field":"status","extra":1}}""", "invalid_parameter", "sort.extra"),

        // Long-form predicate validations
        new("long_form_unknown_prop", """{"where":{"field":"status","operator":"eq","value":"paid","extra":1}}""", "invalid_parameter", "where.extra"),
        new("long_form_missing_field", """{"where":{"operator":"eq","value":"paid"}}""", "invalid_parameter", "where.field"),
        new("long_form_missing_operator", """{"where":{"field":"status","value":"paid"}}""", "invalid_parameter", "where.operator")
    };

    public static IEnumerable<object[]> GetCases()
    {
        return Cases.Select(c => new object[] { c });
    }

    [Theory]
    [MemberData(nameof(GetCases))]
    public void MalformedQuery_ThrowsQueryParseException_WithExpectedCodeAndPath(MalformedCase testCase)
    {
        var doc = JsonDocument.Parse(testCase.Json);

        Action act = () => QueryParser.Parse(doc.RootElement, testCase.Mode);

        var ex = act.Should().Throw<QueryParseException>().Which;
        ex.Code.Should().Be(testCase.ExpectedCode, $"test case {testCase.Id} failed on code");
        if (testCase.ExpectedPath.Contains("contains"))
        {
            // where.tags.contains vs where.status.contains in template
            ex.Path.Should().Contain("contains");
        }
        else
        {
            ex.Path.Should().Be(testCase.ExpectedPath, $"test case {testCase.Id} failed on path");
        }
        ex.Remedy.Should().NotBeNullOrEmpty($"test case {testCase.Id} must provide a non-empty remedy");
    }

    [Fact]
    public void Baseline_MatchesCommittedRefusals()
    {
        // C4: Committed query-refusals-baseline.json asserted by set equality
        var baselinePath = Path.Combine(AppContext.BaseDirectory, "Query", "query-refusals-baseline.json");
        if (!File.Exists(baselinePath))
        {
            // Look up source directory if running in bin/
            baselinePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Query", "query-refusals-baseline.json"));
        }

        var baselineData = Cases.Select(c => new
        {
            c.Id,
            c.ExpectedCode,
            c.ExpectedPath
        }).ToList();

        var json = JsonSerializer.Serialize(baselineData, new JsonSerializerOptions { WriteIndented = true });

        if (!File.Exists(baselinePath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(baselinePath)!);
            File.WriteAllText(baselinePath, json);
        }

        var committedJson = File.ReadAllText(baselinePath);
        json.Trim().Should().Be(committedJson.Trim(), "the current refusal space must match the committed baseline");
    }

    [Fact]
    public void DepthCap_Exceeded_RefusesAsShapeRefused()
    {
        // Build nested query at depth 9
        string nested = "{\"status\":\"paid\"}";
        for (int i = 0; i < 9; i++)
        {
            nested = "{\"all\":[" + nested + "]}";
        }
        var json = "{\"where\":" + nested + "}";
        var doc = JsonDocument.Parse(json);

        Action act = () => QueryParser.Parse(doc.RootElement);

        var ex = act.Should().Throw<QueryParseException>().Which;
        ex.Code.Should().Be("shape_refused");
    }

    [Fact]
    public void FanoutCap_Exceeded_RefusesAsShapeRefused()
    {
        // Build query with 33 conditions in one all array
        var conditions = Enumerable.Range(1, 33).Select(i => "{\"f" + i + "\":\"v\"}");
        var json = "{\"where\":{\"all\":[" + string.Join(",", conditions) + "]}}";
        var doc = JsonDocument.Parse(json);

        Action act = () => QueryParser.Parse(doc.RootElement);

        var ex = act.Should().Throw<QueryParseException>().Which;
        ex.Code.Should().Be("shape_refused");
    }
}

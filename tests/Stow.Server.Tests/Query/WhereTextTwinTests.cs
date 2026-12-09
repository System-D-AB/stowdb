#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

/// <summary>
/// Spec 015 R1.2, R6.1: every text <c>where</c> parses to the exact <see cref="Stow.Engine.Query"/> tree
/// its JSON twin produces.
/// </summary>
public sealed class WhereTextTwinTests
{
    public static IEnumerable<object[]> TwinCases()
    {
        // Protocol § 5 table (design § 5)
        yield return ["status eq paid", """{"status":"paid"}"""];
        yield return ["status eq paid and tier eq gold", """{"status":"paid","tier":"gold"}"""];
        yield return ["total gte 100", """{"total":{"gte":100}}"""];
        yield return ["total gte 50 and total lt 500", """{"total":{"gte":50,"lt":500}}"""];
        yield return ["status in [paid, shipped]", """{"status":{"in":["paid","shipped"]}}"""];
        yield return ["email exists false", """{"email":{"exists":false}}"""];
        yield return [
            "status eq paid and (tier eq gold or total gte 1000)",
            """{"all":[{"status":"paid"},{"any":[{"tier":"gold"},{"total":{"gte":1000}}]}]}"""
        ];

        // Single-bound range operators (gt, gte, lt, lte)
        yield return ["total gt 10", """{"total":{"gt":10}}"""];
        yield return ["total lt 500", """{"total":{"lt":500}}"""];
        yield return ["total lte 500", """{"total":{"lte":500}}"""];
        yield return ["createdAt gte 2026-10-01T00:00:00Z", """{"createdAt":{"gte":"2026-10-01T00:00:00Z"}}"""];

        // Range fold order independence & non-adjacent fold inside 'and'
        yield return ["total lt 500 and total gte 50", """{"total":{"gte":50,"lt":500}}"""];
        yield return [
            "total gte 50 and status eq paid and total lt 500",
            """{"all":[{"total":{"gte":50,"lt":500}},{"status":"paid"}]}"""
        ];
        yield return [
            "status eq paid and total gte 50 and total lt 500",
            """{"all":[{"status":"paid"},{"total":{"gte":50,"lt":500}}]}"""
        ];

        // Array paths, multiple contains on the same array path, dotted paths, prefix & exists
        yield return ["tags[] contains urgent", """{"tags[]":{"contains":"urgent"}}"""];
        yield return ["order.items[].sku contains S1", """{"order.items[].sku":{"contains":"S1"}}"""];
        yield return [
            "tags[] contains a and tags[] contains b",
            """{"all":[{"tags[]":{"contains":"a"}},{"tags[]":{"contains":"b"}}]}"""
        ];
        yield return ["tags[] exists true", """{"tags[]":{"exists":true}}"""];
        yield return ["customer.email prefix \"alice@\"", """{"customer.email":{"prefix":"alice@"}}"""];

        // Literals, bare words, leading-zero codes, UUIDv7s, quoted keywords, quoted strings with JSON escapes
        yield return ["zip eq 00123", """{"zip":"00123"}"""];
        yield return ["id eq 01913542498172909396325820981620", """{"id":"01913542498172909396325820981620"}"""];
        yield return ["code eq 019135e12", """{"code":"019135e12"}"""];
        yield return ["sku eq \"1001\"", """{"sku":"1001"}"""];
        yield return ["word eq \"and\"", """{"word":"and"}"""];
        yield return ["flag eq \"true\"", """{"flag":"true"}"""];
        yield return ["status eq null", """{"status":"null"}"""];
        yield return [
            "note eq \"line 1\\n\\\"quoted\\\"\\\\tab\\t\\u00e9\"",
            "{\"note\":\"line 1\\n\\\"quoted\\\"\\\\tab\\t\\u00e9\"}"
        ];

        // Numerals: 0, negative, decimal, scientific exponent
        yield return ["count eq 0", """{"count":0}"""];
        yield return ["delta eq -3.5", """{"delta":-3.5}"""];
        yield return ["amount eq 123.45", """{"amount":123.45}"""];
        yield return ["amount eq 1.5e3", """{"amount":1500}"""];

        // Booleans & case-insensitive keywords (field names remain case-sensitive)
        yield return ["active eq true", """{"active":true}"""];
        yield return ["active eq false", """{"active":false}"""];
        yield return [
            "STATUS EQ paid AND (tier Eq gold OR active eQ TRUE)",
            """{"all":[{"STATUS":"paid"},{"any":[{"tier":"gold"},{"active":true}]}]}"""
        ];

        // Single and homogeneous multi-element 'in' lists
        yield return ["status in [paid]", """{"status":{"in":["paid"]}}"""];
        yield return ["code in [1, 2, 3]", """{"code":{"in":[1,2,3]}}"""];
        yield return ["active in [true, false]", """{"active":{"in":[true,false]}}"""];
    }

    [Theory]
    [MemberData(nameof(TwinCases))]
    public void TextWhere_MatchesJsonTwin(string textWhere, string jsonWhere)
    {
        var textBody = $$"""{"where":{{JsonSerializer.Serialize(textWhere)}}}""";
        var jsonBody = $$"""{"where":{{jsonWhere}}}""";

        var parsedText = QueryParser.Parse(textBody);
        var parsedJson = QueryParser.Parse(jsonBody);

        parsedText.Should().Be(parsedJson);

        // Spec 015 R4.1 / design § 3: canonical JSON round-trips to the exact same Query record.
        var canonical = QueryWriter.ToCanonicalJson(parsedText);
        QueryParser.Parse(canonical).Should().Be(parsedText);
    }

    [Fact]
    public void TextWhere_TopLevelKeysWorkIdenticallyToJson()
    {
        var textBody = """{"where":"status eq paid and total gte 10","sort":"-createdAt","take":25,"select":["status","total"],"explain":true}""";
        var jsonBody = """{"where":{"all":[{"status":"paid"},{"total":{"gte":10}}]},"sort":"-createdAt","take":25,"select":["status","total"],"explain":true}""";

        var parsedText = QueryParser.Parse(textBody, QueryParseMode.Explain);
        var parsedJson = QueryParser.Parse(jsonBody, QueryParseMode.Explain);

        parsedText.Should().Be(parsedJson);
    }

    [Fact]
    public void Boundary_MaxDepth8_Valid()
    {
        // 7 nested groups -> leaves sit at depth 8 (equal to QueryParser MaxDepth = 8)
        var text = "a eq 1 and b1 eq 1";
        var json = """{"all":[{"a":1},{"b1":1}]}""";
        for (int i = 2; i <= 7; i++)
        {
            text = $"({text}) and b{i} eq {i}";
            json = $$"""{"all":[{{json}},{"b{{i}}":{{i}}}]}""";
        }

        var parsedText = QueryParser.Parse($$"""{"where":{{JsonSerializer.Serialize(text)}}}""");
        var parsedJson = QueryParser.Parse($$"""{"where":{{json}}}""");

        parsedText.Should().Be(parsedJson);
    }

    [Fact]
    public void Boundary_MaxFanout32_Valid()
    {
        var text = string.Join(" or ", Enumerable.Range(1, 32).Select(i => $"f{i} eq {i}"));
        var json = "{\"any\":[" + string.Join(",", Enumerable.Range(1, 32).Select(i => $$"""{"f{{i}}":{{i}}}""")) + "]}";

        var parsedText = QueryParser.Parse($$"""{"where":{{JsonSerializer.Serialize(text)}}}""");
        var parsedJson = QueryParser.Parse($$"""{"where":{{json}}}""");

        parsedText.Should().Be(parsedJson);
    }

    [Fact]
    public void Boundary_MaxLeaves64_WithFoldedRange_Valid()
    {
        // Two groups of 32 predicates (or 63 predicates + 1 two-bound range = 64 leaves total)
        var group1 = string.Join(" and ", Enumerable.Range(1, 31).Select(i => $"a{i} eq {i}"));
        group1 += " and total gte 10 and total lt 50"; // +1 folded range leaf = 32 leaves, 32 branches
        var group2 = string.Join(" and ", Enumerable.Range(1, 32).Select(i => $"b{i} eq {i}")); // 32 leaves

        var text = $"({group1}) or ({group2})";

        var jsonG1 = Enumerable.Range(1, 31).Select(i => $$"""{"a{{i}}":{{i}}}""").Append("""{"total":{"gte":10,"lt":50}}""");
        var jsonG2 = Enumerable.Range(1, 32).Select(i => $$"""{"b{{i}}":{{i}}}""");
        var json = "{\"any\":[{\"all\":[" + string.Join(",", jsonG1) + "]},{\"all\":[" + string.Join(",", jsonG2) + "]}]}";

        var parsedText = QueryParser.Parse($$"""{"where":{{JsonSerializer.Serialize(text)}}}""");
        var parsedJson = QueryParser.Parse($$"""{"where":{{json}}}""");

        parsedText.Should().Be(parsedJson);
    }
}

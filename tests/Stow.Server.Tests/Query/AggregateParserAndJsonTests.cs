using System;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

/// <summary>Spec 230 F5: the <c>_aggregate</c> grammar (R2.2) and how answers are written (R2.3–R2.4).</summary>
public sealed class AggregateParserAndJsonTests
{
    private static AggregateRequest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return AggregateParser.Parse(doc.RootElement, AggregateLimits.Default);
    }

    [Theory]
    [InlineData("""{"groupBy":"status"}""", AggregateOperation.GroupBy)]
    [InlineData("""{"distinct":"status"}""", AggregateOperation.Distinct)]
    [InlineData("""{"min":"total"}""", AggregateOperation.Min)]
    [InlineData("""{"max":"total"}""", AggregateOperation.Max)]
    public void Each_operation_names_its_field(string json, AggregateOperation expected)
    {
        var request = Parse(json);
        request.Operation.Should().Be(expected);
        request.Where.Should().BeNull();
        request.Limits.Should().Be(AggregateLimits.Default);
    }

    [Fact]
    public void Where_uses_the_query_grammar_unchanged()
    {
        var request = Parse("""{"where":{"site":1,"total":{"gte":5}},"groupBy":"status"}""");
        request.Field.Should().Be("status");
        request.Where.Should().BeOfType<AllOf>();
    }

    [Theory]
    [InlineData("""{"groupBy":"a","min":"b"}""", "min")]
    [InlineData("""{"groupBy":"a","sort":"a"}""", "sort")]
    [InlineData("""{"groupBy":"a","take":5}""", "take")]
    [InlineData("""{"groupBy":"a","ids":["x"]}""", "ids")]
    [InlineData("""{"where":{"a":1}}""", "$")]
    [InlineData("""{}""", "$")]
    [InlineData("""{"groupBy":""}""", "groupBy")]
    [InlineData("""{"distinct":["a"]}""", "distinct")]
    [InlineData("""[]""", "$")]
    [InlineData("""{"groupby":"a"}""", "groupby")]
    public void A_malformed_body_is_refused_naming_the_key(string json, string field)
    {
        var act = () => Parse(json);
        act.Should().Throw<QueryParseException>().Which.Path.Should().Be(field);
    }

    [Fact]
    public void A_misspelt_operation_suggests_the_right_one()
    {
        var act = () => Parse("""{"groupby":"a"}""");
        act.Should().Throw<QueryParseException>().Which.Remedy.Should().Contain("groupBy");
    }

    [Fact]
    public void A_where_error_keeps_the_query_grammar_refusal()
    {
        var act = () => Parse("""{"where":{"a":{"ne":1}},"groupBy":"a"}""");
        act.Should().Throw<Exception>();
    }

    [Fact]
    public void Groups_are_written_with_typed_keys_and_null_first()
    {
        var result = AggregateResult.ForGroups("k",
        [
            new AggregateGroup(null, 2),
            new AggregateGroup("ärla", 1),
            new AggregateGroup(1500.00m, 3),
            new AggregateGroup(true, 4),
            new AggregateGroup(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), 5),
            new AggregateGroup(Guid.Parse("0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b"), 6),
        ]);

        using var json = JsonDocument.Parse(AggregateJson.Write(result));
        var groups = json.RootElement.GetProperty("groups");
        json.RootElement.GetProperty("aggregate").GetString().Should().Be("groupBy");
        groups[0].GetProperty("key").ValueKind.Should().Be(JsonValueKind.Null);
        groups[1].GetProperty("key").GetString().Should().Be("ärla");
        groups[2].GetProperty("key").GetRawText().Should().Be("1500");
        groups[3].GetProperty("key").GetBoolean().Should().BeTrue();
        groups[4].GetProperty("key").GetString().Should().Be("2026-01-02T03:04:05.0000000Z");
        groups[5].GetProperty("key").GetString().Should().Be("0190a1b2c3d47e5f8a9b0c1d2e3f4a5b");
        groups[5].GetProperty("count").GetInt64().Should().Be(6);
    }

    [Theory]
    [InlineData("0.10", "0.1")]
    [InlineData("-1.50", "-1.5")]
    [InlineData("20.0", "20")]
    [InlineData("0", "0")]
    [InlineData("100", "100")]
    public void Numbers_are_written_in_their_shortest_exact_form(string value, string expected) =>
        AggregateJson.Shortest(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(expected);

    [Fact]
    public void Distinct_and_extremes_have_their_own_shapes()
    {
        Encoding.UTF8.GetString(AggregateJson.Write(AggregateResult.ForDistinct("s", [null, "a"])))
            .Should().Be("""{"aggregate":"distinct","field":"s","values":[null,"a"]}""");
        Encoding.UTF8.GetString(AggregateJson.Write(AggregateResult.ForExtreme(AggregateOperation.Max, "t", null)))
            .Should().Be("""{"aggregate":"max","field":"t","value":null}""");
    }
}

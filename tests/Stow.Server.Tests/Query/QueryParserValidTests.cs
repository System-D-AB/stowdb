using System.Collections.Generic;
using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

public sealed class QueryParserValidTests
{
    private static JsonElement ParseJson(string json)
    {
        return JsonDocument.Parse(json).RootElement;
    }

    [Fact]
    public void Shorthand_SingleField_ParsesToPredicate()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"status":"paid"}}"""));
        q.Where.Should().Be(new Predicate("status", QueryOperator.Eq, new StringValue("paid")));
        q.Take.Should().Be(50);
        q.Sort.Should().BeNull();
        q.After.Should().BeNull();
    }

    [Fact]
    public void Shorthand_MultiField_ParsesToAllOf()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"status":"paid","tier":"gold"}}"""));
        q.Where.Should().Be(new AllOf(new Filter[]
        {
            new Predicate("status", QueryOperator.Eq, new StringValue("paid")),
            new Predicate("tier", QueryOperator.Eq, new StringValue("gold"))
        }));
    }

    [Fact]
    public void Shorthand_NumericAndBooleanValues_ParseCorrectly()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"amount":123.45,"active":true}}"""));
        q.Where.Should().Be(new AllOf(new Filter[]
        {
            new Predicate("amount", QueryOperator.Eq, new NumberValue(123.45m)),
            new Predicate("active", QueryOperator.Eq, new BoolValue(true))
        }));
    }

    [Fact]
    public void OperatorObject_In_Prefix_Exists_Contains()
    {
        var qIn = QueryParser.Parse(ParseJson("""{"where":{"status":{"in":["paid","shipped"]}}}"""));
        qIn.Where.Should().Be(new Predicate("status", QueryOperator.In,
            new ListValue(new QueryValue[] { new StringValue("paid"), new StringValue("shipped") })));

        var qPrefix = QueryParser.Parse(ParseJson("""{"where":{"status":{"prefix":"pai"}}}"""));
        qPrefix.Where.Should().Be(new Predicate("status", QueryOperator.Prefix, new StringValue("pai")));

        var qExists = QueryParser.Parse(ParseJson("""{"where":{"deleted":{"exists":false}}}"""));
        qExists.Where.Should().Be(new Predicate("deleted", QueryOperator.Exists, new BoolValue(false)));

        var qContains = QueryParser.Parse(ParseJson("""{"where":{"tags":{"contains":"news"}}}"""));
        qContains.Where.Should().Be(new Predicate("tags", QueryOperator.Contains, new StringValue("news")));
    }

    [Fact]
    public void OperatorObject_Range_SingleLowerBound()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"amount":{"gte":10}}}"""));
        q.Where.Should().Be(new RangePredicate("amount", new Bound(true, new NumberValue(10m)), null));
    }

    [Fact]
    public void OperatorObject_Range_SingleUpperBound()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"amount":{"lt":50}}}"""));
        q.Where.Should().Be(new RangePredicate("amount", null, new Bound(false, new NumberValue(50m))));
    }

    [Fact]
    public void OperatorObject_Range_TwoBounds()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"amount":{"gte":10,"lt":50}}}"""));
        q.Where.Should().Be(new RangePredicate("amount",
            new Bound(true, new NumberValue(10m)),
            new Bound(false, new NumberValue(50m))));
    }

    [Fact]
    public void LongForm_SinglePredicate()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"field":"status","operator":"eq","value":"paid"}}"""));
        q.Where.Should().Be(new Predicate("status", QueryOperator.Eq, new StringValue("paid")));
    }

    [Fact]
    public void LongForm_Range()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"field":"amount","operator":"range","gt":10,"lte":50}}"""));
        q.Where.Should().Be(new RangePredicate("amount",
            new Bound(false, new NumberValue(10m)),
            new Bound(true, new NumberValue(50m))));
    }

    [Fact]
    public void Composition_All_And_Any_Or()
    {
        var qAll = QueryParser.Parse(ParseJson("""{"where":{"all":[{"status":"paid"},{"tier":"gold"}]}}"""));
        qAll.Where.Should().BeOfType<AllOf>();

        var qAnd = QueryParser.Parse(ParseJson("""{"where":{"and":[{"status":"paid"},{"tier":"gold"}]}}"""));
        qAnd.Where.Should().BeOfType<AllOf>();

        var qAny = QueryParser.Parse(ParseJson("""{"where":{"any":[{"status":"paid"},{"status":"pending"}]}}"""));
        qAny.Where.Should().BeOfType<AnyOf>();

        var qOr = QueryParser.Parse(ParseJson("""{"where":{"or":[{"status":"paid"},{"status":"pending"}]}}"""));
        qOr.Where.Should().BeOfType<AnyOf>();
    }

    [Fact]
    public void Sort_AllFiveSpellings()
    {
        // 1. String asc/desc
        var s1 = QueryParser.Parse(ParseJson("""{"sort":"status"}""")).Sort;
        s1.Should().Be(new SortKey("status", SortDirection.Ascending));

        var s2 = QueryParser.Parse(ParseJson("""{"sort":"-status"}""")).Sort;
        s2.Should().Be(new SortKey("status", SortDirection.Descending));

        // 2. Field map
        var s3 = QueryParser.Parse(ParseJson("""{"sort":{"status":"desc"}}""")).Sort;
        s3.Should().Be(new SortKey("status", SortDirection.Descending));

        // 3. Long form
        var s4 = QueryParser.Parse(ParseJson("""{"sort":{"field":"status","direction":"desc"}}""")).Sort;
        s4.Should().Be(new SortKey("status", SortDirection.Descending));

        // 4. Array of string
        var s5 = QueryParser.Parse(ParseJson("""{"sort":["-status"]}""")).Sort;
        s5.Should().Be(new SortKey("status", SortDirection.Descending));

        // 5. Array of object
        var s6 = QueryParser.Parse(ParseJson("""{"sort":[{"field":"status","direction":"asc"}]}""")).Sort;
        s6.Should().Be(new SortKey("status", SortDirection.Ascending));
    }

    [Fact]
    public void Take_ValidValues()
    {
        QueryParser.Parse(ParseJson("""{"take":1}""")).Take.Should().Be(1);
        QueryParser.Parse(ParseJson("""{"take":500}""")).Take.Should().Be(500);
        QueryParser.Parse(ParseJson("""{"take":1000}""")).Take.Should().Be(1000);
        QueryParser.Parse(ParseJson("""{}""")).Take.Should().Be(50);
    }

    [Fact]
    public void After_RawAndContinuationToken()
    {
        var raw = QueryParser.Parse(ParseJson("""{"after":"01a08220"}""")).After;
        raw.Should().Be("01a08220");

        // Base64 of {"lastId":"01a08220"}
        var token = System.Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""{"lastId":"01a08220"}"""));
        var fromToken = QueryParser.Parse(ParseJson($$"""{"after":"{{token}}"}""")).After;
        fromToken.Should().Be("01a08220");
    }

    [Fact]
    public void Select_And_Ids_ParseCorrectly()
    {
        var qSelect = QueryParser.Parse(ParseJson("""{"select":["status","tier"]}"""));
        qSelect.Select.Should().Equal("status", "tier");

        var qIds = QueryParser.Parse(ParseJson("""{"ids":["id1","id2"]}"""));
        qIds.Ids.Should().HaveCount(2);
    }

    [Fact]
    public void CountMode_AcceptsOnlyWhere()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"status":"paid"}}"""), QueryParseMode.Count);
        q.Where.Should().NotBeNull();
    }

    [Fact]
    public void ExplainMode_AcceptsExplainFlag()
    {
        var q = QueryParser.Parse(ParseJson("""{"where":{"status":"paid"},"explain":true}"""), QueryParseMode.Explain);
        q.Explain.Should().BeTrue();
    }
}

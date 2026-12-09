using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

public sealed class QueryParserEquivalenceTests
{
    private static JsonElement ParseJson(string json)
    {
        return JsonDocument.Parse(json).RootElement;
    }

    [Fact]
    public void Predicate_Shorthand_Equals_OperatorObject_Equals_LongForm()
    {
        var shorthand = QueryParser.Parse(ParseJson("""{"where":{"status":"paid"}}"""));
        var opObject = QueryParser.Parse(ParseJson("""{"where":{"status":{"eq":"paid"}}}"""));
        var longForm = QueryParser.Parse(ParseJson("""{"where":{"field":"status","operator":"eq","value":"paid"}}"""));

        shorthand.Where.Should().Be(opObject.Where);
        shorthand.Where.Should().Be(longForm.Where);
    }

    [Fact]
    public void And_Equals_All_AtAllDepths()
    {
        var all = QueryParser.Parse(ParseJson("""{"where":{"all":[{"status":"paid"},{"tier":"gold"}]}}"""));
        var and = QueryParser.Parse(ParseJson("""{"where":{"and":[{"status":"paid"},{"tier":"gold"}]}}"""));

        all.Where.Should().Be(and.Where);

        // Nested
        var nestedAll = QueryParser.Parse(ParseJson("""{"where":{"all":[{"all":[{"status":"paid"}]},{"tier":"gold"}]}}"""));
        var nestedAnd = QueryParser.Parse(ParseJson("""{"where":{"and":[{"and":[{"status":"paid"}]},{"tier":"gold"}]}}"""));
        nestedAll.Where.Should().Be(nestedAnd.Where);
    }

    [Fact]
    public void Or_Equals_Any_AtAllDepths()
    {
        var any = QueryParser.Parse(ParseJson("""{"where":{"any":[{"status":"paid"},{"status":"pending"}]}}"""));
        var or = QueryParser.Parse(ParseJson("""{"where":{"or":[{"status":"paid"},{"status":"pending"}]}}"""));

        any.Where.Should().Be(or.Where);

        var nestedAny = QueryParser.Parse(ParseJson("""{"where":{"any":[{"any":[{"status":"paid"}]},{"status":"pending"}]}}"""));
        var nestedOr = QueryParser.Parse(ParseJson("""{"where":{"or":[{"or":[{"status":"paid"}]},{"status":"pending"}]}}"""));
        nestedAny.Where.Should().Be(nestedOr.Where);
    }

    [Fact]
    public void SingleChildComposition_UnrollsToChild()
    {
        var direct = QueryParser.Parse(ParseJson("""{"where":{"status":"paid"}}"""));
        var singleAll = QueryParser.Parse(ParseJson("""{"where":{"all":[{"status":"paid"}]}}"""));
        var singleAnd = QueryParser.Parse(ParseJson("""{"where":{"and":[{"status":"paid"}]}}"""));
        var singleAny = QueryParser.Parse(ParseJson("""{"where":{"any":[{"status":"paid"}]}}"""));
        var singleOr = QueryParser.Parse(ParseJson("""{"where":{"or":[{"status":"paid"}]}}"""));

        singleAll.Where.Should().Be(direct.Where);
        singleAnd.Where.Should().Be(direct.Where);
        singleAny.Where.Should().Be(direct.Where);
        singleOr.Where.Should().Be(direct.Where);
    }

    [Fact]
    public void Range_OperatorObject_Equals_LongForm()
    {
        var opObj = QueryParser.Parse(ParseJson("""{"where":{"amount":{"gte":10,"lt":50}}}"""));
        var longForm = QueryParser.Parse(ParseJson("""{"where":{"field":"amount","operator":"range","gte":10,"lt":50}}"""));

        opObj.Where.Should().Be(longForm.Where);
    }

    [Fact]
    public void Sort_AllSpellings_ProduceIdenticalSortKey()
    {
        var s1 = QueryParser.Parse(ParseJson("""{"sort":"-amount"}""")).Sort;
        var s2 = QueryParser.Parse(ParseJson("""{"sort":{"amount":"desc"}}""")).Sort;
        var s3 = QueryParser.Parse(ParseJson("""{"sort":{"field":"amount","direction":"desc"}}""")).Sort;
        var s4 = QueryParser.Parse(ParseJson("""{"sort":["-amount"]}""")).Sort;
        var s5 = QueryParser.Parse(ParseJson("""{"sort":[{"field":"amount","direction":"desc"}]}""")).Sort;

        s1.Should().Be(s2);
        s1.Should().Be(s3);
        s1.Should().Be(s4);
        s1.Should().Be(s5);
    }
}

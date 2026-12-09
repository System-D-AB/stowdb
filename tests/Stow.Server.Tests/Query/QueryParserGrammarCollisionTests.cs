using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

/// <summary>
/// A document field may legitimately be named after a grammar key. Shorthand equality must still
/// reach it. Found by the 043 HTTP soak, where `telemetry.metrics.value` made 4,06 % of all reads
/// refuse with HTTP 400 — <c>{"where":{"value":1.5}}</c> was parsed as a long-form predicate and
/// rejected for having no <c>field</c>. Long form is now anchored on <c>field</c>/<c>operator</c>
/// only, and these tests hold that line from both sides.
/// </summary>
public sealed class QueryParserGrammarCollisionTests
{
    private static Stow.Engine.Query Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return QueryParser.Parse(doc.RootElement);
    }

    [Theory]
    [InlineData("""{"where":{"value":1.5},"take":20}""", "value")]
    [InlineData("""{"where":{"value":"paid"},"take":20}""", "value")]
    [InlineData("""{"where":{"take":3},"take":20}""", "take")]
    [InlineData("""{"where":{"select":"x"},"take":20}""", "select")]
    [InlineData("""{"where":{"sort":"x"},"take":20}""", "sort")]
    public void Shorthand_reaches_a_field_named_after_a_grammar_key(string json, string expectedPath)
    {
        var query = Parse(json);

        query.Where.Should().BeOfType<Predicate>()
            .Which.Path.Should().Be(expectedPath);
        ((Predicate)query.Where).Op.Should().Be(QueryOperator.Eq);
    }

    [Fact]
    public void Shorthand_on_value_composes_with_a_second_field()
    {
        var query = Parse("""{"where":{"metric":"cpu","value":1.5},"take":20}""");

        var all = query.Where.Should().BeOfType<AllOf>().Subject;
        all.Children.Should().HaveCount(2);
        all.Children.Should().AllBeOfType<Predicate>();
        all.Children.Select(c => ((Predicate)c).Path).Should().BeEquivalentTo(["metric", "value"]);
    }

    [Fact]
    public void Long_form_still_parses_as_long_form()
    {
        var query = Parse("""{"where":{"field":"status","operator":"eq","value":"paid"},"take":20}""");

        var p = query.Where.Should().BeOfType<Predicate>().Subject;
        p.Path.Should().Be("status");
        p.Op.Should().Be(QueryOperator.Eq);
    }

    [Fact]
    public void Long_form_missing_field_still_refuses_diagnosably()
    {
        // 'operator' keeps anchoring long form precisely so this stays a named refusal rather than
        // degrading into a shorthand query over two fields nobody declared.
        var act = () => Parse("""{"where":{"operator":"eq","value":"paid"},"take":20}""");

        act.Should().Throw<QueryParseException>()
            .Which.Path.Should().Be("where.field");
    }
}

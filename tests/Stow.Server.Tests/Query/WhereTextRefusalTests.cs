#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests.Query;

/// <summary>
/// Spec 015 R3, R6.2, R6.5: text <c>where</c> refusals carry exact code, path, 0-based position, truncated token,
/// and actionable remedy without leaking internal symbols.
/// </summary>
public sealed class WhereTextRefusalTests
{
    private static QueryParseException ParseAndCatch(string textWhere, string extraJson = "")
    {
        var body = string.IsNullOrEmpty(extraJson)
            ? $$"""{"where":{{JsonSerializer.Serialize(textWhere)}}}"""
            : $$"""{"where":{{JsonSerializer.Serialize(textWhere)}},{{extraJson}}}""";

        Action act = () => QueryParser.Parse(body);
        return act.Should().Throw<QueryParseException>().Which;
    }

    [Theory]
    [InlineData("", 0, "")]
    [InlineData("   ", 0, "")]
    [InlineData("paid", 4, "")]
    [InlineData("status eq \"open", 10, "\"open")]
    [InlineData("status eq \"a\\qb\"", 10, "\"a\\qb\"")]
    [InlineData("status in [paid, shipped", 24, "")]
    [InlineData("(status eq paid", 15, "")]
    [InlineData("status eq paid)", 14, ")")]
    [InlineData("status eq", 9, "")]
    [InlineData("total gte", 9, "")]
    [InlineData("status eq and", 10, "and")]
    [InlineData("status in []", 11, "]")]
    [InlineData("status in paid", 10, "paid")]
    [InlineData("status in [paid, 1]", 17, "1")]
    [InlineData("status in [paid,]", 16, "]")]
    [InlineData("email exists \"true\"", 13, "\"true\"")]
    [InlineData("email exists 1", 13, "1")]
    [InlineData("name prefix \"\"", 12, "\"\"")]
    [InlineData("name prefix 5", 12, "5")]
    [InlineData("active gte true", 11, "true")]
    [InlineData("a eq 1 and b eq 2 or c eq 3", 18, "or")]
    [InlineData("total gt 10 and total gte 20", 22, "gte")]
    [InlineData("total lt 50 and total lte 40", 22, "lte")]
    [InlineData("total gte 10 and total lt 50 and total gt 5", 39, "gt")]
    public void SyntaxAndValueRefusals_CarryCodePositionTokenAndRemedy(
        string textWhere, int expectedPos, string expectedToken)
    {
        var ex = ParseAndCatch(textWhere);

        ex.Code.Should().Be("invalid_parameter");
        ex.Path.Should().Be("where");
        ex.Position.Should().Be(expectedPos);
        ex.Token.Should().Be(expectedToken);
        ex.Remedy.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void MixedConnectives_RemedyTellsCallerToAddParentheses()
    {
        var ex = ParseAndCatch("a eq 1 and b eq 2 or c eq 3");
        ex.Remedy.Should().Contain("parentheses");
    }

    [Fact]
    public void KeywordAtValuePosition_RemedyTellsCallerToQuote()
    {
        var ex = ParseAndCatch("status eq and");
        ex.Remedy.Should().Contain("quote");
    }

    [Theory]
    [InlineData("status not paid", 7, "not")]
    [InlineData("not status eq paid", 0, "not")]
    [InlineData("status ne paid", 7, "ne")]
    [InlineData("status nin [a]", 7, "nin")]
    [InlineData("status regex \".*\"", 7, "regex")]
    [InlineData("total $gt 5", 6, "$gt")]
    public void UnsupportedOperators_RefuseAsShapeRefusedWithPositionAndToken(
        string textWhere, int expectedPos, string expectedToken)
    {
        var ex = ParseAndCatch(textWhere);

        ex.Code.Should().Be("shape_refused");
        ex.Path.Should().Be("where");
        ex.Position.Should().Be(expectedPos);
        ex.Token.Should().Be(expectedToken);
        ex.Remedy.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void UnknownOperator_SuggestsClosestMatch()
    {
        var ex = ParseAndCatch("total gtw 10");

        ex.Code.Should().Be("invalid_parameter");
        ex.Path.Should().Be("where");
        ex.Position.Should().Be(6);
        ex.Token.Should().Be("gtw");
        ex.Remedy.Should().Contain("Did you mean");
    }

    [Fact]
    public void Caps_Depth9ViaGroups_RefusesAsShapeRefused()
    {
        var text = "a eq 1 and b1 eq 1";
        for (int i = 2; i <= 8; i++)
        {
            text = $"({text}) and b{i} eq {i}";
        }

        var ex = ParseAndCatch(text);
        ex.Code.Should().Be("shape_refused");
        ex.Path.Should().Be("where");
        ex.Position.Should().NotBeNull();
        ex.Token.Should().NotBeNull();
    }

    [Fact]
    public void Caps_Depth9ViaParentheses_RefusesWithoutStackOverflow()
    {
        // 9 open '(' -> refuses immediately on the 9th '(' at index 8
        var ex = ParseAndCatch("(((((((((a eq 1)))))))))");

        ex.Code.Should().Be("shape_refused");
        ex.Path.Should().Be("where");
        ex.Position.Should().Be(8);
        ex.Token.Should().Be("(");
    }

    [Fact]
    public void Caps_Fanout33_RefusesAsShapeRefused()
    {
        var text = string.Join(" or ", Enumerable.Range(1, 33).Select(i => $"f{i} eq {i}"));
        var ex = ParseAndCatch(text);

        ex.Code.Should().Be("shape_refused");
        ex.Path.Should().Be("where");
        ex.Position.Should().NotBeNull();
        ex.Token.Should().NotBeNull();
    }

    [Fact]
    public void Caps_Leaves65_RefusesAsShapeRefused()
    {
        var group1 = string.Join(" and ", Enumerable.Range(1, 32).Select(i => $"a{i} eq {i}"));
        var group2 = string.Join(" and ", Enumerable.Range(1, 32).Select(i => $"b{i} eq {i}"));
        var text = $"({group1}) or ({group2}) or c1 eq 1";

        var ex = ParseAndCatch(text);
        ex.Code.Should().Be("shape_refused");
        ex.Path.Should().Be("where");
        ex.Position.Should().NotBeNull();
        ex.Token.Should().NotBeNull();
    }

    [Fact]
    public void IdsCombinedWithTextWhere_IsRefused()
    {
        var ex = ParseAndCatch("status eq paid", "\"ids\":[\"01913f424f817290a3963c582098b6c0\"]");

        ex.Code.Should().Be("invalid_parameter");
        ex.Path.Should().Be("ids");
    }

    [Fact]
    public void HostileLongToken_TruncatesTokenAndMessageTo80Chars()
    {
        var hugeOp = new string('x', 10_000);
        var ex = ParseAndCatch($"status {hugeOp} paid");

        ex.Code.Should().Be("invalid_parameter");
        ex.Position.Should().Be(7);
        ex.Token.Should().HaveLength(80);
        ex.Message.Length.Should().BeLessThan(200);
    }

    [Fact]
    public void JsonWhereRefusal_LeavesPositionAndTokenNull()
    {
        Action act = () => QueryParser.Parse("""{"where":{"status":{"ne":"paid"}}}""");
        var ex = act.Should().Throw<QueryParseException>().Which;

        ex.Code.Should().Be("shape_refused");
        ex.Position.Should().BeNull();
        ex.Token.Should().BeNull();
    }
}

using System.Collections.Generic;
using FluentAssertions;
using Xunit;

namespace Stow.Index.Conformance.Oracle;

/// <summary>
/// 038 G2 — the answerability oracle is itself tested on hand-verifiable declaration sets, the
/// way 036's OracleSelfTests work: small enough to check by eye, so the oracle's rules are
/// verified against intent rather than against the planner.
/// </summary>
public sealed class AnswerabilityOracleSelfTests
{
    private static readonly IReadOnlyList<DeclaredIndex> Declarations = new List<DeclaredIndex>
    {
        new("ix_status", "asc", new[] { new DeclaredField("status", false) }),
        new("ix_tags", "asc", new[] { new DeclaredField("tags", true) }),
        new("ix_status_created", "desc", new[] { new DeclaredField("status", false), new DeclaredField("createdAt", false) }),
        new("ix_created_desc", "desc", new[] { new DeclaredField("publishedAt", false) })
    };

    [Fact]
    public void UnindexedField_RefusesIndexRequired()
    {
        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("ghost", "eq"))
            .Should().Be(AnswerabilityVerdict.RefusesIndexRequired, "V30: the closed surface refuses unindexed fields");
    }

    [Fact]
    public void IndexedScalar_Answers_ItsOperators()
    {
        foreach (var op in new[] { "eq", "in", "prefix", "gt", "gte", "lt", "lte", "exists" })
        {
            AnswerabilityOracle.Predict(Declarations, new ShapeProbe("status", op))
                .Should().Be(AnswerabilityVerdict.Answers, $"'{op}' is a published scalar operator");
        }
    }

    [Fact]
    public void ArrayField_EqContainsExistAnswer_OrderedRefuse()
    {
        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("tags", "contains")).Should().Be(AnswerabilityVerdict.Answers);
        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("tags", "eq")).Should().Be(AnswerabilityVerdict.Answers);
        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("tags", "exists")).Should().Be(AnswerabilityVerdict.Answers);

        // Decision D-C — ordered operators on array elements stay refused.
        foreach (var op in new[] { "gt", "lt", "gte", "lte", "prefix", "in" })
        {
            AnswerabilityOracle.Predict(Declarations, new ShapeProbe("tags", op))
                .Should().Be(AnswerabilityVerdict.RefusesUnsupportedOperator, $"ordered/other operators on arrays stay refused (D-C): {op}");
        }
    }

    [Fact]
    public void Sort_DeclaredDirectionAnswers_OppositeRefusesWrongDirection()
    {
        // ix_created_desc is declared desc.
        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("publishedAt", "eq", "publishedAt", "desc"))
            .Should().Be(AnswerabilityVerdict.Answers);
        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("publishedAt", "eq", "publishedAt", "asc"))
            .Should().Be(AnswerabilityVerdict.RefusesWrongDirection, "V33.1: direction is a property of the whole index");
    }

    [Fact]
    public void FilterPlusSort_NeedsCoveringCompound_InDirection()
    {
        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("status", "eq", "createdAt", "desc"))
            .Should().Be(AnswerabilityVerdict.Answers, "(status, createdAt) desc covers filter+sort");

        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("status", "eq", "createdAt", "asc"))
            .Should().Be(AnswerabilityVerdict.RefusesWrongDirection, "the covering compound is declared desc");

        AnswerabilityOracle.Predict(Declarations, new ShapeProbe("status", "eq", "ghost", "asc"))
            .Should().Be(AnswerabilityVerdict.RefusesIndexRequired, "no covering compound exists for that sort field");
    }
}

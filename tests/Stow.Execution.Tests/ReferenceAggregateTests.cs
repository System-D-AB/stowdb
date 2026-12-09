using System;
using System.Collections.Generic;
using System.Linq;
using Stow.Algebra;
using Stow.Algebra.Reference;
using FluentAssertions;
using Xunit;

namespace Stow.Execution.Tests;

/// <summary>
/// 230 B3. algebra.md § 7 worked by hand, so the definition in code is checked against the definition in prose and not
/// only against the plans it judges.
/// </summary>
public sealed class ReferenceAggregateTests
{
    private static readonly DeclaredField[] Fields =
    [
        new("status", FieldKind.String),
        new("nick", FieldKind.String, IgnoreCase: true),
        new("total", FieldKind.Number),
        new("paid", FieldKind.Boolean),
        new("at", FieldKind.Timestamp),
        new("tags", FieldKind.String, IsArray: true),
    ];

    private static readonly ReferenceDocument[] Documents =
    [
        new("1", """{"status":"paid","nick":"Ärla","total":20,"paid":true,"at":"2026-01-02T00:00:00Z","tags":["a","b","a"]}"""),
        new("2", """{"status":"paid","nick":"ÄRLA","total":20.0,"paid":false,"tags":["b"]}"""),
        new("3", """{"status":null,"nick":"bo","total":5,"tags":[]}"""),
        new("4", """{"nick":"Bo","total":-1.5,"at":"2025-12-31T23:00:00Z"}"""),
        new("5", """{"status":"open","total":null,"paid":true,"tags":["c"]}"""),
    ];

    private static ReferenceAggregate Run(AggregateOp op, string field, Predicate? where = null) =>
        ReferenceEvaluator.Aggregate(new AggregateQuery(op, field, where, "b"), Documents, Fields, IdKind.Long);

    private static List<(object? Key, long Count)> Groups(ReferenceAggregate answer) =>
        answer.Groups.Select(g => (g.Key, g.Count)).ToList();

    [Fact]
    public void Missing_and_null_are_one_null_group_first_then_values_in_order()
    {
        // status: paid (1, 2), open (5); null (3) and missing (4) are one group.
        Groups(Run(AggregateOp.GroupBy, "status")).Should().Equal((null, 2L), ("open", 1L), ("paid", 2L));
    }

    [Fact]
    public void An_array_counts_once_per_distinct_element_and_empty_joins_the_null_group()
    {
        // tags: 1 has {a, b}, 2 {b}, 3 [] (no value), 4 missing (no value), 5 {c}.
        Groups(Run(AggregateOp.GroupBy, "tags")).Should().Equal((null, 2L), ("a", 1L), ("b", 2L), ("c", 1L));
    }

    [Fact]
    public void Ignore_case_keys_are_the_folded_values()
    {
        // nick folds: ärla (1, 2), bo (3, 4); 5 has none.
        Groups(Run(AggregateOp.GroupBy, "nick")).Should().Equal((null, 1L), ("bo", 2L), ("ärla", 2L));
    }

    [Fact]
    public void Equal_numbers_are_one_key()
    {
        // 20 and 20.0 are one value; 5's total is null.
        Groups(Run(AggregateOp.GroupBy, "total")).Should().Equal((null, 1L), (-1.5m, 1L), (5m, 1L), (20m, 2L));
    }

    [Fact]
    public void Distinct_is_the_keys_of_groupBy()
    {
        Run(AggregateOp.Distinct, "paid").Groups.Select(g => g.Key).Should().Equal(null, false, true);
    }

    [Fact]
    public void Min_and_max_ignore_no_value_and_follow_value_order()
    {
        Run(AggregateOp.Min, "total").Value.Should().Be(-1.5m);
        Run(AggregateOp.Max, "total").Value.Should().Be(20m);
        Run(AggregateOp.Min, "at").Value.Should().Be(new DateTime(2025, 12, 31, 23, 0, 0, DateTimeKind.Utc));
        Run(AggregateOp.Max, "tags").Value.Should().Be("c");
        Run(AggregateOp.Min, "paid").Value.Should().Be(false);
    }

    [Fact]
    public void Min_with_no_value_in_the_selection_is_null()
    {
        Run(AggregateOp.Min, "total", new Compare("status", CompareOp.Eq, new AlgebraValue.String("open"))).Value.Should().BeNull();
    }

    [Fact]
    public void The_filter_selects_documents_and_every_element_of_them_is_grouped()
    {
        // tags contains b selects 1 and 2; 1's a is grouped too.
        Groups(Run(AggregateOp.GroupBy, "tags", new ArrayContains("tags", new AlgebraValue.String("b"))))
            .Should().Equal(("a", 1L), ("b", 2L));
    }

    [Fact]
    public void A_field_in_no_relation_is_ill_typed()
    {
        var act = () => Run(AggregateOp.GroupBy, "colour");
        act.Should().Throw<IllTypedQueryException>();
    }
}

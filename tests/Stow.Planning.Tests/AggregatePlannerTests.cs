using Stow.Algebra;
using Stow.Planning;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Planning.Tests;

/// <summary>Spec 230 C3: which rule serves an aggregate, the array guard (R5.2), and the remedies of § 7.4's refusals.</summary>
public sealed class AggregatePlannerTests
{
    private static readonly FieldSpec Status = new(FieldType.String, Path: "status");
    private static readonly FieldSpec Site = new(FieldType.Decimal, Path: "site");
    private static readonly FieldSpec Total = new(FieldType.Decimal, Path: "total");
    private static readonly FieldSpec Tags = new(FieldType.String, Path: "tags", IsArray: true);

    private static CatalogSnapshot Catalog()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("orders", new FieldSpec(FieldType.Long, Path: "id"));
        catalog.DeclareIndex("by_status", "orders", [Status]);
        catalog.DeclareIndex("site_status", "orders", [Site, Status]);
        catalog.DeclareIndex("by_tags", "orders", [Tags]);
        catalog.DeclareIndex("total_tags", "orders", [Total, Tags]);
        return catalog.Snapshot();
    }

    private static AggregateOutcome Plan(string field, Predicate? where = null, AggregateOp op = AggregateOp.GroupBy) =>
        AggregatePlanner.Build(new AggregateQuery(op, field, where, "orders"), Catalog());

    private static Compare Eq(string path, AlgebraValue value) => new(path, CompareOp.Eq, value);

    [Fact]
    public void No_filter_uses_an_index_the_field_leads() =>
        Plan("status").Should().BeOfType<AggregatePlan>().Which.Should().Match<AggregatePlan>(p => p.Rule == "A1" && p.Index.Name == "by_status");

    [Fact]
    public void A_predicate_on_the_field_restricts_its_range() =>
        Plan("status", new PrefixMatch("status", "p")).Should().BeOfType<AggregatePlan>().Which.Rule.Should().Be("A1′");

    [Fact]
    public void Equality_on_the_fields_before_it_uses_the_compound() =>
        Plan("status", Eq("site", new AlgebraValue.Decimal(1))).Should().BeOfType<AggregatePlan>()
            .Which.Should().Match<AggregatePlan>(p => p.Rule == "A2" && p.Index.Name == "site_status" && p.FieldPosition == 1);

    [Fact]
    public void Equality_then_a_predicate_on_the_field_is_A3() =>
        Plan("status", new Composition(CompositionKind.All, [Eq("site", new AlgebraValue.Decimal(1)), new PrefixMatch("status", "p")]))
            .Should().BeOfType<AggregatePlan>().Which.Rule.Should().Be("A3");

    [Fact]
    public void An_index_with_an_array_after_the_field_is_never_used()
    {
        // total leads only total_tags, whose tags come after it: one document would count once per tag.
        Plan("total").Should().BeOfType<AggregateRefusal>().Which.Should().Match<AggregateRefusal>(r => !r.IllTyped && r.Remedy.Contains("no other array"));
    }

    [Fact]
    public void An_array_field_itself_may_be_aggregated()
    {
        Plan("tags").Should().BeOfType<AggregatePlan>().Which.Index.Name.Should().Be("by_tags");
        Plan("tags", new Exists("tags", true)).Should().BeOfType<AggregatePlan>();
    }

    [Fact]
    public void A_filter_on_an_array_fields_elements_has_no_plan() =>
        Plan("tags", new ArrayContains("tags", new AlgebraValue.String("a"))).Should().BeOfType<AggregateRefusal>()
            .Which.Remedy.Should().Contain("is an array");

    [Fact]
    public void Equality_on_a_field_no_compound_puts_first_names_the_compound() =>
        Plan("site", Eq("status", new AlgebraValue.String("paid"))).Should().BeOfType<AggregateRefusal>()
            .Which.Remedy.Should().Contain("(status, site)");

    [Fact]
    public void A_range_or_an_any_on_another_field_has_no_plan()
    {
        Plan("status", new Compare("site", CompareOp.Gt, new AlgebraValue.Decimal(1))).Should().BeOfType<AggregateRefusal>();
        Plan("status", new Composition(CompositionKind.Any, [Eq("site", new AlgebraValue.Decimal(1)), Eq("site", new AlgebraValue.Decimal(2))]))
            .Should().BeOfType<AggregateRefusal>();
    }

    [Fact]
    public void A_field_in_no_relation_is_ill_typed() =>
        Plan("colour").Should().BeOfType<AggregateRefusal>().Which.IllTyped.Should().BeTrue();
}

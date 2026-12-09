using System.Collections.Generic;
using System.Linq;
using Stow.Algebra;
using Stow.Planning;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using FluentAssertions;
using Xunit;

namespace Stow.Planning.Tests;

/// <summary>
/// The six shortcomings found reviewing 208 on 2026-09-23, each with the assertion that
/// would have caught it. Three returned wrong rows or broke a published contract; three
/// threw away a capability the layers below had already built.
/// </summary>
public sealed class PlannerShortcomingTests
{
    private static readonly FieldSpec IdSpec = new(FieldType.Long, Path: "id");

    private static StowCatalog Catalog()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", IdSpec);
        return catalog;
    }

    private static PlannedQuery Plan(StowCatalog catalog, Predicate where, SortKey? sort = null) =>
        (PlannedQuery)AlgebraPlanner.Build(
            new AlgebraQuery(where, sort, 0, null, Box: "articles"),
            catalog.Snapshot());

    private static byte[] Entry(IndexDefinition index, TypedValue value, long id) =>
        LayoutKeys.IndexKey(index.IndexId, index.Key, IdSpec, [value], new TypedValue.LongValue(id));

    private static bool Contains(KeyRange range, byte[] key) =>
        OrderPreservingEncoder.CompareUnsigned(range.Lower!, key) <= 0
        && OrderPreservingEncoder.CompareUnsigned(key, range.Upper!) < 0;

    // ---------- 1. lt / lte were bounded by the index space, not the present region ----------

    [Fact]
    public void Lt_and_lte_do_not_return_documents_whose_field_is_null_or_absent()
    {
        var catalog = Catalog();
        var age = catalog.DeclareIndex("by_age", "articles", [new FieldSpec(FieldType.Long, Path: "age")]);

        var lt = (SigmaNode)PlanText.Core(Plan(catalog, new Compare("age", CompareOp.Lt, new AlgebraValue.Long(30))).Root);
        var lte = (SigmaNode)PlanText.Core(Plan(catalog, new Compare("age", CompareOp.Lte, new AlgebraValue.Long(30))).Root);

        foreach (var range in new[] { lt.Range, lte.Range })
        {
            Contains(range, Entry(age, TypedValue.Null, 1)).Should().BeFalse(
                "an explicitly null age is not less than 30");
            Contains(range, Entry(age, TypedValue.Absent, 2)).Should().BeFalse(
                "a document with no age at all is not less than 30");
        }

        Contains(lt.Range, Entry(age, new TypedValue.LongValue(29), 3)).Should().BeTrue();
        Contains(lt.Range, Entry(age, new TypedValue.LongValue(30), 4)).Should().BeFalse();
        Contains(lte.Range, Entry(age, new TypedValue.LongValue(30), 5)).Should().BeTrue();
    }

    /// <summary>
    /// The present region used to be bounded by the encoding of a <b>sample</b> value —
    /// <c>0</c> for numbers — and every numeric type is sign-flipped, so the region began in
    /// the middle of itself. `exists: true` missed every negative value and `exists: false`
    /// returned documents that had the field.
    /// </summary>
    [Fact]
    public void Exists_covers_negative_values_and_the_two_halves_do_not_overlap()
    {
        var catalog = Catalog();
        var age = catalog.DeclareIndex("by_age", "articles", [new FieldSpec(FieldType.Long, Path: "age")]);

        var present = (ExistsRangeNode)PlanText.Core(Plan(catalog, new Exists("age", true)).Root);
        var missing = (ExistsRangeNode)PlanText.Core(Plan(catalog, new Exists("age", false)).Root);

        foreach (var value in new long[] { long.MinValue, -5, 0, 5, long.MaxValue })
        {
            var key = Entry(age, new TypedValue.LongValue(value), 1);
            Contains(present.Range, key).Should().BeTrue($"{value} is present");
            Contains(missing.Range, key).Should().BeFalse($"{value} is present, so it is not missing");
        }

        // algebra.md § 3 (decided 2026-10-07): an explicit null is in the document, so it is present;
        // only Absent is missing. This asserted the reverse until then.
        var nullKey = Entry(age, TypedValue.Null, 2);
        Contains(present.Range, nullKey).Should().BeTrue("an explicit null is present");
        Contains(missing.Range, nullKey).Should().BeFalse();

        var absentKey = Entry(age, TypedValue.Absent, 3);
        Contains(missing.Range, absentKey).Should().BeTrue();
        Contains(present.Range, absentKey).Should().BeFalse();
    }

    // ---------- 2. after + a sort it does not page in ----------

    [Fact]
    public void After_with_a_sort_on_another_field_plans_and_continues_by_position()
    {
        // Was a refusal while a token was only an id. 229 R12.6: the token names (sort key, id), so the
        // combination plans, with `after` applied to the sorted stream.
        var catalog = Catalog();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var query = new AlgebraQuery(
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new SortKey("title", Algebra.SortDirection.Ascending),
            Take: 10,
            After: "cursor",
            Box: "articles");

        var plan = AlgebraPlanner.Build(query, catalog.Snapshot()).Should().BeOfType<PlannedQuery>().Subject;
        plan.Root.Should().BeOfType<TakeNode>().Which.Input.Should().BeOfType<AfterNode>()
            .Which.Input.Should().BeOfType<SortNode>();
    }

    // ---------- 3. the fan-out cap counted the widest level, not the leaves ----------

    [Fact]
    public void Nesting_cannot_walk_past_the_fanout_cap()
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_cat", "articles", [new FieldSpec(FieldType.String, Path: "cat")], isArray: true);

        var branch = new Composition(
            CompositionKind.Any,
            Enumerable.Range(0, 20)
                .Select(i => (Predicate)new ArrayContains("cat", new AlgebraValue.String($"c{i}")))
                .ToList());
        var nested = new Composition(CompositionKind.All, new Predicate[] { branch, branch });

        var outcome = AlgebraPlanner.Build(
            new AlgebraQuery(nested, null, 0, null, Box: "articles"),
            catalog.Snapshot());

        outcome.Should().BeOfType<RefusedQuery>()
            .Which.Message.Should().Contain("40",
                "two nested branches of 20 are 40 semi-joins, not the 20 of the widest level");
    }

    // ---------- 4. compound indexes were used on their first field only ----------

    [Fact]
    public void A_compound_index_answers_leading_equalities_in_one_access_path()
    {
        var catalog = Catalog();
        catalog.DeclareIndex(
            "site_ctype_aid",
            "articles",
            [
                new FieldSpec(FieldType.Int, Path: "site"),
                new FieldSpec(FieldType.Int, Path: "c_type"),
                new FieldSpec(FieldType.Long, Path: "a_id"),
            ]);

        var planned = Plan(catalog, new Composition(CompositionKind.All, new Predicate[]
        {
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(3)),
            new Compare("c_type", CompareOp.Eq, new AlgebraValue.Int(5)),
        }));

        PlanText.Core(planned.Root).Should().BeOfType<SigmaNode>()
            .Which.Alias.Should().Be("site_ctype_aid");
        planned.Root.Should().NotBeOfType<IntersectNode>(
            "two leading equalities are one seek on the compound prefix, not two scans intersected");
    }

    /// <summary>
    /// The production shape: <c>site ∧ c_type ∧ a_id in […]</c>.
    /// Before this fix the leading fields were unusable and it needed three access paths, or
    /// was refused outright when only the compound index existed.
    /// </summary>
    [Fact]
    public void The_production_shape_is_one_index_access_with_a_point_per_in_value()
    {
        var catalog = Catalog();
        catalog.DeclareIndex(
            "site_ctype_aid",
            "articles",
            [
                new FieldSpec(FieldType.Int, Path: "site"),
                new FieldSpec(FieldType.Int, Path: "c_type"),
                new FieldSpec(FieldType.Long, Path: "a_id"),
            ]);

        var ids = Enumerable.Range(0, 24).Select(i => (AlgebraValue)new AlgebraValue.Long(i)).ToList();
        var planned = Plan(catalog, new Composition(CompositionKind.All, new Predicate[]
        {
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(3)),
            new Compare("c_type", CompareOp.Eq, new AlgebraValue.Int(5)),
            new InList("a_id", ids),
        }));

        var node = PlanText.Core(planned.Root).Should().BeOfType<InNode>().Which;
        node.Alias.Should().Be("site_ctype_aid");
        node.Points.Should().HaveCount(24, "in is one sigma with a point per value, never n joins");
        planned.Root.Should().NotBeOfType<IntersectNode>();
    }

    [Fact]
    public void A_single_matching_field_still_uses_the_per_predicate_path()
    {
        var catalog = Catalog();
        catalog.DeclareIndex(
            "site_ctype",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "site"), new FieldSpec(FieldType.Int, Path: "c_type")]);

        var planned = Plan(catalog, new Compare("site", CompareOp.Eq, new AlgebraValue.Int(3)));

        PlanText.Core(planned.Root).Should().BeOfType<SigmaNode>(
            "one equality is the ordinary single-field seek; the compound path is worth taking at two");
    }

    // ---------- 5. the plan dropped the sort direction ----------

    [Fact]
    public void A_descending_sort_survives_into_the_plan()
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);

        var planned = Plan(
            catalog,
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new SortKey("title", Algebra.SortDirection.Descending));

        Find(planned.Root).Should().NotBeNull()
            .And.Subject.As<SortNode>().Direction.Should().Be(Algebra.SortDirection.Descending,
                "205 C7 encodes descending components by complementing their bytes — the capability "
                + "that serves it — and a plan that dropped the direction threw it away");

        static SortNode? Find(PlanNode node) => node switch
        {
            SortNode sort => sort,
            ProjectNode project => Find(project.Input),
            TakeNode take => Find(take.Input),
            AfterNode after => Find(after.Input),
            _ => null,
        };
    }

    // ---------- 6. sort by id was free only over a full scan ----------

    [Fact]
    public void Sorting_by_id_over_a_point_path_costs_nothing()
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);

        var planned = Plan(
            catalog,
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new SortKey("id", Algebra.SortDirection.Ascending));

        PlanText.Describe(planned.Root).Should().NotContain("sort",
            "entries under one value are already id-ordered, because the id is the last component "
            + "of every key — ESR is a physical property of the layout, not a convention");
    }

    [Fact]
    public void Sorting_by_id_over_a_range_still_costs_a_sort()
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_age", "articles", [new FieldSpec(FieldType.Long, Path: "age")]);

        var planned = Plan(
            catalog,
            new Compare("age", CompareOp.Gt, new AlgebraValue.Long(30)),
            new SortKey("id", Algebra.SortDirection.Ascending));

        PlanText.Describe(planned.Root).Should().Contain("sort",
            "a range orders by value first, so its ids interleave");
    }
}

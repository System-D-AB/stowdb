using System.Collections.Generic;
using System.Linq;
using Stow.Algebra;
using Stow.Planning;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Planning.Tests;

public sealed class AlgebraSurfaceTests
{
    private static readonly FieldSpec IdSpec = new(FieldType.Long, Path: "id");

    [Fact]
    public void Unknown_box_unknown_path_and_a_building_index_are_refused_by_alias()
    {
        var catalog = Catalog();
        catalog.DeclareIndex(
            "by_site",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "site")],
            state: IndexState.Building);

        Refuse(catalog, new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)))
            .Should().Be("no ready index answers 'site'; 'by_site' is building");
        Refuse(catalog, new Compare("missing", CompareOp.Eq, new AlgebraValue.Int(1)))
            .Should().Be("no ready index answers 'missing'; declare one");

        var other = new AlgebraQuery(null, null, 1, null, Box: "nope");
        AlgebraPlanner.Build(other, catalog.Snapshot()).Should().BeOfType<RefusedQuery>()
            .Which.Message.Should().Be("box 'nope' does not exist");
    }

    [Fact]
    public void A_building_index_is_not_a_plan()
    {
        var catalog = Catalog();
        catalog.DeclareIndex(
            "by_category",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true,
            state: IndexState.Building);

        var outcome = AlgebraPlanner.Build(Query(new ArrayContains("categories", new AlgebraValue.String("news"))), catalog.Snapshot());
        outcome.Should().BeOfType<RefusedQuery>();
        outcome.Should().NotBeOfType<PlannedQuery>(
            "a half-built index would return rows and simply omit the ones not loaded yet");
    }

    [Fact]
    public void Repointing_an_alias_changes_new_plans_and_keeps_the_old_id()
    {
        var catalog = Catalog();
        var first = catalog.DeclareIndex(
            "by_category",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true);
        catalog.DeclareIndex(
            "by_category_next",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true);

        var before = Plan(catalog, new ArrayContains("categories", new AlgebraValue.String("news")));
        var oldId = ((SemiJoinNode)PlanText.Core(before.Root)).IndexId;
        oldId.Should().Be(first.IndexId);

        catalog.Repoint("by_category", "by_category_next");
        var after = Plan(catalog, new ArrayContains("categories", new AlgebraValue.String("news")));
        var newId = ((SemiJoinNode)PlanText.Core(after.Root)).IndexId;

        newId.Should().NotBe(oldId);
        catalog.RetainedIndex(oldId)!.Key[0].Path.Should().Be("categories");
        catalog.RetainedIndex(oldId)!.IndexId.Should().Be(oldId);
    }

    /// <summary>
    /// B2 went red when <c>Refuse</c> appended <c>index_id</c>, then the append was removed.
    /// Failure text: Did not expect text "... no ready index answers 'categories'; declare one index_id" to contain "index_id".
    /// </summary>
    [Fact]
    public void Produced_text_does_not_contain_an_internal_id()
    {
        var catalog = new StowCatalog();
        for (var i = 0; i < 40; i++)
        {
            catalog.DeclareBox("pad" + i, IdSpec);
        }

        catalog.DeclareBox("articles", IdSpec);
        var index = catalog.DeclareIndex(
            "by_site",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "site")]);
        var boxId = catalog.Snapshot().Box("articles").BoxId;

        var planned = Plan(catalog, new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)));
        var refused = (RefusedQuery)AlgebraPlanner.Build(
            Query(new Compare("categories", CompareOp.Eq, new AlgebraValue.String("a"))),
            catalog.Snapshot());

        var text = planned.Explain + "\n" + refused.Message;
        text.Should().NotContain(index.IndexId.ToString());
        text.Should().NotContain(boxId.ToString());
        text.Should().NotContain("index_id");
        text.Should().NotContain("box_id");
        text.Should().Contain("by_site");
        text.Should().Contain("categories");
    }

    [Fact]
    public void Gt_and_gte_differ_by_the_boundary_key()
    {
        var catalog = Ready("site", FieldType.Int);
        var gt = Range(catalog, CompareOp.Gt);
        var gte = Range(catalog, CompareOp.Gte);

        gte.Lower.Should().NotBeEquivalentTo(gt.Lower);
        gte.Lower.Should().Equal(EqLower(catalog));
        gt.Lower.Should().Equal(EqUpper(catalog));

        var lt = Range(catalog, CompareOp.Lt);
        var lte = Range(catalog, CompareOp.Lte);
        lt.Upper.Should().Equal(EqLower(catalog));
        lte.Upper.Should().Equal(EqUpper(catalog));
        lt.Upper.Should().NotBeEquivalentTo(lte.Upper);
    }

    [Fact]
    public void Prefix_is_a_sigma_wider_than_the_equality_point()
    {
        var catalog = Ready("title", FieldType.String);
        var prefix = (SigmaNode)PlanText.Core(Plan(catalog, new PrefixMatch("title", "ab")).Root);
        var eq = (SigmaNode)PlanText.Core(
            Plan(catalog, new Compare("title", CompareOp.Eq, new AlgebraValue.String("ab"))).Root);

        prefix.Bound.Should().Be("prefix");
        prefix.Range.Lower.Should().NotBeNull();
        prefix.Range.Upper.Should().NotBeNull();
        eq.Range.Lower.Should().NotBeNull();
        eq.Range.Lower!.Length.Should().BeGreaterThan(prefix.Range.Lower!.Length);
        eq.Range.Lower.Take(prefix.Range.Lower.Length).Should().Equal(prefix.Range.Lower);
        prefix.Range.Upper.Should().NotBeEquivalentTo(eq.Range.Upper);

        var site = Ready("site", FieldType.Int);
        Refuse(site, new PrefixMatch("site", "ab"))
            .Should().Be("prefix answers strings; 'site' is Int");
    }

    [Fact]
    public void In_is_one_sigma_and_any_contains_is_a_union_of_semi_joins()
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_aid", "articles", [new FieldSpec(FieldType.Long, Path: "a_id")]);
        catalog.DeclareIndex(
            "by_category",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true);

        var inn = Plan(catalog, new InList("a_id", new AlgebraValue[] { new AlgebraValue.Long(556), new AlgebraValue.Long(557) }));
        var any = Plan(catalog, new Composition(CompositionKind.Any, new Predicate[]
        {
            new ArrayContains("categories", new AlgebraValue.String("news")),
            new ArrayContains("categories", new AlgebraValue.String("sport")),
        }));

        PlanText.Core(inn.Root).Shape.Should().Be("sigma-in");
        PlanText.Core(any.Root).Shape.Should().Be("union");
        PlanText.Core(any.Root).Should().BeOfType<UnionNode>()
            .Which.Inputs.Should().AllBeOfType<SemiJoinNode>();
        inn.Explain.Should().NotBe(any.Explain);
    }

    [Fact]
    public void Exists_false_on_a_scalar_is_a_bounded_range()
    {
        var catalog = Ready("site", FieldType.Int);
        var plan = Plan(catalog, new Exists("site", false));
        var node = PlanText.Core(plan.Root).Should().BeOfType<ExistsRangeNode>().Subject;
        node.Range.Lower.Should().NotBeNull();
        node.Range.Upper.Should().NotBeNull();
        node.Present.Should().BeFalse();
    }

    [Fact]
    public void Exists_on_an_array_is_a_semi_join_or_an_anti_join()
    {
        var catalog = Catalog();
        catalog.DeclareIndex(
            "by_category",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true);

        PlanText.Core(Plan(catalog, new Exists("categories", true)).Root).Shape.Should().Be("semi-join");
        PlanText.Core(Plan(catalog, new Exists("categories", false)).Root).Shape.Should().Be("anti-join");
    }

    [Fact]
    public void All_intersects_and_select_sort_take_after_and_ids_plan()
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")], covered: [new FieldSpec(FieldType.String, Path: "title")]);
        catalog.DeclareIndex("by_aid", "articles", [new FieldSpec(FieldType.Long, Path: "a_id")]);

        var all = Plan(catalog, new Composition(CompositionKind.All, new Predicate[]
        {
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new Compare("a_id", CompareOp.Eq, new AlgebraValue.Long(5)),
        }));
        PlanText.Core(all.Root).Shape.Should().Be("intersect");

        // Sort + take + covered projection, without `after`.
        var sorted = new AlgebraQuery(
            new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)),
            new SortKey("title", Algebra.SortDirection.Ascending),
            Take: 10,
            After: null,
            Box: "articles",
            Select: new[] { "site", "title" });
        var planned = (PlannedQuery)AlgebraPlanner.Build(sorted, catalog.Snapshot());
        planned.Root.Should().BeOfType<ProjectNode>().Which.Covered.Should().BeTrue();
        PlanText.Describe(planned.Root).Should().Contain("sort title").And.Contain("take 10");

        // `after` with a field sort: refused from 2026-09-23 while a token was only an id, because an id is
        // not a position under a field sort. Since 2026-10-07 (229 R12.6, algebra.md § 3) the token
        // carries the sort key, so it plans, and `after` sits ABOVE the sort: it filters the sorted stream.
        var fieldPaged = sorted with { After = "cursor" };
        var fieldPlan = (PlannedQuery)AlgebraPlanner.Build(fieldPaged, catalog.Snapshot());
        var take = fieldPlan.Root.Should().BeOfType<ProjectNode>().Which.Input.Should().BeOfType<TakeNode>().Subject;
        take.Input.Should().BeOfType<AfterNode>().Which.Input.Should().BeOfType<SortNode>();

        // `after` with the order it actually pages in still plans, and the sort is free.
        var paged = sorted with { After = "cursor", Sort = new SortKey("id", Algebra.SortDirection.Ascending) };
        var pagedPlan = (PlannedQuery)AlgebraPlanner.Build(paged, catalog.Snapshot());
        PlanText.Describe(pagedPlan.Root).Should().Contain("after").And.NotContain("sort");

        var ids = Plan(catalog, new IdList(new AlgebraValue[] { new AlgebraValue.Long(1), new AlgebraValue.Long(2) }));
        PlanText.Core(ids.Root).Shape.Should().Be("ids");

        var free = new AlgebraQuery(null, new SortKey("id", Algebra.SortDirection.Ascending), 5, null, Box: "articles");
        PlanText.Describe(((PlannedQuery)AlgebraPlanner.Build(free, catalog.Snapshot())).Root)
            .Should().NotContain("sort");
    }

    [Fact]
    public void No_operator_can_tell_two_equal_array_elements_apart()
    {
        var ordinal = typeof(Predicate).Assembly.GetTypes()
            .Where(type => type.IsAssignableTo(typeof(Predicate)))
            .SelectMany(type => type.GetProperties())
            .Where(property => property.Name.Contains("Ord", System.StringComparison.Ordinal))
            .Select(property => property.DeclaringType!.Name)
            .ToList();

        ordinal.Should().BeEmpty(
            "207 A2 dropped ord. contains and exists are presence, in is one restriction, and none of them count duplicates. 210 must treat that as a semantic difference, not a bug to paper over");
    }

    [Fact]
    public void Negation_and_aggregation_are_refused_by_operator_name()
    {
        var catalog = Ready("site", FieldType.Int);
        Refuse(catalog, new Negation(new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1))))
            .Should().Be("operator 'not' is not supported");
        Refuse(catalog, new Aggregation("count"))
            .Should().Be("operator 'count' is not supported");
    }

    [Fact]
    public void Fanout_over_32_is_refused_and_the_cap_is_published()
    {
        SurfaceCapabilities.MaxPredicateFanout.Should().Be(32);
        SurfaceCapabilities.Published.Should().Be("maxPredicateFanout: 32");

        var catalog = Catalog();
        catalog.DeclareIndex(
            "by_category",
            "articles",
            [new FieldSpec(FieldType.String, Path: "categories")],
            isArray: true);
        var branches = new List<Predicate>();
        for (var i = 0; i < 33; i++)
        {
            branches.Add(new ArrayContains("categories", new AlgebraValue.String("c" + i)));
        }

        var refused = Refuse(catalog, new Composition(CompositionKind.Any, branches));
        refused.Should().Contain("33").And.Contain("maxPredicateFanout: 32").And.Contain("narrow");
        refused.Should().NotContain("sigma-in");

        var wide = new InList("a_id", Enumerable.Range(0, 40).Select(i => (AlgebraValue)new AlgebraValue.Long(i)).ToArray());
        catalog.DeclareIndex("by_aid", "articles", [new FieldSpec(FieldType.Long, Path: "a_id")]);
        PlanText.Core(Plan(catalog, wide).Root).Should().BeOfType<InNode>().Which.Points.Should().HaveCount(40);
    }

    [Fact]
    public void A_failed_index_names_the_failure()
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.SetState("by_site", IndexState.Failed, "backfill stopped");

        Refuse(catalog, new Compare("site", CompareOp.Eq, new AlgebraValue.Int(1)))
            .Should().Be("no ready index answers 'site'; 'by_site' failed: backfill stopped");
    }

    private static StowCatalog Catalog()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", IdSpec);
        return catalog;
    }

    private static StowCatalog Ready(string path, FieldType type)
    {
        var catalog = Catalog();
        catalog.DeclareIndex("by_" + path, "articles", [new FieldSpec(type, Path: path)]);
        return catalog;
    }

    private static AlgebraQuery Query(Predicate where) =>
        new(where, null, Take: 10, After: null, Box: "articles");

    private static PlannedQuery Plan(StowCatalog catalog, Predicate where) =>
        AlgebraPlanner.Build(Query(where), catalog.Snapshot()).Should().BeOfType<PlannedQuery>().Subject;

    private static string Refuse(StowCatalog catalog, Predicate where) =>
        AlgebraPlanner.Build(Query(where), catalog.Snapshot()).Should().BeOfType<RefusedQuery>().Subject.Message;

    private static KeyRange Range(StowCatalog catalog, CompareOp op) =>
        ((SigmaNode)PlanText.Core(Plan(catalog, new Compare("site", op, new AlgebraValue.Int(1))).Root)).Range;

    private static byte[]? EqLower(StowCatalog catalog) => Range(catalog, CompareOp.Eq).Lower;

    private static byte[]? EqUpper(StowCatalog catalog) => Range(catalog, CompareOp.Eq).Upper;
}

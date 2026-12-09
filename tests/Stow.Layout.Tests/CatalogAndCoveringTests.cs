using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class CatalogTests
{
    private static readonly FieldSpec IdSpec = new(FieldType.Long);

    private static StowCatalog WithBox(out BoxDefinition box)
    {
        var catalog = new StowCatalog();
        box = catalog.DeclareBox("articles", IdSpec);
        return catalog;
    }

    [Fact]
    public void Declaring_bumps_the_catalog_version()
    {
        var catalog = WithBox(out _);
        var before = catalog.Version;
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.Version.Should().BeGreaterThan(before);
    }

    /// <summary>
    /// 207 R5.4 — the line the whole plan-cache question turns on. V42's surface grows
    /// retroactively while a planner assumes a fixed schema, so a cached plan must survive
    /// a declaration. <b>Suboptimal is allowed; incorrect is not.</b>
    /// </summary>
    [Fact]
    public void A_declared_index_never_makes_an_in_flight_plan_incorrect()
    {
        var catalog = WithBox(out _);
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var plan = catalog.Snapshot();

        catalog.DeclareIndex("by_article", "articles", [new FieldSpec(FieldType.Long, Path: "article")]);

        plan.RequireIndex("by_site").Name.Should().Be("by_site");
        plan.Version.Should().BeLessThan(catalog.Version);
        plan.IndexesOf("articles").Should().HaveCount(1,
            "the old plan is unaware of the new index — unaware, not wrong");
    }

    /// <summary>
    /// 207 E4 — the one case R5.4 cannot cover. A dropped index makes a cached plan
    /// <b>incorrect</b>, not merely stale, so it is refused by name with the remedy.
    /// Silence is the failure mode this product exists to avoid.
    /// </summary>
    [Fact]
    public void A_dropped_index_fences_plans_built_before_the_drop()
    {
        var catalog = WithBox(out _);
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var plan = catalog.Snapshot();

        catalog.DropIndex("by_site");

        var act = () => plan.RequireIndex("by_site");
        act.Should().Throw<StalePlanException>()
            .WithMessage("*dropped after this plan was built*re-plan*");
    }

    [Fact]
    public void A_dropped_index_id_is_never_reused()
    {
        var catalog = WithBox(out _);
        var first = catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        catalog.DropIndex("by_site");
        var second = catalog.DeclareIndex("by_other", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);

        second.IndexId.Should().NotBe(first.IndexId,
            "keys bearing the old id may survive until compaction");
    }

    [Fact]
    public void An_index_built_with_another_encoder_is_refused_by_name()
    {
        var catalog = WithBox(out _);
        catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")]);
        var stale = new IndexDefinition("by_site", 99, "articles", [new FieldSpec(FieldType.Int, Path: "site")], [], false, EncoderVersion: 0);

        var act = () => EncoderVersion.RequireMatch(stale.Name, stale.EncoderVersion);
        act.Should().Throw<EncoderMismatchException>().WithMessage("*rebuild required*");
    }

    /// <summary>207 C2 — the covering declaration published as data a cost model can read.</summary>
    [Fact]
    public void Covering_is_published_as_facts_for_the_cost_model()
    {
        var catalog = WithBox(out _);
        catalog.DeclareIndex(
            "by_site_covering",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "site")],
            covered: [new FieldSpec(FieldType.String, Path: "title")]);

        var facts = catalog.Snapshot().Facts().Single();

        facts.Index.Should().Be("by_site_covering");
        facts.Covered.Should().HaveCount(1);
        facts.IsArray.Should().BeFalse();
        facts.CoversAll([0]).Should().BeTrue();
        facts.CoversAll([0, 1]).Should().BeFalse("the index carries one covered attribute, not two");
    }

    [Fact]
    public void An_index_on_a_box_that_does_not_exist_is_refused()
    {
        var catalog = new StowCatalog();
        var act = () => catalog.DeclareIndex("x", "missing", [new FieldSpec(FieldType.Int, Path: "site")]);
        act.Should().Throw<CatalogConflictException>();
    }
}

public sealed class CoveringTests
{
    private static readonly FieldSpec IdSpec = new(FieldType.Long);

    /// <summary>Counts Gets, because 207 C3 is about reads, not about time.</summary>
    private sealed class CountingStore : IOrderedStore
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);

        public int Gets { get; private set; }

        public void Put(byte[] key, byte[] value) => _values[Convert.ToHexString(key)] = value;

        public ValueTask<byte[]?> GetAsync(ReadOnlyMemory<byte> key, CancellationToken cancellationToken)
        {
            Gets++;
            return new ValueTask<byte[]?>(
                _values.TryGetValue(Convert.ToHexString(key.Span), out var value) ? value : null);
        }

        public IAsyncEnumerable<KeyValue> ScanAsync(KeyRange range, bool forward, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The covering test reads points, not ranges.");
    }

    private static (EntryReader Reader, CountingStore Documents, CountingStore Large, BoxDefinition Box, IndexDefinition Index) Fixture(
        IReadOnlyList<FieldSpec> covered)
    {
        var catalog = new StowCatalog();
        var box = catalog.DeclareBox("articles", IdSpec);
        var index = catalog.DeclareIndex("by_site", "articles", [new FieldSpec(FieldType.Int, Path: "site")], covered);
        var documents = new CountingStore();
        var large = new CountingStore();
        return (new EntryReader(documents, large), documents, large, box, index);
    }

    /// <summary>
    /// The lever the whole spec is built around: <c>_count</c> is 11 ms where the page is
    /// 77 ms, so ~86 % of a query is body fetch and decode. A covered query must touch the
    /// document space <b>zero</b> times — asserted by counting reads, the same discipline
    /// 206 C2 used for iterator steps.
    /// </summary>
    [Fact]
    public async Task A_covered_query_reads_no_documents()
    {
        var (reader, documents, large, box, index) = Fixture([new FieldSpec(FieldType.String, Path: "title")]);
        var key = LayoutKeys.IndexKey(index.IndexId, index.Key, box.IdSpec, [new TypedValue.IntValue(3)], new TypedValue.LongValue(7));
        var value = OrderPreservingEncoder.Encode(
            [new FieldSpec(FieldType.String, Path: "title")],
            [new TypedValue.StringValue("Shoes")]);

        var row = await reader.ReadAsync(index, box, key, value, needsBody: false, CancellationToken.None);

        row.Id.Should().Be(new TypedValue.LongValue(7));
        row.Covered.Single().Should().Be(new TypedValue.StringValue("Shoes"));
        row.Body.Should().BeNull();
        documents.Gets.Should().Be(0, "covering exists precisely to remove this read");
        large.Gets.Should().Be(0);
    }

    [Fact]
    public async Task A_query_that_needs_the_body_pays_exactly_one_read_when_it_is_inline()
    {
        var (reader, documents, large, box, index) = Fixture([]);
        var docKey = LayoutKeys.DocumentKey(box.IdSpec, new TypedValue.LongValue(7));
        var body = new byte[] { 1, 2, 3 };
        documents.Put(docKey, [0x00, .. body]);

        var key = LayoutKeys.IndexKey(index.IndexId, index.Key, box.IdSpec, [new TypedValue.IntValue(3)], new TypedValue.LongValue(7));
        var row = await reader.ReadAsync(index, box, key, [], needsBody: true, CancellationToken.None);

        row.Body.Should().Equal(body);
        documents.Gets.Should().Be(1);
        large.Gets.Should().Be(0, "a small body never touches the overflow family");
    }

    /// <summary>
    /// 207 A4 — the body/meta split's read-side cost, stated as a test: the second Get
    /// happens only when the body actually overflowed.
    /// </summary>
    [Fact]
    public async Task A_large_body_costs_a_second_read_and_a_small_one_does_not()
    {
        var (reader, documents, large, box, _) = Fixture([]);
        var docKey = LayoutKeys.DocumentKey(box.IdSpec, new TypedValue.LongValue(8));
        var payload = new byte[DocumentCodec.InlineBodyMaxBytes + 1];
        Array.Fill(payload, (byte)7);
        documents.Put(docKey, [0x01]);
        large.Put(LayoutKeys.LargeKey(docKey), payload);

        var body = await reader.BodyAsync(box, new TypedValue.LongValue(8), CancellationToken.None);

        body.Should().Equal(payload);
        documents.Gets.Should().Be(1);
        large.Gets.Should().Be(1);
    }
}

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Loading;
using Stow.Layout.Writes;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class ExtractorTests
{
    private static IndexDefinition Index(string name, params FieldSpec[] key) =>
        Index(name, false, key);

    private static IndexDefinition Index(string name, bool unique, params FieldSpec[] key)
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        return catalog.DeclareIndex("articles_" + name, "articles", key, isUnique: unique);
    }

    private static IReadOnlyList<IndexEntry> Of(string json, IndexDefinition index) =>
        DocumentExtractor.Extract(json, [index])[index.Name];

    [Fact]
    public void Dot_walks_objects()
    {
        var index = Index("sku", new FieldSpec(FieldType.String, Path: "item.sku"));
        Of("""{"item":{"sku":"S1"}}""", index).Single().Key[0]
            .Should().Be(new TypedValue.StringValue("S1"));
    }

    [Fact]
    public void Brackets_fan_out_over_elements()
    {
        var index = Index("sku", new FieldSpec(FieldType.String, Path: "items[].sku"));
        var entries = Of("""{"items":[{"sku":"S1"},{"sku":"S2"}]}""", index);
        entries.Select(entry => entry.Key[0]).Should().Equal(
            new TypedValue.StringValue("S1"),
            new TypedValue.StringValue("S2"));
    }

    [Fact]
    public void A_second_array_in_the_path_is_refused_at_declaration()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        var act = () => catalog.DeclareIndex("nested", "articles", [new FieldSpec(FieldType.Int, Path: "a[].b[]")]);
        act.Should().Throw<CatalogConflictException>().WithMessage("*at most one []*");
    }

    [Fact]
    public void An_array_inside_an_element_is_refused()
    {
        var index = Index("tags", new FieldSpec(FieldType.Int, Path: "items[].tags"));
        var act = () => Of("""{"items":[{"tags":[1]}]}""", index);
        act.Should().Throw<NestedArrayNotSupportedException>()
            .WithMessage("*reaches an array inside an array*");
    }

    [Fact]
    public void Two_array_fields_are_refused()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        var act = () => catalog.DeclareIndex(
            "both",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "tags", IsArray: true), new FieldSpec(FieldType.Int, Path: "sites", IsArray: true)]);
        act.Should().Throw<MultipleArrayFieldsNotSupportedException>()
            .WithMessage("Index 'both' declares multiple array fields. At most one array field per multikey index is permitted.");
    }

    [Fact]
    public void A_missing_field_is_absent_and_an_explicit_null_is_null()
    {
        var index = Index("site", new FieldSpec(FieldType.Int, Path: "site"));
        Of("""{"other":1}""", index).Single().Key[0].Should().Be(TypedValue.Absent);
        Of("""{"site":null}""", index).Single().Key[0].Should().Be(TypedValue.Null);
    }

    [Fact]
    public void An_empty_array_is_empty_and_a_missing_one_is_absent()
    {
        // algebra.md § 2, V54 (218 K5).
        var index = Index("tags", new FieldSpec(FieldType.Int, Path: "tags", IsArray: true));
        Of("""{"tags":[]}""", index).Single().Key[0].Should().Be(TypedValue.Empty);
        Of("""{}""", index).Single().Key[0].Should().Be(TypedValue.Absent);
    }

    [Theory]
    [InlineData("""{"tags":null}""", "tags")]
    [InlineData("""{"tags":[1,null]}""", "tags")]
    public void A_null_array_or_null_element_is_refused_by_name(string body, string path)
    {
        // V54: a declared array is [] or holds values, never null.
        var index = Index("tags", new FieldSpec(FieldType.Int, Path: "tags", IsArray: true));
        var act = () => Of(body, index);
        act.Should().Throw<ArrayNullException>().Which.FieldPath.Should().Be(path);
    }

    [Theory]
    [InlineData("""{"items":null}""")]
    [InlineData("""{"items":[{"sku":null}]}""")]
    public void A_path_into_elements_refuses_null_by_name(string body)
    {
        var index = Index("sku", new FieldSpec(FieldType.String, Path: "items[].sku"));
        var act = () => Of(body, index);
        act.Should().Throw<ArrayNullException>();
    }

    [Fact]
    public void Empty_encodes_between_absent_and_values_and_reads_back_as_empty()
    {
        var field = new FieldSpec(FieldType.Int, Path: "tags", IsArray: true);
        var absent = OrderPreservingEncoder.Encode([field], [TypedValue.Absent]);
        var empty = OrderPreservingEncoder.Encode([field], [TypedValue.Empty]);
        var value = OrderPreservingEncoder.Encode([field], [new TypedValue.IntValue(int.MinValue)]);
        OrderPreservingEncoder.CompareUnsigned(absent, empty).Should().BeNegative();
        OrderPreservingEncoder.CompareUnsigned(empty, value).Should().BeNegative();
        OrderPreservingEncoder.Decode(empty, [field])[0].Should().Be(TypedValue.Empty);
        var scalar = new FieldSpec(FieldType.Int, Path: "site");
        var encodeEmptyScalar = () => OrderPreservingEncoder.Encode([scalar], [TypedValue.Empty]);
        encodeEmptyScalar.Should().Throw<NotEncodableException>();
    }

    [Fact]
    public void A_path_into_elements_is_absent_until_some_element_has_it()
    {
        var index = Index("sku", new FieldSpec(FieldType.String, Path: "items[].sku"));
        Of("""{"items":[]}""", index).Single().Key[0].Should().Be(TypedValue.Absent);
        Of("""{"items":[{}]}""", index).Single().Key[0].Should().Be(TypedValue.Absent);
        Of("""{"items":[{},{"sku":"S1"}]}""", index).Single().Key[0].Should().Be(new TypedValue.StringValue("S1"));
    }

    [Fact]
    public void Equal_elements_are_one_entry()
    {
        var index = Index("tags", new FieldSpec(FieldType.Int, Path: "tags", IsArray: true));
        Of("""{"tags":[1,1,2]}""", index).Select(entry => entry.Key[0]).Should().Equal(
            new TypedValue.IntValue(1),
            new TypedValue.IntValue(2));
    }

    [Fact]
    public void A_value_of_the_wrong_type_is_refused()
    {
        var index = Index("site", new FieldSpec(FieldType.Int, Path: "site"));
        var act = () => Of("""{"site":"no"}""", index);
        act.Should().Throw<DocumentTypeException>()
            .WithMessage("Field 'site' expected type 'number' but found '\"no\"'.");
    }

    [Fact]
    public void A_scalar_path_that_meets_an_array_is_refused()
    {
        var index = Index("sku", new FieldSpec(FieldType.String, Path: "items.sku"));
        var act = () => Of("""{"items":[{"sku":"S1"}]}""", index);
        act.Should().Throw<PathCrossesArrayException>()
            .WithMessage("Field path 'items.sku' reaches into 'items', which is an array in this document.");
    }

    [Fact]
    public void Strings_are_truncated_to_255_utf8_bytes_without_splitting_a_code_point()
    {
        var index = Index("name", new FieldSpec(FieldType.String, Path: "name"));
        var longAscii = new string('a', 300);
        var stored = (TypedValue.StringValue)Of($$"""{"name":"{{longAscii}}"}""", index).Single().Key[0];
        global::System.Text.Encoding.UTF8.GetByteCount(stored.Value).Should().Be(255);

        var boundary = new string('a', 254) + "€";
        var cut = (TypedValue.StringValue)Of(
            JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = boundary }),
            index).Single().Key[0];
        cut.Value.Should().Be(new string('a', 254));
    }

    [Fact]
    public void Fold_happens_before_the_byte_cut()
    {
        var index = Index("name", new FieldSpec(FieldType.String, FoldInvariant: true, Path: "name"));
        Of("""{"name":"ABC"}""", index).Single().Key[0].Should().Be(new TypedValue.StringValue("abc"));
    }

    [Fact]
    public void There_is_no_array_length_ceiling()
    {
        var index = Index("tags", new FieldSpec(FieldType.Int, Path: "tags", IsArray: true));
        var body = new StringBuilder("{\"tags\":[");
        for (var i = 0; i < 40_000; i++)
        {
            if (i > 0)
            {
                body.Append(',');
            }

            body.Append(i % 10);
        }

        body.Append("]}");
        Of(body.ToString(), index).Should().HaveCount(10);
    }

    [Fact]
    public void An_empty_array_a_missing_field_and_elements_all_carry_the_leading_field()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        var index = catalog.DeclareIndex(
            "by_site",
            "articles",
            [new FieldSpec(FieldType.Int, Path: "site"), new FieldSpec(FieldType.Int, Path: "categories", IsArray: true)]);
        foreach (var json in new[] { """{"site":1,"categories":[]}""", """{"site":1}""", """{"site":1,"categories":[7]}""" })
        {
            Of(json, index).Should().OnlyContain(entry => entry.Key[0].Equals(new TypedValue.IntValue(1)));
        }
    }

    [Fact]
    public void A_key_field_without_a_path_is_refused_and_brackets_mark_that_field()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", new FieldSpec(FieldType.String, Path: "id"));
        var missing = () => catalog.DeclareIndex("bare", "articles", [new FieldSpec(FieldType.Int)]);
        missing.Should().Throw<CatalogConflictException>().WithMessage("*no path*");

        var tagged = catalog.DeclareIndex("tags", "articles", [new FieldSpec(FieldType.Int, Path: "tags[]")]);
        tagged.Key[0].IsArray.Should().BeTrue();
        tagged.IsArray.Should().BeTrue();

        var legacy = catalog.DeclareIndex("categories", "articles", [new FieldSpec(FieldType.Int, Path: "categories")], isArray: true);
        legacy.Key[0].IsArray.Should().BeTrue();
    }

    [Fact]
    public async Task An_index_record_with_only_the_whole_index_array_flag_reads_its_array_field()
    {
        // 235 R4: the catalogue in -meta-. An index record whose fields carry no per-field array flag, only the
        // index's own, still reads the array field as the one that is an array (IndexPaths.LegacyArrayField).
        var store = new MemoryMeta();
        async Task Put(string key, string value)
        {
            var write = new OrderedWrite();
            write.Put(0, System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(value));
            await store.ApplyAsync(write, CancellationToken.None);
        }

        await Put("layout", CatalogStore.LayoutVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Put("version", "2");
        await Put("next\u0000index", "3");
        await Put("col\u000000000010", """{"Id":{"Path":"id","Type":"String","Direction":"Ascending","Fold":false},"CreatedUtc":"2026-10-23T00:00:00Z","StringIdLength":255,"State":"live"}""");
        await Put("idx\u000000000002", """{"Name":"categories","IndexId":2,"Box":16,"Key":[{"Path":"site","Type":"Int","Direction":"Ascending","Fold":false},{"Path":"categories","Type":"Int","Direction":"Ascending","Fold":false}],"Covered":[],"IsArray":true,"EncoderVersion":1,"State":"Ready","Failure":null}""");
        await Put("alias\u000000000010\u0000categories", "2");

        var records = await CatalogStore.ReadAsync(store, CancellationToken.None);
        var loaded = StowCatalog.Import(CatalogStore.ToState(records!, new Dictionary<int, string> { [16] = "articles" }));
        var index = loaded.Snapshot().RequireIndex("articles/categories");
        index.IsArray.Should().BeTrue();
        index.Key[0].IsArray.Should().BeFalse();
        index.Key[1].IsArray.Should().BeTrue();
        index.IsUnique.Should().BeFalse();
    }

    [Fact]
    public async Task A_catalogue_written_at_layout_4_is_refused_by_name()
    {
        // Spec 011 C4: layout 4 may hold string entries made from numbers and timestamps read in a local zone.
        var store = new MemoryMeta();
        var write = new OrderedWrite();
        write.Put(0, System.Text.Encoding.UTF8.GetBytes("layout"), System.Text.Encoding.UTF8.GetBytes("4"));
        write.Put(0, System.Text.Encoding.UTF8.GetBytes("version"), System.Text.Encoding.UTF8.GetBytes("2"));
        await store.ApplyAsync(write, CancellationToken.None);

        var act = () => CatalogStore.ReadAsync(store, CancellationToken.None);

        (await act.Should().ThrowAsync<CatalogConflictException>()).WithMessage("*layout v4*this build reads v5*");
    }

    private sealed class MemoryMeta : IOrderedStore, IOrderedWriter
    {
        private readonly Dictionary<string, byte[]> _rows = new();

        public ValueTask ApplyAsync(OrderedWrite write, CancellationToken cancellationToken)
        {
            foreach (var mutation in write.Mutations)
            {
                var key = System.Convert.ToHexString(mutation.Key);
                if (mutation.Kind == OrderedWrite.MutationKind.Put)
                {
                    _rows[key] = mutation.Value!;
                }
                else if (mutation.Kind == OrderedWrite.MutationKind.Delete)
                {
                    _rows.Remove(key);
                }
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<byte[]?> GetAsync(System.ReadOnlyMemory<byte> key, CancellationToken cancellationToken) =>
            new(_rows.TryGetValue(System.Convert.ToHexString(key.Span), out var value) ? value : null);

        public async IAsyncEnumerable<KeyValue> ScanAsync(
            KeyRange range,
            bool forward,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var row in _rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new KeyValue(System.Convert.FromHexString(row.Key), row.Value);
            }

            await Task.CompletedTask;
        }
    }
}

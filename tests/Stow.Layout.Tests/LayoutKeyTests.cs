using System;
using System.Collections.Generic;
using System.Linq;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class LayoutKeyTests
{
    private static readonly FieldSpec IdSpec = new(FieldType.Long);
    private static readonly FieldSpec[] SiteAndArticle = [new(FieldType.Int), new(FieldType.Long)];

    private static TypedValue Id(long v) => new TypedValue.LongValue(v);

    [Fact]
    public void Document_and_index_keys_live_in_different_spaces()
    {
        var doc = LayoutKeys.DocumentKey(IdSpec, Id(7));
        var idx = LayoutKeys.IndexKey(2, [new FieldSpec(FieldType.Int)], IdSpec, [new TypedValue.IntValue(3)], Id(7));

        doc[0].Should().Be(LayoutKeys.Document);
        idx[0].Should().Be(LayoutKeys.Index);
        OrderPreservingEncoder.CompareUnsigned(doc, idx).Should().BeNegative(
            "the document space sorts before the index space, so neither scan can walk into the other");
    }

    [Fact]
    public void Every_document_of_a_box_is_one_range_and_its_entries_and_bodies_are_outside_it()
    {
        // 235 R3: a stow_box is one Crystal box; inside it the tag keeps documents, index entries and bodies apart.
        var inside = new[] { Id(long.MinValue), Id(-1), Id(0), Id(1), Id(long.MaxValue) }
            .Select(v => LayoutKeys.DocumentKey(IdSpec, v))
            .ToList();
        var range = LayoutKeys.BoxRange();

        foreach (var key in inside)
        {
            OrderPreservingEncoder.CompareUnsigned(range.Lower!, key).Should().BeNegative();
            OrderPreservingEncoder.CompareUnsigned(key, range.Upper!).Should().BeNegative();
        }

        var entry = LayoutKeys.IndexKey(2, [new FieldSpec(FieldType.Int)], IdSpec, [new TypedValue.IntValue(3)], Id(0));
        var body = LayoutKeys.LargeKey(LayoutKeys.DocumentKey(IdSpec, Id(0)));
        OrderPreservingEncoder.CompareUnsigned(entry, range.Upper!).Should().BeGreaterThanOrEqualTo(0,
            "an index entry must fall outside the document range, or a document scan would read it");
        OrderPreservingEncoder.CompareUnsigned(body, range.Upper!).Should().BeGreaterThanOrEqualTo(0,
            "an overflow body must fall outside the document range");
        body[0].Should().Be(LayoutKeys.Large);
    }

    /// <summary>
    /// 207 B3. An array entry and a scalar entry are byte-identical in shape; only the
    /// number a document contributes differs. 211 and 212 reason about one thing with two
    /// cardinality rules, and this is the assertion that keeps that true.
    /// </summary>
    [Fact]
    public void An_array_entry_and_a_scalar_entry_have_the_same_shape()
    {
        var scalar = LayoutKeys.IndexKey(3, [new FieldSpec(FieldType.String)], IdSpec, [new TypedValue.StringValue("shoes")], Id(42));
        var arrayElement = LayoutKeys.IndexKey(4, [new FieldSpec(FieldType.String)], IdSpec, [new TypedValue.StringValue("shoes")], Id(42));

        scalar[0].Should().Be(arrayElement[0]);
        scalar.Length.Should().Be(arrayElement.Length);
        scalar.AsSpan(1 + LayoutKeys.IdBytes).ToArray()
            .Should().Equal(arrayElement.AsSpan(1 + LayoutKeys.IdBytes).ToArray(),
                "only the index id differs — the entry itself is one shape");
    }

    /// <summary>
    /// 207 A2. Dropping <c>ord</c> means an index entry is <c>(index_id, enc(v), pk)</c>,
    /// so <b>two equal elements of one array collapse to one entry</b>. That is a visible
    /// semantic, not an implementation detail. Asserted here so it is a decision on the
    /// record rather than a surprise.
    /// </summary>
    [Fact]
    public void Dropping_ord_deduplicates_repeated_equal_array_elements()
    {
        var first = LayoutKeys.IndexKey(5, [new FieldSpec(FieldType.String)], IdSpec, [new TypedValue.StringValue("red")], Id(1));
        var second = LayoutKeys.IndexKey(5, [new FieldSpec(FieldType.String)], IdSpec, [new TypedValue.StringValue("red")], Id(1));

        first.Should().Equal(second,
            "['red','red'] writes one entry, not two");
    }

    [Fact]
    public void An_index_key_reads_back_to_its_values_and_its_document_id()
    {
        var key = LayoutKeys.IndexKey(
            11, SiteAndArticle, IdSpec,
            [new TypedValue.IntValue(3), new TypedValue.LongValue(556)],
            Id(99));

        var read = LayoutKeys.ReadIndexKey(key, SiteAndArticle, IdSpec);

        read.IndexId.Should().Be(11);
        read.KeyValues[0].Should().Be(new TypedValue.IntValue(3));
        read.KeyValues[1].Should().Be(new TypedValue.LongValue(556));
        read.Id.Should().Be(Id(99));
    }

    [Fact]
    public void A_document_key_reads_back_to_its_id()
    {
        var key = LayoutKeys.DocumentKey(IdSpec, Id(-17));
        LayoutKeys.ReadDocumentKey(key, IdSpec).Should().Be(Id(-17));
    }

    [Fact]
    public void A_prefix_of_the_leading_fields_is_a_half_open_range()
    {
        var match = LayoutKeys.IndexKey(
            12, SiteAndArticle, IdSpec,
            [new TypedValue.IntValue(3), new TypedValue.LongValue(556)], Id(1));
        var otherSite = LayoutKeys.IndexKey(
            12, SiteAndArticle, IdSpec,
            [new TypedValue.IntValue(4), new TypedValue.LongValue(556)], Id(1));

        var range = LayoutKeys.IndexPrefix(12, [SiteAndArticle[0]], [new TypedValue.IntValue(3)]);

        OrderPreservingEncoder.CompareUnsigned(range.Lower!, match).Should().BeNegative();
        OrderPreservingEncoder.CompareUnsigned(match, range.Upper!).Should().BeNegative();
        OrderPreservingEncoder.CompareUnsigned(otherSite, range.Upper!).Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void Index_entries_sort_by_value_then_by_document_id()
    {
        var keys = new List<byte[]>
        {
            Entry(7, 2), Entry(3, 9), Entry(3, 1), Entry(7, 1),
        };

        var sorted = keys
            .OrderBy(k => k, Comparer<byte[]>.Create((a, b) => OrderPreservingEncoder.CompareUnsigned(a, b)))
            .Select(Convert.ToHexString)
            .ToList();

        sorted.Should().Equal(
            Convert.ToHexString(Entry(3, 1)),
            Convert.ToHexString(Entry(3, 9)),
            Convert.ToHexString(Entry(7, 1)),
            Convert.ToHexString(Entry(7, 2)));

        static byte[] Entry(long value, long id) =>
            LayoutKeys.IndexKey(13, [new FieldSpec(FieldType.Long)], IdSpec, [new TypedValue.LongValue(value)], new TypedValue.LongValue(id));
    }

    /// <summary>
    /// 207 A6. The key length is a budget, chosen rather than inherited, and
    /// <b>refused rather than truncated</b> — a truncated key is a wrong
    /// answer, a refused one is an error message.
    /// </summary>
    [Fact]
    public void A_key_over_the_budget_is_refused_rather_than_truncated()
    {
        var wide = Enumerable.Range(0, 8).Select(_ => new FieldSpec(FieldType.String)).ToArray();
        var values = Enumerable.Range(0, 8)
            .Select(_ => (TypedValue)new TypedValue.StringValue(new string('x', 200)))
            .ToArray();

        var act = () => LayoutKeys.IndexKey(14, wide, IdSpec, values, Id(1));

        act.Should().Throw<NotEncodableException>().WithMessage($"*{LayoutKeys.MaxKeyBytes}*");
    }
}

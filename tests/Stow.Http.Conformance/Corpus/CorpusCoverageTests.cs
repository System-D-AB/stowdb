using System;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Stow.Http.Conformance.Corpus;

/// <summary>
/// Verifies that the declared corpus satisfies every requirement of the R4.1 table (Task A6 / R4.3).
/// </summary>
public sealed class CorpusCoverageTests
{
    [Fact]
    public void Corpus_HasFieldAbsentFromDocument()
    {
        // R4.1: field absent from document
        var docs = Corpus.OrdersDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var hasAbsentGiftMessage = docs.Any(d => !d.RootElement.TryGetProperty("giftMessage", out _));
        var hasAbsentDeliveredAt = docs.Any(d => !d.RootElement.TryGetProperty("deliveredAt", out _));

        hasAbsentGiftMessage.Should().BeTrue("Corpus must include documents where giftMessage is absent (three-state null)");
        hasAbsentDeliveredAt.Should().BeTrue("Corpus must include documents where deliveredAt is absent");
    }

    [Fact]
    public void Corpus_HasFieldExplicitlyNull()
    {
        // R4.1: field explicitly null
        var docs = Corpus.OrdersDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var hasExplicitNull = docs.Any(d => d.RootElement.TryGetProperty("giftMessage", out var prop) && prop.ValueKind == JsonValueKind.Null);

        hasExplicitNull.Should().BeTrue("Corpus must include documents where giftMessage is explicitly null");
    }

    [Fact]
    public void Corpus_HasEmptyArray()
    {
        // R4.1: empty array []
        var docs = Corpus.ProductsDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var hasEmptyArray = docs.Any(d => d.RootElement.TryGetProperty("tags", out var prop) &&
                                          prop.ValueKind == JsonValueKind.Array &&
                                          prop.GetArrayLength() == 0);

        hasEmptyArray.Should().BeTrue("Corpus must include a document with an empty tags array");
    }

    [Fact]
    public void Corpus_HasDuplicateValuesAcrossDocuments()
    {
        // R4.1: duplicate values across documents. An explicit null status is a legitimate
        // corpus value since 037 F1 (null on a twice-indexed field), so null maps to a sentinel
        // key rather than crashing the grouping.
        var orders = Corpus.OrdersDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var statusCounts = orders
            .GroupBy(d => d.RootElement.GetProperty("status").GetString() ?? "<null>")
            .ToDictionary(g => g.Key, g => g.Count());

        statusCounts.Values.Any(c => c > 1).Should().BeTrue("Corpus must include duplicate status values across documents");
    }

    [Fact]
    public void Corpus_HasSameValueInTwoFields()
    {
        // R4.1: same value in two fields (cross-talk protection)
        var orders = Corpus.OrdersDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var hasSameValInTwoFields = orders.Any(d =>
            d.RootElement.TryGetProperty("billingZip", out var b) &&
            d.RootElement.TryGetProperty("shippingZip", out var s) &&
            b.GetString() == s.GetString());

        hasSameValInTwoFields.Should().BeTrue("Corpus must include documents with identical values across two distinct fields");
    }

    [Fact]
    public void Corpus_HasNonAsciiAndMixedCaseStrings()
    {
        // R4.1: non-ASCII and mixed-case strings
        var prods = Corpus.ProductsDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var hasNonAscii = prods.Any(d => d.RootElement.GetProperty("description").GetString()!.Any(c => c > 127));

        var custs = Corpus.CustomersDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var hasMixedCaseEmail = custs.Any(d => d.RootElement.GetProperty("email").GetString()!.Any(char.IsUpper));

        hasNonAscii.Should().BeTrue("Corpus must include non-ASCII characters");
        hasMixedCaseEmail.Should().BeTrue("Corpus must include mixed-case strings");
    }

    [Fact]
    public void Corpus_HasStringAtAndBeyond255Bytes()
    {
        // R4.1: string at and beyond 255 bytes
        var prods = Corpus.ProductsDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var descs = prods.Select(d => System.Text.Encoding.UTF8.GetByteCount(d.RootElement.GetProperty("description").GetString()!)).ToList();

        descs.Any(len => len == 255).Should().BeTrue("Corpus must include exact 255-byte UTF-8 string");
        descs.Any(len => len > 255).Should().BeTrue("Corpus must include > 255-byte UTF-8 string");
    }

    [Fact]
    public void Corpus_HasNumericBoundaries()
    {
        // R4.1: numeric boundaries: 0, negative, fractional, very large
        var prods = Corpus.ProductsDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var prices = prods.Select(d => d.RootElement.GetProperty("price").GetDecimal()).ToList();

        prices.Any(p => p == 0m).Should().BeTrue("Corpus must include zero price");
        prices.Any(p => p < 0m).Should().BeTrue("Corpus must include negative price");
        prices.Any(p => p > 0m && p < 1m).Should().BeTrue("Corpus must include fractional price");
        prices.Any(p => p >= 900000m).Should().BeTrue("Corpus must include large numeric price");
    }

    [Fact]
    public void Corpus_HasBooleanFalse()
    {
        // R4.1: boolean false (not just true)
        var orders = Corpus.OrdersDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var hasFalse = orders.Any(d => d.RootElement.TryGetProperty("isGift", out var p) && p.GetBoolean() == false);
        var hasTrue = orders.Any(d => d.RootElement.TryGetProperty("isGift", out var p) && p.GetBoolean() == true);

        hasFalse.Should().BeTrue("Corpus must include boolean false");
        hasTrue.Should().BeTrue("Corpus must include boolean true");
    }

    [Fact]
    public void Corpus_HasTimestampsAcrossDstBoundaryAndWithOffsets()
    {
        // R4.1: timestamps across DST boundary and with offsets
        var ledger = Corpus.LedgerDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var timestamps = ledger.Select(d => d.RootElement.GetProperty("postedAt").GetString()!).ToList();

        timestamps.Any(t => t.Contains("+01:00")).Should().BeTrue("Corpus must include UTC+1 offset");
        timestamps.Any(t => t.Contains("+02:00")).Should().BeTrue("Corpus must include UTC+2 offset");
        timestamps.Any(t => t.EndsWith('Z') || t.EndsWith('z')).Should().BeTrue("Corpus must include Z offset");
    }

    [Fact]
    public void Corpus_HasArrayWithOneAndManyElements()
    {
        // R4.1: array with one element and one with many
        var prods = Corpus.ProductsDocuments.Select(d => JsonDocument.Parse(d.Json)).ToList();
        var tagArrays = prods
            .Where(d => d.RootElement.TryGetProperty("tags", out var p) && p.ValueKind == JsonValueKind.Array)
            .Select(d => d.RootElement.GetProperty("tags").GetArrayLength())
            .ToList();

        tagArrays.Any(len => len == 1).Should().BeTrue("Corpus must include array with exactly 1 element");
        tagArrays.Any(len => len > 2).Should().BeTrue("Corpus must include array with multiple elements");
    }

    [Fact]
    public void Corpus_HasDocumentsDifferingOnlyInSortField()
    {
        // R4.1: documents differing only in the sort field
        var doc1 = Corpus.OrdersDocuments.First(d => d.Key == "order.shipped.1");
        var doc2 = Corpus.OrdersDocuments.First(d => d.Key == "order.shipped.2");

        var j1 = JsonDocument.Parse(doc1.Json).RootElement;
        var j2 = JsonDocument.Parse(doc2.Json).RootElement;

        j1.GetProperty("status").GetString().Should().Be(j2.GetProperty("status").GetString());
        j1.GetProperty("total").GetDecimal().Should().Be(j2.GetProperty("total").GetDecimal());
        j1.GetProperty("isGift").GetBoolean().Should().NotBe(j2.GetProperty("isGift").GetBoolean());
    }
}

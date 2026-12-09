using System;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

/// <summary>
/// Pinned bytes for <see cref="TextCollation.Fold"/>. A runtime whose
/// <c>ToLowerInvariant</c> changes these goes red here instead of an index
/// silently disagreeing with a query.
/// </summary>
public sealed class FoldCorpusTests
{
    private static readonly FieldSpec Folded = new(FieldType.String, FoldInvariant: true);

    [Theory]
    [InlineData("AbC", "026162630001")]
    [InlineData("ß", "02C39F0001")]
    [InlineData("İ", "02C4B00001")]
    [InlineData("ı", "02C4B10001")]
    [InlineData("User@Example.COM", "0275736572406578616D706C652E636F6D0001")]
    public void Fold_corpus_bytes_stay_pinned(string text, string hex)
    {
        var key = OrderPreservingEncoder.Encode([Folded], [new TypedValue.StringValue(text)]);
        Convert.ToHexString(key).Should().Be(hex);
    }

    [Fact]
    public void Unicode_ci_is_refused_and_the_two_published_tokens_canonicalise()
    {
        var act = () => TextCollation.Canonical("UNICODE_CI");
        act.Should().Throw<CollationNotSupportedException>().WithMessage("*UNICODE_CI*");
        TextCollation.Canonical("fold_invariant").Should().Be(TextCollation.FoldInvariant);
        TextCollation.Canonical("").Should().Be(TextCollation.Binary);
    }
}

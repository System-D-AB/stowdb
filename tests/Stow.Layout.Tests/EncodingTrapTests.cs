using System;
using System.Linq;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class EncodingTrapTests
{
    private static readonly FieldSpec LongField = new(FieldType.Long);
    private static readonly FieldSpec DoubleField = new(FieldType.Double);
    private static readonly FieldSpec[] Pair = [new(FieldType.String), new(FieldType.String)];

    /// <summary>
    /// 2026-09-22, shown red against <see cref="NaiveEncoder"/> before these
    /// assertions ran on the real encoder:
    /// <c>-0.0</c>: Expected NaiveEncoder.Double(-0.0) to be equal to
    /// {0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00}, but
    /// {0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00} differs at index 0.
    /// <c>("ab","c")</c>: Did not expect collections {0x61, 0x62, 0x63} and
    /// {0x61, 0x62, 0x63} to be equal.
    /// <c>age &gt; 0</c>: Expected CompareUnsigned(Long(-5), Long(0)) to be
    /// negative, but found 255.
    /// </summary>
    [Fact]
    public void Negative_zero_encodes_as_positive_zero()
    {
        var neg = Encode(DoubleField, new TypedValue.DoubleValue(-0.0));
        var pos = Encode(DoubleField, new TypedValue.DoubleValue(0.0));
        neg.Should().Equal(pos);
    }

    [Fact]
    public void Ab_c_does_not_collide_with_a_bc()
    {
        var left = OrderPreservingEncoder.Encode(Pair, [new TypedValue.StringValue("ab"), new TypedValue.StringValue("c")]);
        var right = OrderPreservingEncoder.Encode(Pair, [new TypedValue.StringValue("a"), new TypedValue.StringValue("bc")]);
        left.Should().NotEqual(right);
    }

    [Fact]
    public void Age_greater_than_zero_does_not_return_negative_five()
    {
        var negative = Encode(LongField, new TypedValue.LongValue(-5));
        var zero = Encode(LongField, new TypedValue.LongValue(0));
        var positive = Encode(LongField, new TypedValue.LongValue(5));
        OrderPreservingEncoder.CompareUnsigned(negative, zero).Should().BeNegative();
        OrderPreservingEncoder.CompareUnsigned(negative, positive).Should().BeNegative();
        OrderPreservingEncoder.CompareUnsigned(zero, positive).Should().BeNegative();
    }

    /// <summary>
    /// The same three assertions, pointed at <see cref="NaiveEncoder"/>, failed
    /// before the real encoder existed. Failure text from that run is recorded
    /// on <see cref="Naive_encoder_still_has_the_three_traps"/>.
    /// </summary>
    [Fact]
    public void Naive_encoder_still_has_the_three_traps()
    {
        NaiveEncoder.Double(-0.0).Should().NotEqual(NaiveEncoder.Double(0.0));
        NaiveEncoder.Strings("ab", "c").Should().Equal(NaiveEncoder.Strings("a", "bc"));
        OrderPreservingEncoder.CompareUnsigned(NaiveEncoder.Long(-5), NaiveEncoder.Long(0)).Should().BePositive();
    }

    private static byte[] Encode(FieldSpec field, TypedValue value) =>
        OrderPreservingEncoder.Encode([field], [value]);
}

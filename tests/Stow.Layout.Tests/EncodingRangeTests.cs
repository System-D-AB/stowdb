using Stow.Layout;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class EncodingRangeTests
{
    [Fact]
    public void Successor_increments_the_last_non_ff_and_drops_the_tail()
    {
        KeySuccessor.Prefix([0x01, 0x02]).Should().Equal(0x01, 0x03);
        KeySuccessor.Prefix([0x01, 0xFF]).Should().Equal(0x02);
        KeySuccessor.Prefix([0xFF, 0xFF]).Should().BeNull();
    }

    [Fact]
    public void Prefix_range_is_half_open_to_the_successor()
    {
        var range = ScanRange.Prefix([0x01, 0x02]);
        range.Lower.Should().Equal(0x01, 0x02);
        range.Upper.Should().Equal(0x01, 0x03);
    }

    [Fact]
    public void All_ff_prefix_is_unbounded_above()
    {
        var range = ScanRange.Prefix([0xFF, 0xFF]);
        range.Lower.Should().Equal(0xFF, 0xFF);
        range.Upper.Should().BeNull();
    }

    [Fact]
    public void Greater_than_excludes_the_boundary_key_that_greater_or_equal_includes()
    {
        var key = new byte[] { 0x01, 0x02 };
        var gte = ScanRange.Range(Bound.InclusiveOf(key), Bound.Unbounded);
        var gt = ScanRange.Range(Bound.ExclusiveOf(key), Bound.Unbounded);
        gte.Lower.Should().Equal(key);
        gt.Lower.Should().Equal(0x01, 0x02, 0x00);
        OrderPreservingEncoder.CompareUnsigned(gte.Lower, gt.Lower).Should().BeNegative();
        Contains(gte, key).Should().BeTrue();
        Contains(gt, key).Should().BeFalse();
    }

    [Fact]
    public void Less_than_and_less_or_equal_differ_by_the_same_key()
    {
        var key = new byte[] { 0x01, 0x02 };
        var lt = ScanRange.Range(Bound.Unbounded, Bound.ExclusiveOf(key));
        var lte = ScanRange.Range(Bound.Unbounded, Bound.InclusiveOf(key));
        lt.Upper.Should().Equal(key);
        lte.Upper.Should().Equal(0x01, 0x02, 0x00);
        Contains(lt, key).Should().BeFalse();
        Contains(lte, key).Should().BeTrue();
    }

    private static bool Contains(KeyRange range, byte[] key)
    {
        if (range.Lower != null && OrderPreservingEncoder.CompareUnsigned(key, range.Lower) < 0)
        {
            return false;
        }

        if (range.Upper != null && OrderPreservingEncoder.CompareUnsigned(key, range.Upper) >= 0)
        {
            return false;
        }

        return true;
    }
}

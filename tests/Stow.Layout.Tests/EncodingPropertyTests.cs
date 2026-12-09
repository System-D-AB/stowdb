using System;
using System.Collections.Generic;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class EncodingPropertyTests
{
    [Fact]
    public void Long_order_matches_byte_order() =>
        Holds<long>(new(FieldType.Long), static v => new TypedValue.LongValue(v), Comparer<long>.Default, Samples(
            long.MinValue, -1L, 0L, 1L, long.MaxValue, -5L));

    [Fact]
    public void Int_order_matches_byte_order() =>
        Holds<int>(new(FieldType.Int), static v => new TypedValue.IntValue(v), Comparer<int>.Default, Samples(
            int.MinValue, -1, 0, 1, int.MaxValue));

    [Fact]
    public void Double_order_matches_byte_order() =>
        Holds<double>(new(FieldType.Double), static v => new TypedValue.DoubleValue(v), Comparer<double>.Default, Samples(
            double.NegativeInfinity, -1e300, -1d, -0.0, 0.0, double.Epsilon, 1d, 1e300, double.PositiveInfinity));

    [Fact]
    public void Decimal_order_matches_byte_order() =>
        Holds<decimal>(new(FieldType.Decimal), static v => new TypedValue.DecimalValue(v), Comparer<decimal>.Default, Samples(
            decimal.MinValue, -1.5m, -1.50m, 0m, 1.0m, 1.00m, 2m, decimal.MaxValue));

    [Fact]
    public void String_order_is_binary() =>
        Holds<string>(new(FieldType.String), static v => new TypedValue.StringValue(v), StringComparer.Ordinal, Samples(
            "", "a", "aa", "b", "B", "ab", "a\0b"));

    [Fact]
    public void DateTime_order_is_utc_ticks()
    {
        var values = new[]
        {
            DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2020, 1, 1, 0, 0, 1, DateTimeKind.Utc),
            DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
        };
        Holds<DateTime>(new(FieldType.DateTime), static v => new TypedValue.DateTimeValue(v), Comparer<DateTime>.Default, values);
    }

    [Fact]
    public void Uuid_v7_preserves_timestamp_order()
    {
        var earlier = Version7(1);
        var later = Version7(2);
        var left = Encode(new(FieldType.Guid), new TypedValue.GuidValue(earlier));
        var right = Encode(new(FieldType.Guid), new TypedValue.GuidValue(later));
        OrderPreservingEncoder.CompareUnsigned(left, right).Should().BeNegative();
        earlier.ToByteArray().Should().NotEqual(left.AsSpan(1).ToArray(), "the mixed-endian Guid layout is not the key order");
    }

    private static void Holds<T>(FieldSpec field, Func<T, TypedValue> wrap, IComparer<T> logical, T[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = 0; j < values.Length; j++)
            {
                var cmp = logical.Compare(values[i], values[j]);
                var bytes = OrderPreservingEncoder.CompareUnsigned(
                    Encode(field, wrap(values[i])),
                    Encode(field, wrap(values[j])));
                Math.Sign(cmp).Should().Be(Math.Sign(bytes), $"{values[i]} vs {values[j]}");
            }
        }
    }

    private static T[] Samples<T>(params T[] values) => values;

    private static byte[] Encode(FieldSpec field, TypedValue value) =>
        OrderPreservingEncoder.Encode([field], [value]);

    private static Guid Version7(long unixMs)
    {
        Span<byte> bytes = stackalloc byte[16];
        bytes[0] = (byte)(unixMs >> 40);
        bytes[1] = (byte)(unixMs >> 32);
        bytes[2] = (byte)(unixMs >> 24);
        bytes[3] = (byte)(unixMs >> 16);
        bytes[4] = (byte)(unixMs >> 8);
        bytes[5] = (byte)unixMs;
        bytes[6] = 0x70;
        return new Guid(bytes, bigEndian: true);
    }
}

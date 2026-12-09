using System;
using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class EncodingRoundTripTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bool_round_trips(bool value) =>
        RoundTrip(new(FieldType.Bool), new TypedValue.BoolValue(value));

    [Fact]
    public void Integers_round_trip_at_the_edges()
    {
        RoundTrip(new(FieldType.Int), new TypedValue.IntValue(int.MinValue));
        RoundTrip(new(FieldType.Int), new TypedValue.IntValue(int.MaxValue));
        RoundTrip(new(FieldType.Long), new TypedValue.LongValue(long.MinValue));
        RoundTrip(new(FieldType.Long), new TypedValue.LongValue(-5));
        RoundTrip(new(FieldType.Long), new TypedValue.LongValue(long.MaxValue));
    }

    [Fact]
    public void Double_round_trips_except_negative_zero()
    {
        RoundTrip(new(FieldType.Double), new TypedValue.DoubleValue(-1.5));
        RoundTrip(new(FieldType.Double), new TypedValue.DoubleValue(2.5));
        RoundTrip(new(FieldType.Double), new TypedValue.DoubleValue(double.PositiveInfinity));
        RoundTrip(new(FieldType.Double), new TypedValue.DoubleValue(double.NegativeInfinity));
        var decoded = Decode(new(FieldType.Double), new TypedValue.DoubleValue(-0.0));
        decoded.Should().BeOfType<TypedValue.DoubleValue>().Which.Value.Should().Be(0d);
        BitConverter.DoubleToInt64Bits(((TypedValue.DoubleValue)decoded).Value).Should().Be(BitConverter.DoubleToInt64Bits(0d));
    }

    [Fact]
    public void NaN_is_refused_at_write_time()
    {
        var act = () => OrderPreservingEncoder.Encode([new FieldSpec(FieldType.Double)], [new TypedValue.DoubleValue(double.NaN)]);
        act.Should().Throw<NotEncodableException>().WithMessage("*NaN*");
    }

    [Fact]
    public void Decimal_one_and_one_point_zero_share_a_key()
    {
        var a = OrderPreservingEncoder.Encode([new FieldSpec(FieldType.Decimal)], [new TypedValue.DecimalValue(1.0m)]);
        var b = OrderPreservingEncoder.Encode([new FieldSpec(FieldType.Decimal)], [new TypedValue.DecimalValue(1.00m)]);
        a.Should().Equal(b);
        Decode(new(FieldType.Decimal), new TypedValue.DecimalValue(-12.3400m))
            .Should().Be(new TypedValue.DecimalValue(-12.34m));
    }

    [Fact]
    public void Strings_round_trip_including_embedded_null_and_empty()
    {
        RoundTrip(new(FieldType.String), new TypedValue.StringValue(""));
        RoundTrip(new(FieldType.String), new TypedValue.StringValue("ab"));
        RoundTrip(new(FieldType.String), new TypedValue.StringValue("a\0bc"));
    }

    [Fact]
    public void Guid_and_utc_datetime_round_trip()
    {
        RoundTrip(new(FieldType.Guid), new TypedValue.GuidValue(Guid.CreateVersion7()));
        RoundTrip(new(FieldType.DateTime), new TypedValue.DateTimeValue(new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Absent_and_explicit_null_sort_before_a_value_and_round_trip()
    {
        var field = new FieldSpec(FieldType.Long);
        var absent = Encode(field, TypedValue.Absent);
        var nothing = Encode(field, TypedValue.Null);
        var present = Encode(field, new TypedValue.LongValue(0));
        OrderPreservingEncoder.CompareUnsigned(absent, nothing).Should().BeNegative();
        OrderPreservingEncoder.CompareUnsigned(nothing, present).Should().BeNegative();
        Decode(field, TypedValue.Absent).Should().Be(TypedValue.Absent);
        Decode(field, TypedValue.Null).Should().Be(TypedValue.Null);
    }

    [Fact]
    public void Mixed_direction_orders_each_component()
    {
        FieldSpec[] fields = [new(FieldType.Long, SortDirection.Ascending), new(FieldType.String, SortDirection.Descending)];
        var lowSecond = OrderPreservingEncoder.Encode(fields, [new TypedValue.LongValue(1), new TypedValue.StringValue("b")]);
        var highSecond = OrderPreservingEncoder.Encode(fields, [new TypedValue.LongValue(1), new TypedValue.StringValue("a")]);
        var laterFirst = OrderPreservingEncoder.Encode(fields, [new TypedValue.LongValue(2), new TypedValue.StringValue("a")]);
        OrderPreservingEncoder.CompareUnsigned(lowSecond, highSecond).Should().BeNegative("b DESC sorts before a");
        OrderPreservingEncoder.CompareUnsigned(highSecond, laterFirst).Should().BeNegative();
        OrderPreservingEncoder.Decode(lowSecond, fields).Should().Equal(
            new TypedValue.LongValue(1), new TypedValue.StringValue("b"));
    }

    [Fact]
    public void Fold_invariant_folds_before_encoding_and_refuses_past_the_wire_cap()
    {
        var field = new FieldSpec(FieldType.String, FoldInvariant: true);
        var folded = Encode(field, new TypedValue.StringValue("AbC"));
        var direct = Encode(new(FieldType.String), new TypedValue.StringValue("abc"));
        folded.Should().Equal(direct);
        Decode(field, new TypedValue.StringValue("AbC")).Should().Be(new TypedValue.StringValue("abc"));

        var act = () => Encode(field, new TypedValue.StringValue(new string('A', TextCollation.IgnoreCaseSlotMaxBytes + 1)));
        act.Should().Throw<NotEncodableException>().WithMessage("*255*");
    }

    private static void RoundTrip(FieldSpec field, TypedValue value) =>
        Decode(field, value).Should().Be(value);

    private static TypedValue Decode(FieldSpec field, TypedValue value)
    {
        var key = Encode(field, value);
        return OrderPreservingEncoder.Decode(key, [field])[0];
    }

    private static byte[] Encode(FieldSpec field, TypedValue value) =>
        OrderPreservingEncoder.Encode([field], [value]);
}

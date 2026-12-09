using System;
using System.Buffers.Binary;
using System.Numerics;

namespace Stow.Layout.Encoding;

/// <summary>
/// Byte order is logical order. <c>-0.0</c> is normalised to <c>0.0</c> here, at
/// encode time, so <c>decode(encode(-0.0))</c> is <c>0.0</c>. A comparator cannot
/// repair a key that is already written.
/// </summary>
public static class OrderPreservingEncoder
{
    private const byte AbsentMarker = 0x00;
    private const byte NullMarker = 0x01;
    private const byte PresentMarker = 0x02;
    private const byte Escape = 0x00;
    private const byte EscapedNull = 0xFF;
    private const byte Terminator = 0x01;
    private const int DecimalMagnitudeBytes = 24;
    private const int DecimalScale = 28;

    public static byte[] Encode(ReadOnlySpan<FieldSpec> fields, ReadOnlySpan<TypedValue> values)
    {
        if (fields.Length != values.Length)
        {
            throw new ArgumentException("Each field needs one value.");
        }

        var estimate = 16;
        for (var i = 0; i < values.Length; i++)
        {
            estimate += Estimate(fields[i], values[i]);
        }

        var buffer = new byte[estimate];
        var writer = new KeyWriter(buffer);
        for (var i = 0; i < fields.Length; i++)
        {
            WriteField(ref writer, fields[i], values[i]);
        }

        return buffer[..writer.Position];
    }

    public static TypedValue[] Decode(ReadOnlySpan<byte> key, ReadOnlySpan<FieldSpec> fields)
    {
        var reader = new KeyReader(key);
        var values = new TypedValue[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            values[i] = ReadField(ref reader, fields[i]);
        }

        if (!reader.Exhausted)
        {
            throw new NotEncodableException("Key has bytes past the last field.");
        }

        return values;
    }

    public static int CompareUnsigned(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        var n = Math.Min(left.Length, right.Length);
        for (var i = 0; i < n; i++)
        {
            var cmp = left[i].CompareTo(right[i]);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    private static int Estimate(FieldSpec field, TypedValue value)
    {
        if (value is TypedValue.StringValue text)
        {
            var folded = field.FoldInvariant ? TextCollation.Fold(text.Value) : text.Value;
            return global::System.Text.Encoding.UTF8.GetByteCount(folded) * 2 + 4;
        }

        return 40;
    }

    private static void WriteField(ref KeyWriter writer, FieldSpec field, TypedValue value)
    {
        var start = writer.Position;
        var descending = field.Direction == SortDirection.Descending;
        if (value is TypedValue.AbsentValue)
        {
            writer.WriteByte(AbsentMarker);
        }
        else if (value is TypedValue.NullValue)
        {
            writer.WriteByte(NullMarker);
        }
        else if (value is TypedValue.EmptyValue)
        {
            // V54: a declared array is never null, so its Null marker position means [] (algebra § 2).
            if (!field.IsArray)
            {
                throw new NotEncodableException($"An empty array marker cannot be encoded in scalar field '{field.Path}'.");
            }

            writer.WriteByte(NullMarker);
        }
        else
        {
            writer.WriteByte(PresentMarker);
            WritePayload(ref writer, field, value);
        }

        if (descending)
        {
            writer.ComplementFrom(start);
        }
    }

    private static void WritePayload(ref KeyWriter writer, FieldSpec field, TypedValue value)
    {
        switch (field.Type)
        {
            case FieldType.Bool when value is TypedValue.BoolValue b:
                writer.WriteByte(b.Value ? (byte)1 : (byte)0);
                return;
            case FieldType.Int when value is TypedValue.IntValue i:
                WriteSignFlipped(ref writer, (uint)i.Value ^ 0x80000000);
                return;
            case FieldType.Long when value is TypedValue.LongValue l:
                WriteSignFlipped(ref writer, (ulong)l.Value ^ 0x8000000000000000UL);
                return;
            case FieldType.Double when value is TypedValue.DoubleValue d:
                WriteDouble(ref writer, d.Value);
                return;
            case FieldType.Decimal when value is TypedValue.DecimalValue m:
                WriteDecimal(ref writer, m.Value);
                return;
            case FieldType.String when value is TypedValue.StringValue s:
                WriteString(ref writer, field.FoldInvariant ? TextCollation.Fold(s.Value) : s.Value);
                return;
            case FieldType.Guid when value is TypedValue.GuidValue g:
                WriteGuid(ref writer, g.Value);
                return;
            case FieldType.DateTime when value is TypedValue.DateTimeValue t:
                WriteSignFlipped(ref writer, (ulong)UtcTicks(t.Value) ^ 0x8000000000000000UL);
                return;
            default:
                throw new NotEncodableException($"Value does not match field type {field.Type}.");
        }
    }

    private static TypedValue ReadField(ref KeyReader reader, FieldSpec field)
    {
        var descending = field.Direction == SortDirection.Descending;
        var marker = reader.ReadByte(descending);
        if (marker == AbsentMarker)
        {
            return TypedValue.Absent;
        }

        if (marker == NullMarker)
        {
            return field.IsArray ? TypedValue.Empty : TypedValue.Null;
        }

        if (marker != PresentMarker)
        {
            throw new NotEncodableException($"Unknown null marker {marker}.");
        }

        return field.Type switch
        {
            FieldType.Bool => new TypedValue.BoolValue(reader.ReadByte(descending) != 0),
            FieldType.Int => new TypedValue.IntValue(ReadInt(ref reader, descending)),
            FieldType.Long => new TypedValue.LongValue(ReadLong(ref reader, descending)),
            FieldType.Double => new TypedValue.DoubleValue(ReadDouble(ref reader, descending)),
            FieldType.Decimal => new TypedValue.DecimalValue(ReadDecimal(ref reader, descending)),
            FieldType.String => new TypedValue.StringValue(ReadString(ref reader, descending)),
            FieldType.Guid => new TypedValue.GuidValue(ReadGuid(ref reader, descending)),
            FieldType.DateTime => new TypedValue.DateTimeValue(new DateTime(ReadLong(ref reader, descending), DateTimeKind.Utc)),
            _ => throw new NotEncodableException($"Unknown field type {field.Type}."),
        };
    }

    private static void WriteSignFlipped(ref KeyWriter writer, uint bits)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, bits);
        writer.Write(buf);
    }

    private static void WriteSignFlipped(ref KeyWriter writer, ulong bits)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buf, bits);
        writer.Write(buf);
    }

    private static int ReadInt(ref KeyReader reader, bool descending)
    {
        Span<byte> buf = stackalloc byte[4];
        for (var i = 0; i < 4; i++)
        {
            buf[i] = reader.ReadByte(descending);
        }

        return (int)(BinaryPrimitives.ReadUInt32BigEndian(buf) ^ 0x80000000);
    }

    private static long ReadLong(ref KeyReader reader, bool descending)
    {
        Span<byte> buf = stackalloc byte[8];
        for (var i = 0; i < 8; i++)
        {
            buf[i] = reader.ReadByte(descending);
        }

        return (long)(BinaryPrimitives.ReadUInt64BigEndian(buf) ^ 0x8000000000000000UL);
    }

    private static void WriteDouble(ref KeyWriter writer, double value)
    {
        if (double.IsNaN(value))
        {
            throw new NotEncodableException("NaN cannot be indexed; refused at write time.");
        }

        // -0.0 compares equal to 0.0 and must occupy the same key. Normalise before the bits are stored.
        if (value == 0d)
        {
            value = 0d;
        }

        var bits = (ulong)BitConverter.DoubleToInt64Bits(value);
        if ((bits & 0x8000000000000000UL) != 0)
        {
            bits = ~bits;
        }
        else
        {
            bits ^= 0x8000000000000000UL;
        }

        WriteSignFlipped(ref writer, bits);
    }

    private static double ReadDouble(ref KeyReader reader, bool descending)
    {
        Span<byte> buf = stackalloc byte[8];
        for (var i = 0; i < 8; i++)
        {
            buf[i] = reader.ReadByte(descending);
        }

        var bits = BinaryPrimitives.ReadUInt64BigEndian(buf);
        if ((bits & 0x8000000000000000UL) != 0)
        {
            bits ^= 0x8000000000000000UL;
        }
        else
        {
            bits = ~bits;
        }

        return BitConverter.Int64BitsToDouble((long)bits);
    }

    private static void WriteDecimal(ref KeyWriter writer, decimal value)
    {
        Span<byte> buf = stackalloc byte[1 + DecimalMagnitudeBytes];
        if (value == 0m)
        {
            buf[0] = 0x01;
            writer.Write(buf);
            return;
        }

        var bits = decimal.GetBits(value);
        var negative = (bits[3] & int.MinValue) != 0;
        var scale = (bits[3] >> 16) & 0x7F;
        var coefficient = new BigInteger(new byte[]
        {
            (byte)bits[0], (byte)(bits[0] >> 8), (byte)(bits[0] >> 16), (byte)(bits[0] >> 24),
            (byte)bits[1], (byte)(bits[1] >> 8), (byte)(bits[1] >> 16), (byte)(bits[1] >> 24),
            (byte)bits[2], (byte)(bits[2] >> 8), (byte)(bits[2] >> 16), (byte)(bits[2] >> 24),
            0,
        });
        var scaled = coefficient * BigInteger.Pow(10, DecimalScale - scale);
        var magnitude = scaled.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (magnitude.Length > DecimalMagnitudeBytes)
        {
            throw new NotEncodableException("Decimal does not fit the order-preserving width.");
        }

        buf[0] = negative ? (byte)0x00 : (byte)0x02;
        magnitude.CopyTo(buf[(1 + DecimalMagnitudeBytes - magnitude.Length)..]);
        if (negative)
        {
            for (var i = 1; i < buf.Length; i++)
            {
                buf[i] = (byte)~buf[i];
            }
        }

        writer.Write(buf);
    }

    private static decimal ReadDecimal(ref KeyReader reader, bool descending)
    {
        Span<byte> buf = stackalloc byte[1 + DecimalMagnitudeBytes];
        for (var i = 0; i < buf.Length; i++)
        {
            buf[i] = reader.ReadByte(descending);
        }

        if (buf[0] == 0x01)
        {
            return 0m;
        }

        var negative = buf[0] == 0x00;
        if (negative)
        {
            for (var i = 1; i < buf.Length; i++)
            {
                buf[i] = (byte)~buf[i];
            }
        }

        var scaled = new BigInteger(buf[1..], isUnsigned: true, isBigEndian: true);
        var scale = DecimalScale;
        while (scale > 0 && scaled % 10 == 0)
        {
            scaled /= 10;
            scale--;
        }

        var little = scaled.ToByteArray(isUnsigned: true, isBigEndian: false);
        Span<byte> wide = stackalloc byte[12];
        little.CopyTo(wide);
        var lo = BinaryPrimitives.ReadInt32LittleEndian(wide);
        var mid = BinaryPrimitives.ReadInt32LittleEndian(wide[4..]);
        var hi = BinaryPrimitives.ReadInt32LittleEndian(wide[8..]);
        return new decimal(lo, mid, hi, negative, (byte)scale);
    }

    private static void WriteString(ref KeyWriter writer, string value)
    {
        var utf8 = global::System.Text.Encoding.UTF8.GetBytes(value);

        // 207 A3: the cap applies to EVERY string, not only folded ones. The published
        // ignoreCaseSlotMaxBytes is one bound for every indexed string; capping only the
        // folded ones would index a >255-byte binary value that the published rule refuses.
        if (utf8.Length > TextCollation.IgnoreCaseSlotMaxBytes)
        {
            throw new NotEncodableException(
                $"String is {utf8.Length} bytes; the slot cap is {TextCollation.IgnoreCaseSlotMaxBytes} (published as ignoreCaseSlotMaxBytes). Crystal must not lower that cap, and does not raise it either: 207 A3.");
        }


        foreach (var b in utf8)
        {
            if (b == Escape)
            {
                writer.WriteByte(Escape);
                writer.WriteByte(EscapedNull);
            }
            else
            {
                writer.WriteByte(b);
            }
        }

        writer.WriteByte(Escape);
        writer.WriteByte(Terminator);
    }

    private static string ReadString(ref KeyReader reader, bool descending)
    {
        Span<byte> raw = stackalloc byte[256];
        var buf = raw;
        var n = 0;
        while (true)
        {
            var b = reader.ReadByte(descending);
            if (b == Escape)
            {
                var next = reader.ReadByte(descending);
                if (next == Terminator)
                {
                    break;
                }

                if (next != EscapedNull)
                {
                    throw new NotEncodableException("Broken string escape.");
                }

                b = Escape;
            }

            if (n == buf.Length)
            {
                var grown = new byte[buf.Length * 2];
                buf[..n].CopyTo(grown);
                buf = grown;
            }

            buf[n++] = b;
        }

        return global::System.Text.Encoding.UTF8.GetString(buf[..n]);
    }

    private static void WriteGuid(ref KeyWriter writer, Guid value)
    {
        Span<byte> buf = stackalloc byte[16];
        if (!value.TryWriteBytes(buf, bigEndian: true, out _))
        {
            throw new NotEncodableException("Guid did not encode.");
        }

        writer.Write(buf);
    }

    private static Guid ReadGuid(ref KeyReader reader, bool descending)
    {
        Span<byte> buf = stackalloc byte[16];
        for (var i = 0; i < 16; i++)
        {
            buf[i] = reader.ReadByte(descending);
        }

        return new Guid(buf, bigEndian: true);
    }

    private static long UtcTicks(DateTime value) =>
        value.Kind == DateTimeKind.Local ? value.ToUniversalTime().Ticks : value.Ticks;
}

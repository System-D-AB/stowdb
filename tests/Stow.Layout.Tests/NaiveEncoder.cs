using System;
using Stow.Layout.Encoding;

namespace Stow.Layout.Tests;

/// <summary>
/// The encoder v2 shipped before it had this suite: big-endian integers with the
/// sign bit left alone, doubles left as raw IEEE bits, strings concatenated.
/// It stays here so the trap tests can still be shown to notice those bugs.
/// </summary>
internal static class NaiveEncoder
{
    internal static byte[] Long(long value)
    {
        var buf = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(buf, value);
        return buf;
    }

    internal static byte[] Double(double value)
    {
        var buf = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(buf, global::System.BitConverter.DoubleToInt64Bits(value));
        return buf;
    }

    internal static byte[] Strings(string left, string right) =>
        global::System.Text.Encoding.UTF8.GetBytes(left + right);
}

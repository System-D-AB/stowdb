using System;
using System.Text;

namespace Stow.Tests.Shared;

/// <summary>
/// Readable test keys as document ids. Every StowDB id is a UUIDv7 (spec 010), but a test reads better with "a", "d1" or
/// "order-7". <see cref="Of"/> turns a key into a valid UUIDv7 <b>reversibly and in the same order</b>: the key's UTF-8
/// bytes, at most 15, fill the UUID's 122 free bits from the most significant end, around the version and variant bits.
/// Keys compare ordinally exactly as their ids do, so a test that expects "a" before "b" under id order still holds, and
/// <see cref="KeyOf"/> reads the key back for assertions.
/// </summary>
public static class TestIds
{
    private const int MaxKeyBytes = 15;

    public static string Of(string key)
    {
        var bytes = Encoding.UTF8.GetBytes(key);
        if (bytes.Length > MaxKeyBytes)
        {
            throw new ArgumentException($"Test key '{key}' is longer than {MaxKeyBytes} UTF-8 bytes.", nameof(key));
        }

        Span<byte> uuid = stackalloc byte[16];
        var bit = 0;
        for (var position = 0; position < 128; position++)
        {
            if (IsFixed(position))
            {
                continue;
            }

            var set = bit < bytes.Length * 8 && ((bytes[bit / 8] >> (7 - bit % 8)) & 1) == 1;
            bit++;
            if (set)
            {
                uuid[position / 8] |= (byte)(0x80 >> (position % 8));
            }
        }

        uuid[6] |= 0x70;   // version 7
        uuid[8] |= 0x80;   // RFC 9562 variant
        return new Guid(uuid, bigEndian: true).ToString("N");
    }

    public static string KeyOf(string id)
    {
        Span<byte> uuid = stackalloc byte[16];
        Guid.Parse(id).TryWriteBytes(uuid, bigEndian: true, out _);
        Span<byte> key = stackalloc byte[MaxKeyBytes + 1];
        var bit = 0;
        for (var position = 0; position < 128 && bit < key.Length * 8; position++)
        {
            if (IsFixed(position))
            {
                continue;
            }

            if ((uuid[position / 8] & (0x80 >> (position % 8))) != 0)
            {
                key[bit / 8] |= (byte)(0x80 >> (bit % 8));
            }

            bit++;
        }

        var length = MaxKeyBytes;
        while (length > 0 && key[length - 1] == 0)
        {
            length--;
        }

        return Encoding.UTF8.GetString(key[..length]);
    }

    /// <summary>The four version bits and the two variant bits.</summary>
    private static bool IsFixed(int position) => position is >= 48 and < 52 or 64 or 65;
}

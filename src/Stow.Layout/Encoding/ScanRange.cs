using System;

namespace Stow.Layout.Encoding;

/// <summary>
/// Prefix successor: increment the last byte that is not <c>0xFF</c> and drop the
/// <c>0xFF</c> tail. An all-<c>0xFF</c> input has no successor.
/// </summary>
public static class KeySuccessor
{
    public static byte[]? Prefix(ReadOnlySpan<byte> key)
    {
        if (key.Length == 0)
        {
            return null;
        }

        var buf = key.ToArray();
        for (var i = buf.Length - 1; i >= 0; i--)
        {
            if (buf[i] != 0xFF)
            {
                buf[i]++;
                return buf[..(i + 1)];
            }
        }

        return null;
    }
}

/// <summary>
/// Builds the half-open <see cref="KeyRange"/> the store scans.
/// <c>gt</c> and <c>gte</c> differ by the boundary key.
/// </summary>
public static class ScanRange
{
    public static KeyRange Point(ReadOnlySpan<byte> key)
    {
        var exact = key.ToArray();
        var upper = new byte[exact.Length + 1];
        exact.CopyTo(upper, 0);
        return new KeyRange(exact, upper);
    }

    public static KeyRange Prefix(ReadOnlySpan<byte> prefix) =>
        new(prefix.ToArray(), KeySuccessor.Prefix(prefix));

    public static KeyRange Range(Bound lower, Bound upper) =>
        new(LowerBytes(lower), UpperBytes(upper));

    private static byte[]? LowerBytes(Bound bound) => bound.Kind switch
    {
        BoundKind.Unbounded => null,
        BoundKind.Inclusive => bound.Key,
        BoundKind.Exclusive => StrictNext(Required(bound)),
        _ => throw new ArgumentOutOfRangeException(nameof(bound)),
    };

    private static byte[]? UpperBytes(Bound bound) => bound.Kind switch
    {
        BoundKind.Unbounded => null,
        BoundKind.Exclusive => bound.Key,
        BoundKind.Inclusive => StrictNext(Required(bound)),
        _ => throw new ArgumentOutOfRangeException(nameof(bound)),
    };

    private static byte[] Required(Bound bound) =>
        bound.Key ?? throw new ArgumentException("A bounded side needs a key.");

    /// <summary>The least key strictly greater than <paramref name="key"/>: the key with <c>0x00</c> appended.</summary>
    private static byte[] StrictNext(byte[] key)
    {
        var next = new byte[key.Length + 1];
        key.CopyTo(next, 0);
        return next;
    }
}

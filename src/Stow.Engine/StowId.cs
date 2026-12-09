using System;

namespace Stow.Engine;

/// <summary>
/// A document id: always a UUIDv7 (spec 010 R1.1). Shown as 32 lowercase hexadecimal characters (D27.1). The protocol layer
/// parses and checks the text (DocumentId); this type only carries a valid id. The client has its own copy, held to the
/// protocol by ClientTypeAgreementTests (spec 008, R6).
/// </summary>
public readonly struct StowId : IEquatable<StowId>, IComparable<StowId>
{
    private readonly Guid _value;

    private StowId(Guid value) => _value = value;

    public static StowId New() => new(Guid.CreateVersion7());

    /// <exception cref="ArgumentException">The Guid is not a UUIDv7.</exception>
    public static StowId From(Guid value) =>
        IsUuidV7(value) ? new StowId(value) : throw new ArgumentException($"'{value:N}' is not a UUIDv7.", nameof(value));

    /// <summary>True when <paramref name="value"/> is a version-7 UUID with the RFC 9562 variant.</summary>
    public static bool IsUuidV7(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        return bytes[6] >> 4 == 7 && (bytes[8] & 0xC0) == 0x80;
    }

    public bool IsEmpty => _value == Guid.Empty;

    public Guid AsGuid() => _value;

    public bool Equals(StowId other) => _value.Equals(other._value);
    public override bool Equals(object obj) => obj is StowId other && Equals(other);
    public override int GetHashCode() => _value.GetHashCode();

    public int CompareTo(StowId other) => _value.CompareTo(other._value);

    public override string ToString() => _value.ToString("N");

    public static bool operator ==(StowId left, StowId right) => left.Equals(right);
    public static bool operator !=(StowId left, StowId right) => !left.Equals(right);
}

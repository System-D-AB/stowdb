using System;
using System.Diagnostics.CodeAnalysis;

namespace Stow.Client;

// The client's own copy of a type that crosses the wire. Its counterpart is Stow.Engine.StowId on the server
// side; the two are held to STOW-PROTOCOL.md (Document ids on the wire) by ClientTypeAgreementTests (spec 008, R6).

/// <summary>
/// A document id: always a UUIDv7 (spec 010 R1.1, R2.6). Built from a <see cref="Guid"/> or parsed from any standard UUID
/// spelling; anything that is not a version-7 UUID is refused. Shown, and sent, as 32 lowercase hexadecimal characters.
/// </summary>
public readonly struct StowId : IEquatable<StowId>, IComparable<StowId>
{
    private readonly Guid _value;

    private StowId(Guid value) => _value = value;

    /// <summary>A new UUIDv7.</summary>
    public static StowId New() => new(Guid.CreateVersion7());

    /// <exception cref="ArgumentException">The Guid is not a UUIDv7.</exception>
    public static StowId From(Guid value) =>
        IsUuidV7(value)
            ? new StowId(value)
            : throw new ArgumentException(Refusal(value.ToString("N")), nameof(value));

    /// <exception cref="ArgumentException">The text is not a UUID, or not version 7.</exception>
    public static StowId Parse(string value) =>
        TryParse(value, out var id)
            ? id
            : throw new ArgumentException(Refusal(value), nameof(value));

    public static bool TryParse([NotNullWhen(true)] string? value, out StowId id)
    {
        if (value is not null && Guid.TryParse(value, out var guid) && IsUuidV7(guid))
        {
            id = new StowId(guid);
            return true;
        }

        id = default;
        return false;
    }

    /// <summary>True when <paramref name="value"/> is a version-7 UUID with the RFC 9562 variant.</summary>
    public static bool IsUuidV7(Guid value)
    {
        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        return bytes[6] >> 4 == 7 && (bytes[8] & 0xC0) == 0x80;
    }

    /// <summary>The empty id of <c>default(StowId)</c>: no document has it.</summary>
    public bool IsEmpty => _value == Guid.Empty;

    public Guid AsGuid() => _value;

    public bool Equals(StowId other) => _value.Equals(other._value);
    public override bool Equals(object? obj) => obj is StowId other && Equals(other);
    public override int GetHashCode() => _value.GetHashCode();

    /// <summary>Creation order for UUIDv7.</summary>
    public int CompareTo(StowId other) => _value.CompareTo(other._value);

    public override string ToString() => _value.ToString("N");

    public static bool operator ==(StowId left, StowId right) => left.Equals(right);
    public static bool operator !=(StowId left, StowId right) => !left.Equals(right);

    public static implicit operator StowId(Guid value) => From(value);
    public static implicit operator StowId(string value) => Parse(value);

    internal static string Refusal(string value) =>
        $"'{value}' is not a UUIDv7. A StowDB id is always a version-7 UUID: use Guid.CreateVersion7(), or leave the id empty to have one made.";
}

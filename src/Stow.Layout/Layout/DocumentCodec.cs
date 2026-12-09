using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Layout.Layout;

/// <summary>
/// The stored document value.
/// <list type="bullet">
/// <item><b>v3</b> (229 D2), written now: <c>[0x03][revision 8][seq 8][created 8][updated 8][storage 1][body?]</c>.
/// <c>created</c> and <c>updated</c> are UTC ticks, because a query result reports both.</item>
/// <item><b>v2</b> (218 R2): <c>[0x02][revision 8][seq 8][storage 1][body?]</c>. Read with unknown timestamps.</item>
/// <item><b>Legacy</b>: a first byte of <c>0x00</c> or <c>0x01</c>. Read as revision 1, seq 0, unknown timestamps.</item>
/// </list>
/// An unknown timestamp is <see cref="DateTime.MinValue"/>: stated as unknown, never invented.
/// </summary>
public static class DocumentCodec
{
    public const byte VersionedV2 = 0x02;
    public const byte Versioned = 0x03;
    public const int HeaderBytesV2 = 18;
    public const int HeaderBytes = 34;

    /// <summary>The storage byte of a body held in the document value.</summary>
    public const byte Inline = 0x00;

    /// <summary>The storage byte of a body held apart, under <see cref="LayoutKeys.Large"/>.</summary>
    public const byte Overflow = 0x01;

    /// <summary>Bodies above this many bytes are stored apart (StowDB's inline threshold, 235 R3.3).</summary>
    public const int InlineBodyMaxBytes = 4096;

    public readonly record struct StoredDocument(
        long Revision,
        long Sequence,
        bool Overflow,
        byte[] Body,
        DateTime CreatedUtc = default,
        DateTime UpdatedUtc = default);

    public static byte[] EncodeInline(long revision, long sequence, ReadOnlySpan<byte> body) =>
        EncodeInline(revision, sequence, DateTime.MinValue, DateTime.MinValue, body);

    public static byte[] EncodeInline(long revision, long sequence, DateTime createdUtc, DateTime updatedUtc, ReadOnlySpan<byte> body)
    {
        var buffer = new byte[HeaderBytes + body.Length];
        WriteHeader(buffer, revision, sequence, createdUtc, updatedUtc, Inline);
        body.CopyTo(buffer.AsSpan(HeaderBytes));
        return buffer;
    }

    public static byte[] EncodeStub(long revision, long sequence) =>
        EncodeStub(revision, sequence, DateTime.MinValue, DateTime.MinValue);

    public static byte[] EncodeStub(long revision, long sequence, DateTime createdUtc, DateTime updatedUtc)
    {
        var buffer = new byte[HeaderBytes];
        WriteHeader(buffer, revision, sequence, createdUtc, updatedUtc, Overflow);
        return buffer;
    }

    /// <summary>Patches the sequence into a value staged for commit. It sits at the same offset in v2 and v3.</summary>
    public static void WriteSequence(byte[] value, long sequence)
    {
        if (value.Length < HeaderBytesV2 || value[0] is not (Versioned or VersionedV2))
        {
            throw new InvalidOperationException("A sequence patch expects a versioned document value.");
        }

        BinaryPrimitives.WriteInt64BigEndian(value.AsSpan(9, 8), sequence);
    }

    public static StoredDocument Inspect(ReadOnlySpan<byte> stored)
    {
        if (stored.Length == 0)
        {
            throw new InvalidOperationException("A document value is empty.");
        }

        if (stored[0] == Inline)
        {
            return new StoredDocument(1, 0, false, stored[1..].ToArray(), DateTime.MinValue, DateTime.MinValue);
        }

        if (stored[0] == Overflow)
        {
            return new StoredDocument(1, 0, true, [], DateTime.MinValue, DateTime.MinValue);
        }

        var revision = stored.Length >= HeaderBytesV2 ? BinaryPrimitives.ReadInt64BigEndian(stored.Slice(1, 8)) : 0;
        var sequence = stored.Length >= HeaderBytesV2 ? BinaryPrimitives.ReadInt64BigEndian(stored.Slice(9, 8)) : 0;
        if (stored[0] == VersionedV2 && stored.Length >= HeaderBytesV2)
        {
            return Body(stored, revision, sequence, DateTime.MinValue, DateTime.MinValue, HeaderBytesV2);
        }

        if (stored[0] == Versioned && stored.Length >= HeaderBytes)
        {
            var created = new DateTime(BinaryPrimitives.ReadInt64BigEndian(stored.Slice(17, 8)), DateTimeKind.Utc);
            var updated = new DateTime(BinaryPrimitives.ReadInt64BigEndian(stored.Slice(25, 8)), DateTimeKind.Utc);
            return Body(stored, revision, sequence, created, updated, HeaderBytes);
        }

        throw new InvalidOperationException($"Document value starts with 0x{stored[0]:X2}, which is neither legacy nor versioned.");
    }

    /// <summary>
    /// The stored value with its body. <paramref name="large"/> is the store holding the stow_box's overflow
    /// bodies (on Crystal, the stow_box's own Crystal box); <paramref name="key"/> is the document key.
    /// </summary>
    public static async Task<StoredDocument> MaterializeAsync(
        byte[] stored,
        IOrderedStore large,
        byte[] key,
        CancellationToken cancellationToken)
    {
        var header = Inspect(stored);
        if (!header.Overflow)
        {
            return header;
        }

        var body = await large.GetAsync(LayoutKeys.LargeKey(key), cancellationToken).ConfigureAwait(false) ?? [];
        return header with { Body = body };
    }

    private static StoredDocument Body(
        ReadOnlySpan<byte> stored,
        long revision,
        long sequence,
        DateTime created,
        DateTime updated,
        int headerBytes)
    {
        var storage = stored[headerBytes - 1];
        if (storage == Inline)
        {
            return new StoredDocument(revision, sequence, false, stored[headerBytes..].ToArray(), created, updated);
        }

        if (storage == Overflow)
        {
            return new StoredDocument(revision, sequence, true, [], created, updated);
        }

        throw new InvalidOperationException($"Document storage byte is 0x{storage:X2}.");
    }

    private static void WriteHeader(byte[] buffer, long revision, long sequence, DateTime createdUtc, DateTime updatedUtc, byte storage)
    {
        buffer[0] = Versioned;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(1, 8), revision);
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(9, 8), sequence);
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(17, 8), Ticks(createdUtc));
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(25, 8), Ticks(updatedUtc));
        buffer[33] = storage;
    }

    private static long Ticks(DateTime value) =>
        value.Kind == DateTimeKind.Local ? value.ToUniversalTime().Ticks : value.Ticks;
}

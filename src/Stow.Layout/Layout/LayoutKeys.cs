using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Stow.Layout.Encoding;

namespace Stow.Layout.Layout;

/// <summary>
/// 207 R1.1 / R1.2 — the physical layout.
/// <para>
/// V42 has four relations. The layout has <b>two</b> physical prefixes, and that is
/// deliberate: an ordered key space needs no separate <c>S</c>, <c>N</c> or <c>A</c>.
/// </para>
/// <list type="bullet">
/// <item><c>D</c> survives as <see cref="Document"/>.</item>
/// <item><c>S</c> collapses: <b>the index entry is the projection</b>.</item>
/// <item><c>N</c> collapses: 205 encodes absent / null / present in one prefix byte, so
/// absent and explicit null stay separate ranges.</item>
/// <item><c>A</c> collapses into <see cref="Index"/>: an array entry and a scalar entry
/// are <b>byte-identical in shape</b>. Only the number a document contributes differs.</item>
/// </list>
/// <para>
/// On this layout <c>422 slot_pool_exhausted</c> has no cause: there are no preallocated
/// slots to run out of.
/// </para>
/// <para>
/// <b>Porting Model S as four key spaces is forbidden (R1.2).</b> v2's five key spaces do
/// not transfer either — they were shaped for hand-written traversal, and this layout has
/// to serve a planner.
/// </para>
/// </summary>
public static class LayoutKeys
{
    /// <summary>
    /// Documents: <c>[0x01][enc(id)]</c>, inside the stow_box's Crystal box (235 R3, V62). Crystal prefixes every key with
    /// the Crystal box id, so a key names no stow_box itself and a stow_box drop is a Crystal box drop.
    /// </summary>
    public const byte Document = 0x01;

    /// <summary>Index and array entries: <c>[0x02][index_id][enc(key…)][enc(id)]</c>, in the stow_box's Crystal box.</summary>
    public const byte Index = 0x02;

    /// <summary>
    /// Overflow bodies: <c>[0x03][enc(id)]</c>, beside the document whose body exceeded the inline threshold
    /// (235 R3.2). Tags <c>0x04</c>–<c>0xFF</c> are reserved.
    /// </summary>
    public const byte Large = 0x03;

    /// <summary>
    /// Ids are fixed-width big-endian so every space is a contiguous range and a drop is
    /// one range delete (207 A5). v2 measured 50 000 keys in ~1 ms, and the reclaim is
    /// compaction. Ids are catalog-internal and never published — V33.2's unstable
    /// <c>slot</c> is the precedent for why publishing one is a mistake.
    /// </summary>
    public const int IdBytes = 4;

    /// <summary>
    /// 207 A6. The key budget: chosen, and refused at write time rather than truncated. A
    /// truncated key is a wrong answer; a refused one is an error message.
    /// </summary>
    public const int MaxKeyBytes = 1024;

    /// <summary>
    /// The id is encoded as the <b>last field</b> of every key. That is what makes the
    /// whole key decodable with 205's decoder, keeps ordering correct (the encoding is
    /// prefix-free), and means the primary key never needs a length prefix.
    /// </summary>
    public static byte[] DocumentKey(FieldSpec idSpec, TypedValue id) =>
        Tagged(Document, OrderPreservingEncoder.Encode([idSpec], [id]));

    /// <summary>The overflow body's key for a document key: the same id under the <see cref="Large"/> tag.</summary>
    public static byte[] LargeKey(ReadOnlySpan<byte> documentKey)
    {
        if (documentKey.Length < 1 || documentKey[0] != Document)
        {
            throw new NotEncodableException("An overflow key is derived from a document key.");
        }

        var key = documentKey.ToArray();
        key[0] = Large;
        return key;
    }

    public static byte[] IndexKey(
        int indexId,
        IReadOnlyList<FieldSpec> keySpec,
        FieldSpec idSpec,
        IReadOnlyList<TypedValue> keyValues,
        TypedValue id)
    {
        if (keySpec.Count != keyValues.Count)
        {
            throw new ArgumentException("Each key field needs one value.", nameof(keyValues));
        }

        var fields = new FieldSpec[keySpec.Count + 1];
        var values = new TypedValue[keyValues.Count + 1];
        for (var i = 0; i < keySpec.Count; i++)
        {
            fields[i] = keySpec[i];
            values[i] = keyValues[i];
        }

        fields[^1] = idSpec;
        values[^1] = id;
        return Compose(Index, indexId, OrderPreservingEncoder.Encode(fields, values));
    }

    /// <summary>
    /// A unique entry omits the id. The value is the encoded id, so a duplicate is one key.
    /// Enforcement is still a Get under the value's stripe: Put overwrites and stays silent.
    /// </summary>
    public static byte[] UniqueIndexKey(
        int indexId,
        IReadOnlyList<FieldSpec> keySpec,
        IReadOnlyList<TypedValue> keyValues)
    {
        if (keySpec.Count != keyValues.Count)
        {
            throw new ArgumentException("Each key field needs one value.", nameof(keyValues));
        }

        return Compose(Index, indexId, OrderPreservingEncoder.Encode(AsArray(keySpec), AsArray(keyValues)));
    }

    public static IndexEntryKey ReadUniqueIndexKey(
        ReadOnlySpan<byte> key,
        IReadOnlyList<FieldSpec> keySpec,
        FieldSpec idSpec,
        ReadOnlySpan<byte> value)
    {
        var (space, id, payload) = Split(key);
        if (space != Index)
        {
            throw new NotEncodableException($"Key is in space 0x{space:X2}, not the index space.");
        }

        var keyValues = OrderPreservingEncoder.Decode(payload, AsArray(keySpec));
        var documentId = OrderPreservingEncoder.Decode(value, [idSpec])[0];
        return new IndexEntryKey(id, keyValues, documentId);
    }

    /// <summary>Every document of a stow_box: the <see cref="Document"/> tag of its Crystal box.</summary>
    public static KeyRange BoxRange() => new([Document], [Document + 1]);

    /// <summary>Every entry of one index. A drop is this range.</summary>
    public static KeyRange IndexRange(int indexId) => SpaceRange(Index, indexId);

    /// <summary>
    /// The entries whose leading key fields equal <paramref name="prefixValues"/> —
    /// σ as a seek. Half-open, so the successor is computed on the encoded prefix and
    /// never on the logical value.
    /// </summary>
    /// <summary>
    /// Half-open range over a payload that is already encoded, including a string
    /// prefix whose terminator has been removed. Spec 208's <c>prefix</c> operator.
    /// </summary>
    public static KeyRange IndexEncodedPrefix(int indexId, ReadOnlySpan<byte> encodedPayload)
    {
        var lower = Compose(Index, indexId, encodedPayload);
        var upper = KeySuccessor.Prefix(lower)
            ?? throw new NotEncodableException("Encoded prefix has no successor.");
        return new KeyRange(lower, upper);
    }

    public static KeyRange IndexPrefix(
        int indexId,
        IReadOnlyList<FieldSpec> prefixSpec,
        IReadOnlyList<TypedValue> prefixValues)
    {
        var encoded = OrderPreservingEncoder.Encode(
            AsArray(prefixSpec),
            AsArray(prefixValues));
        var lower = Compose(Index, indexId, encoded);
        var upper = KeySuccessor.Prefix(lower)
            ?? throw new NotEncodableException("Index prefix has no successor.");
        return new KeyRange(lower, upper);
    }

    /// <summary>
    /// Splits an index key back into its key values and the document id. Needed because
    /// an index entry that cannot be read back is not an access path — and because
    /// covering (207 R2.3) is decode.
    /// </summary>
    public static IndexEntryKey ReadIndexKey(
        ReadOnlySpan<byte> key,
        IReadOnlyList<FieldSpec> keySpec,
        FieldSpec idSpec)
    {
        var (space, id, payload) = Split(key);
        if (space != Index)
        {
            throw new NotEncodableException($"Key is in space 0x{space:X2}, not the index space.");
        }

        var fields = new FieldSpec[keySpec.Count + 1];
        for (var i = 0; i < keySpec.Count; i++)
        {
            fields[i] = keySpec[i];
        }

        fields[^1] = idSpec;
        var values = OrderPreservingEncoder.Decode(payload, fields);
        var keyValues = new TypedValue[keySpec.Count];
        Array.Copy(values, keyValues, keySpec.Count);
        return new IndexEntryKey(id, keyValues, values[^1]);
    }

    public static TypedValue ReadDocumentKey(ReadOnlySpan<byte> key, FieldSpec idSpec)
    {
        if (key.Length < 1 || key[0] != Document)
        {
            throw new NotEncodableException(
                key.Length < 1 ? "Key is empty." : $"Key is in space 0x{key[0]:X2}, not the document space.");
        }

        return OrderPreservingEncoder.Decode(key[1..].ToArray(), [idSpec])[0];
    }

    private static byte[] Tagged(byte space, ReadOnlySpan<byte> payload)
    {
        var key = new byte[1 + payload.Length];
        key[0] = space;
        payload.CopyTo(key.AsSpan(1));
        if (key.Length > MaxKeyBytes)
        {
            throw new NotEncodableException(
                $"Key is {key.Length} bytes; the layout budget is {MaxKeyBytes} (207 A6). Truncating would return wrong rows, so this is refused.");
        }

        return key;
    }

    private static byte[] Compose(byte space, int id, ReadOnlySpan<byte> payload)
    {
        var key = new byte[1 + IdBytes + payload.Length];
        key[0] = space;
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(1, IdBytes), checked((uint)id));
        payload.CopyTo(key.AsSpan(1 + IdBytes));
        if (key.Length > MaxKeyBytes)
        {
            throw new NotEncodableException(
                $"Key is {key.Length} bytes; the layout budget is {MaxKeyBytes} (207 A6). Truncating would return wrong rows, so this is refused.");
        }

        return key;
    }

    private static (byte Space, int Id, byte[] Payload) Split(ReadOnlySpan<byte> key)
    {
        if (key.Length < 1 + IdBytes)
        {
            throw new NotEncodableException("Key is shorter than its space prefix.");
        }

        var id = checked((int)BinaryPrimitives.ReadUInt32BigEndian(key.Slice(1, IdBytes)));
        return (key[0], id, key[(1 + IdBytes)..].ToArray());
    }

    private static KeyRange SpaceRange(byte space, int id)
    {
        var lower = new byte[1 + IdBytes];
        lower[0] = space;
        BinaryPrimitives.WriteUInt32BigEndian(lower.AsSpan(1, IdBytes), checked((uint)id));
        var upper = KeySuccessor.Prefix(lower)
            ?? throw new NotEncodableException("Space prefix has no successor.");
        return new KeyRange(lower, upper);
    }

    private static T[] AsArray<T>(IReadOnlyList<T> source)
    {
        var copy = new T[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            copy[i] = source[i];
        }

        return copy;
    }
}

/// <summary>An index key, read back: which index, the key values, and the document id.</summary>
public sealed record IndexEntryKey(int IndexId, TypedValue[] KeyValues, TypedValue Id);

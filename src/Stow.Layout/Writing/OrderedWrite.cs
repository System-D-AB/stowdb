using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Layout;

/// <summary>
/// One atomic apply. <b>A primitive, not a write path</b>: index maintenance, durability policy, backpressure and
/// CAS belong to the document writer.
/// <para>
/// 235 (V62): a mutation names the <b>Crystal box</b> it writes, by the Crystal box id SystemD.Crystal gave it. Keys are
/// relative to the Crystal box (the Crystal box prefix is Crystal's). The type holds no engine type, so this project stays engine-free.
/// </para>
/// </summary>
public sealed class OrderedWrite
{
    private readonly List<Mutation> _mutations = new();

    public IReadOnlyList<Mutation> Mutations => _mutations;

    public int Count => _mutations.Count;

    /// <summary>Total key and value bytes staged, so a loader can page on bytes (207 F1).</summary>
    public long Bytes { get; private set; }

    /// <summary>
    /// When set, the apply waits until the WAL is on disk, whatever the store's default durability. Catalogue changes
    /// and sequence reservations set it.
    /// </summary>
    public bool Sync { get; set; }

    public void Put(int box, byte[] key, byte[] value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        _mutations.Add(new Mutation(MutationKind.Put, box, Copy(key), Copy(value), null));
        Bytes += key.Length + value.Length;
    }

    public void Delete(int box, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _mutations.Add(new Mutation(MutationKind.Delete, box, Copy(key), null, null));
        Bytes += key.Length;
    }

    /// <summary>
    /// Half-open <c>[from, to)</c> inside one Crystal box. Dropping an index is one of these, which is why index ids are
    /// fixed-width prefixes; <b>the reclaim is compaction</b>.
    /// </summary>
    public void DeleteRange(int box, byte[] from, byte[] to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        _mutations.Add(new Mutation(MutationKind.DeleteRange, box, Copy(from), null, Copy(to)));
        Bytes += from.Length + to.Length;
    }

    public void Clear()
    {
        _mutations.Clear();
        Bytes = 0;
        Sync = false;
    }

    private static byte[] Copy(byte[] source)
    {
        var copy = new byte[source.Length];
        source.CopyTo(copy, 0);
        return copy;
    }

    public enum MutationKind
    {
        Put,
        Delete,
        DeleteRange,
    }

    public readonly record struct Mutation(
        MutationKind Kind,
        int Box,
        byte[] Key,
        byte[]? Value,
        byte[]? RangeEnd);
}

/// <summary>
/// The write seam. The loader and the catalogue depend on this rather than on the engine, so the layout stays
/// testable without a native store.
/// </summary>
public interface IOrderedWriter
{
    ValueTask ApplyAsync(OrderedWrite write, CancellationToken cancellationToken);
}

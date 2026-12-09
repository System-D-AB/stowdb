using System;
using System.Buffers.Binary;
using System.Threading;
using Stow.Layout.Catalog;
using SystemD.Crystal;
using Stow.Layout;

namespace Stow.Storage.Kernel;

/// <summary>
/// 235 R6.4 — the document sequence: unique for the life of the database, never an ordering (V37.4): a generator
/// that hands out numbers from a reserved block. Numbers come from memory. A block's end is committed <b>Strict</b> to <c>-meta-</c>
/// (<see cref="CatalogStore.SequenceKey"/>) before any number in it is handed out, so a crash can skip numbers but
/// never repeat one.
/// <para>
/// No lock is held across a document's commit: threads inside a reserved block never wait. Holding one across the
/// write serialised every WAL sync (StowDB measured 539 saves/s against 5 304 at 16 writers).
/// </para>
/// </summary>
public sealed class SequenceBlock
{
    /// <summary>How many numbers one reservation covers. A restart skips the unused rest of the block.</summary>
    public const long BlockSize = 1024;

    private readonly KernelDatabase _database;
    private readonly object _reservation = new();
    private long _next;
    private long _reserved;

    internal SequenceBlock(KernelDatabase database) => _database = database;

    /// <summary>The highest number reserved so far; every number handed out is at or below it.</summary>
    public long Reserved => Volatile.Read(ref _reserved);

    /// <summary>Reads the last reservation. Every number handed out before is at or below it, so the next is above.</summary>
    internal void Load()
    {
        using var snapshot = _database.Handle.Snapshot();
        var raw = snapshot.Get(_database.Meta, CatalogStore.SequenceKey);
        var reserved = raw is { Length: 8 } ? BinaryPrimitives.ReadInt64BigEndian(raw) : 0;
        Volatile.Write(ref _next, reserved);
        Volatile.Write(ref _reserved, reserved);
    }

    public long Next()
    {
        var next = Interlocked.Increment(ref _next);
        if (next <= Volatile.Read(ref _reserved))
        {
            return next;
        }

        lock (_reservation)
        {
            var reserved = _reserved;
            if (next > reserved)
            {
                reserved = next + BlockSize - 1;
                var value = new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(value, reserved);
                using var batch = _database.Handle.NewBatch();
                batch.Put(_database.Meta, CatalogStore.SequenceKey, value);
                batch.Commit(DurabilityMode.Strict);
                Volatile.Write(ref _reserved, reserved);
            }

            return next;
        }
    }
}

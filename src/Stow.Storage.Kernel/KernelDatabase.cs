using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SystemD.Crystal;
using CrystalHandle = SystemD.Crystal.CrystalDatabase;
using Stow.Layout;

namespace Stow.Storage.Kernel;

/// <summary>
/// 235 R3, R6, R7 (V62). One StowDB database on one SystemD.Crystal database. A stow_box is one Crystal box; StowDB's
/// catalogue is the Crystal box <c>-meta-</c>. This type turns StowDB's seams (<see cref="IOrderedWriter"/>,
/// <see cref="IOrderedStore"/>) into Crystal batches and snapshots, addressing Crystal boxes by the ids Crystal gave them.
/// <para>
/// <b>Every Crystal call is synchronous native work that completes inline</b> (the playbook (§ 6), async rule 3). The async
/// members stay async for composition and cancellation; nothing here wraps a call in <c>Task.Run</c>.
/// </para>
/// </summary>
public sealed class KernelDatabase : IOrderedWriter
{
    /// <summary>The Crystal box that holds StowDB's catalogue in every database (V62.6).</summary>
    public const string MetaBoxName = "-meta-";

    private IReadOnlyDictionary<int, Box> _boxes = new Dictionary<int, Box>();

    private KernelDatabase(CrystalHandle handle, Box meta)
    {
        Handle = handle;
        Meta = meta;
        Sequence = new SequenceBlock(this);
        Refresh();
    }

    /// <summary>The Crystal database this StowDB database is.</summary>
    public CrystalHandle Handle { get; }

    /// <summary>The Crystal box <c>-meta-</c>: StowDB's catalogue and the sequence reservation.</summary>
    public Box Meta { get; }

    /// <summary>The id of the Crystal box <c>-meta-</c>, as <see cref="OrderedWrite"/> addresses it.</summary>
    public int MetaId => checked((int)Meta.Id);

    /// <summary>The document sequence (235 R6.4).</summary>
    public SequenceBlock Sequence { get; }

    /// <summary>Crystal's per-key locks: a document writer's read-decide-write (235 R6.2).</summary>
    public KeyLocks Locks => Handle.KeyLocks;

    /// <summary>
    /// Opens StowDB's view of <paramref name="handle"/>, creating its Crystal box <c>-meta-</c> if it has none. Returns whether
    /// the Crystal box was created, so the caller writes a new catalogue into it.
    /// </summary>
    public static KernelDatabase Open(CrystalHandle handle, out bool created)
    {
        ArgumentNullException.ThrowIfNull(handle);
        var meta = handle.Boxes.Find(MetaBoxName);
        created = meta is null;
        var database = new KernelDatabase(handle, meta ?? handle.Boxes.Create(MetaBoxName));
        database.Sequence.Load();
        return database;
    }

    /// <summary>Re-reads the Crystal box handles from Crystal's catalogue, after a Crystal box is created, renamed or dropped.</summary>
    public void Refresh()
    {
        var boxes = new Dictionary<int, Box>();
        foreach (var info in Handle.Boxes.List())
        {
            boxes[checked((int)info.Id)] = info.Handle;
        }

        Volatile.Write(ref _boxes, boxes);
    }

    /// <summary>The live Crystal boxes, by id, with their names.</summary>
    public IReadOnlyDictionary<int, string> BoxNames()
    {
        var names = new Dictionary<int, string>();
        foreach (var info in Handle.Boxes.List())
        {
            names[checked((int)info.Id)] = info.Name;
        }

        return names;
    }

    /// <summary>The handle of a live Crystal box. A Crystal box Crystal no longer lists is refused, never guessed.</summary>
    public Box Resolve(int boxId)
    {
        if (Volatile.Read(ref _boxes).TryGetValue(boxId, out var box))
        {
            return box;
        }

        Refresh();
        return Volatile.Read(ref _boxes).TryGetValue(boxId, out box)
            ? box
            : throw new KeyNotFoundException($"Box {boxId} is not live in database '{Handle.Name}'.");
    }

    /// <summary>A store over one Crystal box that reads the latest committed state, a short snapshot per call.</summary>
    public BoxStore Store(int boxId) => new(this, Resolve(boxId), snapshot: null);

    /// <summary>One snapshot for every read of a query (235 R7.1). Dispose it when the query ends.</summary>
    public KernelSnapshot BeginQuery() => new(this, Handle.Snapshot());

    /// <summary>
    /// One Crystal batch, atomic across the Crystal boxes it names. <see cref="OrderedWrite.Sync"/> makes it Strict; otherwise
    /// it takes the store's durability (235 R6.5).
    /// </summary>
    public ValueTask ApplyAsync(OrderedWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        cancellationToken.ThrowIfCancellationRequested();
        if (write.Mutations.Count == 0)
        {
            return ValueTask.CompletedTask;
        }

        using var batch = Handle.NewBatch();
        foreach (var mutation in write.Mutations)
        {
            var box = Resolve(mutation.Box);
            switch (mutation.Kind)
            {
                case OrderedWrite.MutationKind.Put:
                    batch.Put(box, mutation.Key, mutation.Value!);
                    break;
                case OrderedWrite.MutationKind.Delete:
                    batch.Delete(box, mutation.Key);
                    break;
                case OrderedWrite.MutationKind.DeleteRange:
                    batch.DeleteRange(box, mutation.Key, mutation.RangeEnd!);
                    break;
                default:
                    throw new NotSupportedException($"Unknown mutation {mutation.Kind}.");
            }
        }

        if (write.Sync)
        {
            batch.Commit(DurabilityMode.Strict);
        }
        else
        {
            batch.Commit();
        }

        Interlocked.Increment(ref _appliedBatches);
        LastWriteSynced = write.Sync;
        LastBatchMutations = write.Mutations.Count;
        return ValueTask.CompletedTask;
    }

    private int _appliedBatches;

    /// <summary>Batches applied through <see cref="ApplyAsync"/>. A sequence reservation is not one of them.</summary>
    internal int AppliedBatches => Volatile.Read(ref _appliedBatches);

    /// <summary>Whether the last applied batch was committed Strict.</summary>
    internal bool LastWriteSynced { get; private set; }

    /// <summary>The mutations in the last applied batch: what a document write's diff staged (218 R3).</summary>
    internal int LastBatchMutations { get; private set; }

    /// <summary>
    /// Assigns the next sequence, patches it into the document value at <paramref name="documentMutation"/>, and
    /// commits. No lock is held across the commit, so concurrent synced writers share one WAL sync.
    /// </summary>
    public async ValueTask<long> CommitDocumentAsync(OrderedWrite write, int documentMutation, bool sync)
    {
        var sequence = Sequence.Next();
        Stow.Layout.Layout.DocumentCodec.WriteSequence(write.Mutations[documentMutation].Value!, sequence);
        write.Sync = sync;
        await ApplyAsync(write, CancellationToken.None).ConfigureAwait(false);
        return sequence;
    }

    /// <summary>Crystal's size estimate of a range relative to a Crystal box, memtables included (235 R8.1). It never scans.</summary>
    public long ApproximateBytes(int boxId, byte[] from, byte[] to) => Handle.ApproximateBytes(Resolve(boxId), from, to);
}

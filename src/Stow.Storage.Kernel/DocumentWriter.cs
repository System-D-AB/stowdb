using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using Stow.Layout.Writes;
using SystemD.Crystal;
using Stow.Layout;

namespace Stow.Storage.Kernel;

/// <summary>
/// One document, one batch, in its stow_box's Crystal box (D10, 235 R6.1), held under Crystal's key locks from the read to
/// the commit. <b>The lock keys are the storage keys</b> (235 design § 7): the document's key, and the key of every
/// unique entry the save adds or removes, so two writers deciding about the same bytes meet at the same lock.
/// 220's backfill takes <see cref="AcquireDocumentAsync"/> for the same key and holds it until that document's
/// entries are written.
/// </summary>
public sealed class DocumentWriter
{
    private readonly KernelDatabase _database;
    private readonly StowCatalog _catalog;
    private readonly SemaphoreSlim _writers;

    public DocumentWriter(KernelDatabase database, StowCatalog catalog, int writerBound = 64)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        if (writerBound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(writerBound));
        }

        _writers = new SemaphoreSlim(writerBound, writerBound);
    }

    /// <summary>
    /// Forces every acknowledged write to wait for the WAL, whatever the store's default. False by default: a write
    /// takes the store's durability, which StowDB's <c>DurabilityMode</c> sets (235 R2.7).
    /// </summary>
    public bool SyncWrites { get; set; }

    internal bool LockDocuments { get; set; } = true;

    /// <summary>The audit's demonstrated-red hook. The next delete in the entry diff is skipped.</summary>
    internal int SkipEntryDeletes { get; set; }

    internal Func<CancellationToken, Task>? BeforeLocks { get; set; }

    internal Func<CancellationToken, Task>? AfterRead { get; set; }

    internal Func<CancellationToken, Task>? BeforeWrite { get; set; }

    /// <summary>Runs after the last cancellation check and before the native write.</summary>
    internal Action<CancellationToken>? OnWriteStarted { get; set; }

    /// <summary>Adds to a save's or a delete's batch, by stow_box name: the security stamp of spec 004 R5.</summary>
    internal Action<OrderedWrite, string>? AlsoStage { get; set; }

    public async Task<SaveDocumentResult> SaveAsync(
        string boxName,
        SaveDocumentRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var entered = false;
        IAsyncDisposable? stripes = null;
        try
        {
            entered = await _writers.WaitAsync(0, cancellationToken).ConfigureAwait(false);
            if (!entered)
            {
                throw new StorageCapacityException(StorageCapacityException.StandardMessage);
            }

            if (BeforeLocks != null)
            {
                await BeforeLocks(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var body = global::System.Text.Encoding.UTF8.GetBytes(request.Body);
            var snapshot = _catalog.Snapshot();
            var box = snapshot.Box(boxName);
            var id = DocumentIds.Parse(request.Id, box);
            var indexes = new List<IndexDefinition>(snapshot.IndexesOf(boxName));
            var fresh = DocumentExtractor.Extract(body, indexes);
            RequireUniqueValues(indexes, fresh);
            stripes = await LockAsync(box, id, indexes, fresh, cancellationToken)
                .ConfigureAwait(false);

            var key = LayoutKeys.DocumentKey(box.IdSpec, id);
            var old = await ReadAsync(box, key, cancellationToken).ConfigureAwait(false);
            if (AfterRead != null)
            {
                await AfterRead(cancellationToken).ConfigureAwait(false);
                old = await ReadAsync(box, key, cancellationToken).ConfigureAwait(false);
            }

            if (request.MustNotExist && old != null)
            {
                throw new DocumentExistsException(boxName, DocumentIds.Format(id));
            }

            if (request.IfMatchRev != null)
            {
                RequireRevision(request.Id, request.IfMatchRev, old);
            }

            var previous = old == null
                ? EmptyEntries(indexes)
                : DocumentExtractor.Extract(old.Value.Body, indexes);
            await RequireUniqueAsync(box, id, indexes, previous, fresh, cancellationToken).ConfigureAwait(false);
            var revision = (old?.Revision ?? 0) + 1;
            var created = old == null;
            var write = new OrderedWrite();
            var now = DateTime.UtcNow;
            var bodyChanged = StageDocument(write, box.BoxId, key, revision, old?.CreatedUtc ?? now, now, body, old);
            var entriesChanged = StageDiff(write, box, id, indexes, previous, fresh);
            if (!bodyChanged && !entriesChanged)
            {
                return new SaveDocumentResult(
                    DocumentIds.Format(id),
                    (old?.Revision ?? revision).ToString(CultureInfo.InvariantCulture),
                    old?.Sequence ?? 0,
                    false);
            }

            if (BeforeWrite != null)
            {
                await BeforeWrite(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            OnWriteStarted?.Invoke(cancellationToken);
            AlsoStage?.Invoke(write, boxName);
            var sequence = await _database.CommitDocumentAsync(write, documentMutation: 0, SyncWrites).ConfigureAwait(false);
            return new SaveDocumentResult(DocumentIds.Format(id), revision.ToString(CultureInfo.InvariantCulture), sequence, created);
        }
        finally
        {
            if (stripes != null)
            {
                await stripes.DisposeAsync().ConfigureAwait(false);
            }

            if (entered)
            {
                _writers.Release();
            }
        }
    }

    public async Task<bool> DeleteAsync(
        string boxName,
        string idText,
        string? ifMatchRev,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entered = false;
        IAsyncDisposable? stripes = null;
        try
        {
            entered = await _writers.WaitAsync(0, cancellationToken).ConfigureAwait(false);
            if (!entered)
            {
                throw new StorageCapacityException(StorageCapacityException.StandardMessage);
            }

            if (BeforeLocks != null)
            {
                await BeforeLocks(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = _catalog.Snapshot();
            var box = snapshot.Box(boxName);
            var id = DocumentIds.Parse(idText, box);
            var indexes = new List<IndexDefinition>(snapshot.IndexesOf(boxName));
            var key = LayoutKeys.DocumentKey(box.IdSpec, id);
            if (LockDocuments)
            {
                stripes = await _database.Locks.LockAsync(_database.Resolve(box.BoxId), key, cancellationToken)
                    .ConfigureAwait(false);
            }

            var old = await ReadAsync(box, key, cancellationToken).ConfigureAwait(false);
            if (old == null)
            {
                if (ifMatchRev != null)
                {
                    throw new ConcurrencyException(
                        $"Document '{idText}' does not exist; cannot match If-Match revision '{ifMatchRev}'.");
                }

                return false;
            }

            if (ifMatchRev != null)
            {
                RequireRevision(idText, ifMatchRev, old);
            }

            var previous = DocumentExtractor.Extract(old.Value.Body, indexes);
            var write = new OrderedWrite();
            write.Delete(box.BoxId, key);
            write.Delete(box.BoxId, LayoutKeys.LargeKey(key));
            StageDiff(write, box, id, indexes, previous, EmptyEntries(indexes));
            if (BeforeWrite != null)
            {
                await BeforeWrite(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            OnWriteStarted?.Invoke(cancellationToken);
            AlsoStage?.Invoke(write, boxName);
            write.Sync = SyncWrites;
            await _database.ApplyAsync(write, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        finally
        {
            if (stripes != null)
            {
                await stripes.DisposeAsync().ConfigureAwait(false);
            }

            if (entered)
            {
                _writers.Release();
            }
        }
    }

    /// <summary>
    /// 220 takes this for the document it reads and holds it until that document's entries
    /// are written. Releasing earlier lets a live save commit and the backfill put the old entries back.
    /// </summary>
    /// <summary>
    /// 229 F3. Writes one index's entries for every document already in the stow_box. The index is in the
    /// catalogue (normally <c>Building</c>) before this runs, so a save that lands meanwhile maintains it
    /// itself; this fills in the rest. Each document is processed under its own lock and, for a unique
    /// index, the locks of its unique values, acquired together in sorted order exactly as a save takes
    /// them, so a build and a save never deadlock and never both claim one unique value.
    /// <para>
    /// Refuses on the first document that cannot enter the index: a type mismatch, a null array (V54), a
    /// missing unique value (V48) or a duplicate unique value. The caller removes the index; nothing here
    /// is half-applied beyond entries the caller's range delete removes.
    /// </para>
    /// </summary>
    public async Task<long> BuildIndexAsync(string boxName, string indexName, CancellationToken cancellationToken)
    {
        var snapshot = _catalog.Snapshot();
        var box = snapshot.Box(boxName);
        IndexDefinition? index = null;
        foreach (var candidate in snapshot.IndexesOf(boxName))
        {
            if (string.Equals(candidate.Name, indexName, StringComparison.Ordinal))
            {
                index = candidate;
            }
        }

        if (index is null)
        {
            throw new InvalidOperationException($"Index '{indexName}' is not declared on box '{boxName}'.");
        }

        var only = new List<IndexDefinition> { index };
        long built = 0;
        await foreach (var row in _database.Store(box.BoxId)
                           .ScanAsync(LayoutKeys.BoxRange(), forward: true, cancellationToken)
                           .ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = row.Key;
            var id = LayoutKeys.ReadDocumentKey(key, box.IdSpec);
            var wanted = BuildStripes(key, index, box, id, Extracted(DocumentCodec.Inspect(row.Value), only));
            while (true)
            {
                var held = await AcquireAsync(box, wanted, cancellationToken).ConfigureAwait(false);
                await using (held.ConfigureAwait(false))
                {
                    var current = await ReadAsync(box, key, cancellationToken).ConfigureAwait(false);
                    if (current is null)
                    {
                        break; // deleted since the scan saw it
                    }

                    IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> entries;
                    try
                    {
                        entries = DocumentExtractor.Extract(current.Value.Body, only);
                        RequireUniqueValues(only, entries);
                    }
                    catch (Exception refusal) when (refusal is not OperationCanceledException)
                    {
                        throw new IndexBuildRefusedException(DocumentIds.Format(id), refusal);
                    }

                    var needed = BuildStripes(key, index, box, id, entries);
                    if (!Covers(wanted, needed))
                    {
                        wanted = needed;
                        continue;
                    }

                    var write = new OrderedWrite();
                    foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, id, entries[index.Name]))
                    {
                        if (index.IsUnique)
                        {
                            var found = await _database.Store(box.BoxId).GetAsync(encoded.Key, cancellationToken)
                                .ConfigureAwait(false);
                            if (found is { Length: > 0 } && !OrderPreservingEncoder.Decode(found, [box.IdSpec])[0].Equals(id))
                            {
                                throw new IndexBuildRefusedException(
                                    DocumentIds.Format(id),
                                    new UniqueConstraintViolationException(UniqueConstraintViolationException.StandardMessage));
                            }
                        }

                        write.Put(box.BoxId, encoded.Key, encoded.Value);
                    }

                    write.Sync = SyncWrites;
                    await _database.ApplyAsync(write, CancellationToken.None).ConfigureAwait(false);
                    built++;
                    break;
                }
            }
        }

        return built;
    }

    private static List<byte[]> BuildStripes(
        byte[] documentKey,
        IndexDefinition index,
        BoxDefinition box,
        TypedValue id,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> entries)
    {
        var keys = new List<byte[]> { documentKey };
        if (index.IsUnique && entries.TryGetValue(index.Name, out var list))
        {
            foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, id, list))
            {
                keys.Add(encoded.Key);
            }
        }

        return keys;
    }

    /// <summary>The entries of a stored value read outside the lock, used only to choose which stripes to take.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> Extracted(
        DocumentCodec.StoredDocument stored,
        List<IndexDefinition> indexes)
    {
        if (stored.Overflow)
        {
            // The body is elsewhere; the locked re-read extracts it and the loop widens the stripes if needed.
            return EmptyEntries(indexes);
        }

        try
        {
            return DocumentExtractor.Extract(stored.Body, indexes);
        }
        catch (Exception)
        {
            // The locked re-read raises the same refusal, by name, where it belongs.
            return EmptyEntries(indexes);
        }
    }

    public async Task<IAsyncDisposable> AcquireDocumentAsync(string box, string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var definition = _catalog.Snapshot().Box(box);
        var key = LayoutKeys.DocumentKey(definition.IdSpec, DocumentIds.Parse(id, definition));
        return await _database.Locks.LockAsync(_database.Resolve(definition.BoxId), key, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Crystal's key locks on <paramref name="keys"/> of <paramref name="box"/>, taken together in its order.</summary>
    private async Task<IAsyncDisposable> AcquireAsync(BoxDefinition box, List<byte[]> keys, CancellationToken cancellationToken)
    {
        var handle = _database.Resolve(box.BoxId);
        var locks = new List<LockKey>(keys.Count);
        foreach (var key in keys)
        {
            locks.Add(new LockKey(handle, key));
        }

        return await _database.Locks.LockManyAsync(locks, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IAsyncDisposable?> LockAsync(
        BoxDefinition box,
        TypedValue id,
        List<IndexDefinition> indexes,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> fresh,
        CancellationToken cancellationToken)
    {
        if (!LockDocuments)
        {
            return null;
        }

        var wanted = Stripes(box, id, indexes, fresh, EmptyEntries(indexes));
        while (true)
        {
            var held = await AcquireAsync(box, wanted, cancellationToken).ConfigureAwait(false);
            var key = LayoutKeys.DocumentKey(box.IdSpec, id);
            var old = await ReadAsync(box, key, cancellationToken).ConfigureAwait(false);
            var previous = old == null
                ? EmptyEntries(indexes)
                : DocumentExtractor.Extract(old.Value.Body, indexes);
            var needed = Stripes(box, id, indexes, fresh, previous);
            if (Covers(wanted, needed))
            {
                return held;
            }

            await held.DisposeAsync().ConfigureAwait(false);
            wanted = needed;
        }
    }

    private static List<byte[]> Stripes(
        BoxDefinition box,
        TypedValue id,
        List<IndexDefinition> indexes,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> fresh,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> previous)
    {
        var stripes = new List<byte[]> { LayoutKeys.DocumentKey(box.IdSpec, id) };
        AddUnique(stripes, box, id, indexes, fresh);
        AddUnique(stripes, box, id, indexes, previous);
        return stripes;
    }

    private static void AddUnique(
        List<byte[]> stripes,
        BoxDefinition box,
        TypedValue id,
        List<IndexDefinition> indexes,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> entries)
    {
        foreach (var index in indexes)
        {
            if (!index.IsUnique || !entries.TryGetValue(index.Name, out var list))
            {
                continue;
            }

            foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, id, list))
            {
                stripes.Add(encoded.Key);
            }
        }
    }

    /// <summary>Whether the keys held include every key needed: the lock set widens until it does.</summary>
    private static bool Covers(List<byte[]> held, List<byte[]> needed)
    {
        var owned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in held)
        {
            owned.Add(Convert.ToHexString(key));
        }

        foreach (var key in needed)
        {
            if (!owned.Contains(Convert.ToHexString(key)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The committed document under its key, with its body (a second read only when it overflowed).</summary>
    private async Task<DocumentCodec.StoredDocument?> ReadAsync(BoxDefinition box, byte[] key, CancellationToken cancellationToken)
    {
        var store = _database.Store(box.BoxId);
        var stored = await store.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (stored is null || stored.Length == 0)
        {
            return null;
        }

        return await DocumentCodec.MaterializeAsync(stored, store, key, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>V48: every component of a unique key holds a real value. Checked before any lock or read.</summary>
    private static void RequireUniqueValues(
        List<IndexDefinition> indexes,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> fresh)
    {
        foreach (var index in indexes)
        {
            if (!index.IsUnique)
            {
                continue;
            }

            foreach (var entry in fresh[index.Name])
            {
                for (var i = 0; i < entry.Key.Count; i++)
                {
                    if (entry.Key[i] is TypedValue.AbsentValue or TypedValue.NullValue or TypedValue.EmptyValue)
                    {
                        throw new UniqueValueRequiredException(index.Name, index.Key[i].Path ?? "");
                    }
                }
            }
        }
    }

    private async Task RequireUniqueAsync(
        BoxDefinition box,
        TypedValue id,
        List<IndexDefinition> indexes,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> previous,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> fresh,
        CancellationToken cancellationToken)
    {
        foreach (var index in indexes)
        {
            if (!index.IsUnique)
            {
                continue;
            }

            var oldKeys = Keys(index, box, id, previous);
            foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, id, fresh[index.Name]))
            {
                if (oldKeys.Contains(encoded.Hex))
                {
                    continue;
                }

                var found = await _database.Store(box.BoxId).GetAsync(encoded.Key, cancellationToken)
                    .ConfigureAwait(false);
                if (found is null || found.Length == 0)
                {
                    continue;
                }

                var holder = OrderPreservingEncoder.Decode(found, [box.IdSpec])[0];
                if (!holder.Equals(id))
                {
                    throw new UniqueConstraintViolationException(index.Name, index.Key.Select(k => k.Path!).ToArray());
                }
            }
        }
    }

    private static HashSet<string> Keys(
        IndexDefinition index,
        BoxDefinition box,
        TypedValue id,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> entries)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (!entries.TryGetValue(index.Name, out var list))
        {
            return keys;
        }

        foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, id, list))
        {
            keys.Add(encoded.Hex);
        }

        return keys;
    }

    private static bool StageDocument(
        OrderedWrite write,
        int boxId,
        byte[] key,
        long revision,
        DateTime createdUtc,
        DateTime updatedUtc,
        byte[] body,
        DocumentCodec.StoredDocument? old)
    {
        var overflow = body.Length > DocumentCodec.InlineBodyMaxBytes;
        if (overflow)
        {
            write.Put(boxId, key, DocumentCodec.EncodeStub(revision, 0, createdUtc, updatedUtc));
            write.Put(boxId, LayoutKeys.LargeKey(key), body);
        }
        else
        {
            write.Put(boxId, key, DocumentCodec.EncodeInline(revision, 0, createdUtc, updatedUtc, body));
            if (old?.Overflow == true)
            {
                write.Delete(boxId, LayoutKeys.LargeKey(key));
            }
        }

        if (old != null && old.Value.Body.AsSpan().SequenceEqual(body))
        {
            // The body is unchanged. Drop the document mutations if the caller later finds
            // the entries unchanged too. Kept here so a changed entry still rewrites the revision.
            return false;
        }

        return true;
    }

    private bool StageDiff(
        OrderedWrite write,
        BoxDefinition box,
        TypedValue id,
        List<IndexDefinition> indexes,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> previous,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> fresh)
    {
        var changed = false;
        foreach (var index in indexes)
        {
            var oldEntries = Materialised(index, box, id, previous);
            var newEntries = Materialised(index, box, id, fresh);
            foreach (var entry in oldEntries)
            {
                if (!newEntries.TryGetValue(entry.Key, out var updated))
                {
                    if (SkipEntryDeletes > 0)
                    {
                        SkipEntryDeletes--;
                        continue;
                    }

                    write.Delete(box.BoxId, entry.Value.Key);
                    changed = true;
                }
                else if (!entry.Value.Value.AsSpan().SequenceEqual(updated.Value))
                {
                    write.Put(box.BoxId, updated.Key, updated.Value);
                    changed = true;
                }
            }

            foreach (var entry in newEntries)
            {
                if (!oldEntries.ContainsKey(entry.Key))
                {
                    write.Put(box.BoxId, entry.Value.Key, entry.Value.Value);
                    changed = true;
                }
            }
        }

        return changed;
    }

    private static Dictionary<string, IndexEntryCodec.Encoded> Materialised(
        IndexDefinition index,
        BoxDefinition box,
        TypedValue id,
        IReadOnlyDictionary<string, IReadOnlyList<IndexEntry>> entries)
    {
        var map = new Dictionary<string, IndexEntryCodec.Encoded>(StringComparer.Ordinal);
        if (!entries.TryGetValue(index.Name, out var list))
        {
            return map;
        }

        foreach (var encoded in IndexEntryCodec.Materialise(index, box.IdSpec, id, list))
        {
            map[encoded.Hex] = encoded;
        }

        return map;
    }

    private static Dictionary<string, IReadOnlyList<IndexEntry>> EmptyEntries(List<IndexDefinition> indexes)
    {
        var empty = new Dictionary<string, IReadOnlyList<IndexEntry>>(StringComparer.Ordinal);
        foreach (var index in indexes)
        {
            empty[index.Name] = [];
        }

        return empty;
    }

    private static void RequireRevision(string id, string ifMatchRev, DocumentCodec.StoredDocument? old)
    {
        if (old == null)
        {
            throw new ConcurrencyException(
                $"Document '{id}' does not exist; cannot match If-Match revision '{ifMatchRev}'.");
        }

        var found = old.Value.Revision.ToString(CultureInfo.InvariantCulture);
        if (!long.TryParse(ifMatchRev, NumberStyles.None, CultureInfo.InvariantCulture, out var expected)
            || expected != old.Value.Revision)
        {
            throw new ConcurrencyException(
                $"Document revision mismatch. Expected '{ifMatchRev}', found '{found}'.");
        }
    }

}

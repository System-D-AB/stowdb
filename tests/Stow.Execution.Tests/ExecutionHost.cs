using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Execution;
using Stow.Planning;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using Stow.Layout.Loading;
using Stow.Storage.Kernel;

namespace Stow.Execution.Tests;

internal static class ExecutionHost
{
    public static readonly FieldSpec IdSpec = new(FieldType.Long, Path: "id");

    public static string NewPath()
    {
        var path = Path.Combine(Path.GetTempPath(), "crystal-exec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public static void Delete(string path)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
        }
    }

    public static StowCatalog Articles()
    {
        var catalog = new StowCatalog();
        catalog.DeclareBox("articles", IdSpec);
        return catalog;
    }

    /// <summary>A stow_box's three stores are one stow_box store (235 design § 8).</summary>
    public static QueryStores Open(TestDatabase database, int boxId = 1)
    {
        var store = database.Store(boxId);
        return new(store, store, store);
    }

    public static QueryStores Open(TestSnapshot snapshot, int boxId = 1)
    {
        var store = snapshot.Read(boxId);
        return new(store, store, store);
    }

    public static async Task LoadAsync(TestDatabase database, StowCatalog catalog, params SourceDocument[] documents)
    {
        var loader = new BulkLoader(database);
        await loader.LoadAsync("articles", catalog.Snapshot(), Enumerate(documents), CancellationToken.None);
    }

    public static async Task<List<ReadRow>> Collect(IAsyncEnumerable<ReadRow> rows)
    {
        var list = new List<ReadRow>();
        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    public static PlannedQuery Plan(StowCatalog catalog, AlgebraQuery query)
    {
        var outcome = AlgebraPlanner.Build(query, catalog.Snapshot());
        if (outcome is not PlannedQuery planned)
        {
            throw new InvalidOperationException(outcome is RefusedQuery refused ? refused.Message : "not a plan");
        }

        return planned;
    }

    public static AlgebraQuery Query(Predicate? where, int take = 10, string? after = null, SortKey? sort = null, string[]? select = null) =>
        new(where, sort, take, after, Box: "articles", Select: select);

    public static SourceDocument Doc(long id, byte[]? body = null, params (string Index, IndexEntry Entry)[] entries)
    {
        var map = new Dictionary<string, IReadOnlyList<IndexEntry>>(StringComparer.Ordinal);
        foreach (var (index, entry) in entries)
        {
            if (!map.TryGetValue(index, out var list))
            {
                map[index] = [entry];
                continue;
            }

            var copy = new List<IndexEntry>(list) { entry };
            map[index] = copy;
        }

        return new SourceDocument(new TypedValue.LongValue(id), body ?? [0x01], map);
    }

    public static async Task SeedEqualityAsync(
        TestDatabase database,
        IndexDefinition index,
        int value,
        long count)
    {
        var keySpec = index.Key;
        var written = 0L;
        while (written < count)
        {
            var batch = new OrderedWrite();
            var end = Math.Min(count, written + 10_000);
            for (var id = written; id < end; id++)
            {
                var key = LayoutKeys.IndexKey(
                    index.IndexId,
                    keySpec,
                    IdSpec,
                    [new TypedValue.IntValue(value)],
                    new TypedValue.LongValue(id));
                batch.Put(1, key, []);
            }

            await database.ApplyAsync(batch, CancellationToken.None);
            written = end;
        }
    }

    private static async IAsyncEnumerable<SourceDocument> Enumerate(SourceDocument[] documents)
    {
        foreach (var document in documents)
        {
            yield return document;
            await Task.CompletedTask;
        }
    }
}

/// <summary>
/// 235: the executor's tests on a real SystemD.Crystal store. A test builds its catalogue in memory, where stow_box ids
/// start at 1; Crystal gives a stow_box its id when it is created. This host maps each catalogue stow_box id to a Crystal box
/// it creates on first use, so the tests address stow_boxes exactly as the catalogue does. Production code never maps:
/// there the catalogue's stow_box id is Crystal's.
/// </summary>
internal sealed class TestDatabase : IOrderedWriter, IAsyncDisposable, IDisposable
{
    private readonly SystemD.Crystal.CrystalStore _store;
    private readonly Dictionary<int, SystemD.Crystal.Box> _boxes = new();

    private TestDatabase(SystemD.Crystal.CrystalStore store, KernelDatabase kernel, IteratorCounters iterators)
    {
        _store = store;
        Kernel = kernel;
        Iterators = iterators;
    }

    public KernelDatabase Kernel { get; }

    /// <summary>Seeks, steps and open iterators, from this store's own <c>crystal.scan.*</c> instruments.</summary>
    public IteratorCounters Iterators { get; }

    public static TestDatabase Open(string path)
    {
        var iterators = new IteratorCounters();
        var store = SystemD.Crystal.CrystalStore.Open(path, new SystemD.Crystal.CrystalOptions
        {
            Durability = SystemD.Crystal.DurabilityMode.Buffered,
            MeterFactory = iterators,
        });
        var handle = store.CreateDatabase("test", replicated: false);
        return new TestDatabase(store, KernelDatabase.Open(handle, out _), iterators);
    }

    /// <summary>
    /// A copy of <paramref name="catalog"/> whose stow_box ids are the Crystal boxes this host maps them to, for code that
    /// addresses the kernel directly (the document writer).
    /// </summary>
    public StowCatalog Bind(StowCatalog catalog)
    {
        var state = catalog.Export();
        var boxes = new List<BoxDefinition>();
        foreach (var box in state.Boxes)
        {
            boxes.Add(box with { BoxId = Crystal(box.BoxId) });
        }

        return StowCatalog.Import(state with { Boxes = boxes });
    }

    /// <summary>
    /// The Crystal box id standing for catalogue stow_box <paramref name="boxId"/>, created on first use. An id that is
    /// already a mapped Crystal box (a bound catalogue's) is itself: Crystal's product stow_box ids start at 16, above any
    /// id a test catalogue gives a stow_box.
    /// </summary>
    public int Crystal(int boxId)
    {
        lock (_boxes)
        {
            foreach (var mapped in _boxes.Values)
            {
                if (mapped.Id == (uint)boxId)
                {
                    return boxId;
                }
            }

            if (!_boxes.TryGetValue(boxId, out var box))
            {
                box = Kernel.Handle.Boxes.Create("box-" + boxId);
                _boxes[boxId] = box;
                Kernel.Refresh();
            }

            return checked((int)box.Id);
        }
    }

    public ValueTask ApplyAsync(OrderedWrite write, CancellationToken cancellationToken)
    {
        var translated = new OrderedWrite { Sync = write.Sync };
        foreach (var mutation in write.Mutations)
        {
            var box = Crystal(mutation.Box);
            switch (mutation.Kind)
            {
                case OrderedWrite.MutationKind.Put:
                    translated.Put(box, mutation.Key, mutation.Value!);
                    break;
                case OrderedWrite.MutationKind.Delete:
                    translated.Delete(box, mutation.Key);
                    break;
                default:
                    translated.DeleteRange(box, mutation.Key, mutation.RangeEnd!);
                    break;
            }
        }

        return Kernel.ApplyAsync(translated, cancellationToken);
    }

    /// <summary>The store over catalogue stow_box <paramref name="boxId"/>, reading the latest committed state.</summary>
    public BoxStore Store(int boxId = 1) => Kernel.Store(Crystal(boxId));

    public TestSnapshot BeginQuery() => new(this, Kernel.BeginQuery());

    public void Dispose()
    {
        _store.Dispose();
        Iterators.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The old leaf's iterator accounting, read from SystemD.Crystal's instruments of one store: <c>crystal.scan.steps</c>
/// (one measurement per scan, when it ends, also when the caller stops early; the first step is the seek) and
/// <c>crystal.scan.open</c> (native iterators open now). The store is given this as its meter factory, so only its
/// own meters are heard.
/// </summary>
internal sealed class IteratorCounters : System.Diagnostics.Metrics.IMeterFactory
{
    private readonly List<System.Diagnostics.Metrics.Meter> _meters = new();
    private readonly System.Diagnostics.Metrics.MeterListener _listener = new();
    private long _scans;
    private long _steps;
    private long _open;

    public IteratorCounters()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            lock (_meters)
            {
                if (_meters.Contains(instrument.Meter)
                    && instrument.Name is "crystal.scan.steps" or "crystal.scan.open")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => Record(instrument.Name, value));
        _listener.SetMeasurementEventCallback<int>((instrument, value, _, _) => Record(instrument.Name, value));
        _listener.Start();
    }

    /// <summary>Scans started since the last reset: each began with one seek.</summary>
    public long Seek => Interlocked.Read(ref _scans);

    /// <summary>Steps after the seek, since the last reset.</summary>
    public long Next => Interlocked.Read(ref _steps) - Interlocked.Read(ref _scans);

    /// <summary>Native iterators open now.</summary>
    public long Open
    {
        get
        {
            _listener.RecordObservableInstruments();
            return Interlocked.Read(ref _open);
        }
    }

    public void ResetMotion()
    {
        Interlocked.Exchange(ref _scans, 0);
        Interlocked.Exchange(ref _steps, 0);
    }

    public System.Diagnostics.Metrics.Meter Create(System.Diagnostics.Metrics.MeterOptions options)
    {
        var meter = new System.Diagnostics.Metrics.Meter(options);
        lock (_meters)
        {
            _meters.Add(meter);
        }

        return meter;
    }

    public void Dispose()
    {
        _listener.Dispose();
        lock (_meters)
        {
            foreach (var meter in _meters)
            {
                meter.Dispose();
            }

            _meters.Clear();
        }
    }

    private void Record(string instrument, long value)
    {
        if (instrument == "crystal.scan.steps")
        {
            Interlocked.Increment(ref _scans);
            Interlocked.Add(ref _steps, value);
        }
        else
        {
            Interlocked.Exchange(ref _open, value);
        }
    }
}

/// <summary>A query's snapshot, addressed by catalogue stow_box ids.</summary>
internal sealed class TestSnapshot : IAsyncDisposable, IDisposable
{
    private readonly TestDatabase _database;
    private readonly KernelSnapshot _snapshot;

    public TestSnapshot(TestDatabase database, KernelSnapshot snapshot)
    {
        _database = database;
        _snapshot = snapshot;
    }

    public BoxStore Read(int boxId = 1) => _snapshot.Read(_database.Crystal(boxId));

    public void Dispose() => _snapshot.Dispose();

    public ValueTask DisposeAsync() => _snapshot.DisposeAsync();
}

internal sealed class CountingStore : IOrderedStore
{
    private readonly IOrderedStore _inner;

    public CountingStore(IOrderedStore inner) => _inner = inner;

    public int Gets { get; private set; }

    public ValueTask<byte[]?> GetAsync(ReadOnlyMemory<byte> key, CancellationToken cancellationToken)
    {
        Gets++;
        return _inner.GetAsync(key, cancellationToken);
    }

    public IAsyncEnumerable<KeyValue> ScanAsync(KeyRange range, bool forward, CancellationToken cancellationToken) =>
        _inner.ScanAsync(range, forward, cancellationToken);
}

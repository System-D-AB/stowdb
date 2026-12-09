using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Layout;

namespace Stow.Storage.Kernel.Tests;

/// <summary>
/// 235: a real SystemD.Crystal store in a temporary directory, with one database (<c>test</c>) seen through the kernel
/// leaf. Crystal boxes are named; a test catalogue (whose stow_box ids start at 1) is bound to the Crystal boxes this host creates, so the
/// writer addresses Crystal box ids as production does.
/// </summary>
public sealed class KernelHost : IAsyncDisposable
{
    private readonly SystemD.Crystal.CrystalStore _store;
    private readonly bool _deleteOnDispose;

    private KernelHost(string path, SystemD.Crystal.CrystalStore store, KernelDatabase kernel, IteratorCounters iterators, bool deleteOnDispose)
    {
        Path = path;
        _store = store;
        Database = kernel;
        Iterators = iterators;
        _deleteOnDispose = deleteOnDispose;
    }

    public string Path { get; }

    public KernelDatabase Database { get; }

    /// <summary>Seeks, steps and open iterators, from this store's own <c>crystal.scan.*</c> instruments.</summary>
    public IteratorCounters Iterators { get; }

    /// <summary>Opens (or reopens) the store at <paramref name="path"/>; a new temporary one when none is given.</summary>
    public static KernelHost Open(string? path = null, bool deleteOnDispose = true)
    {
        path ??= NewPath();
        var iterators = new IteratorCounters();
        var store = SystemD.Crystal.CrystalStore.Open(path, new SystemD.Crystal.CrystalOptions
        {
            Durability = SystemD.Crystal.DurabilityMode.Buffered,
            MeterFactory = iterators,
        });
        var handle = store.ListDatabases().Any(d => d.Name == "test")
            ? store.OpenDatabase("test")
            : store.CreateDatabase("test", replicated: false);
        return new KernelHost(path, store, KernelDatabase.Open(handle, out _), iterators, deleteOnDispose);
    }

    public static string NewPath()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "crystal-kernel-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>The id of the Crystal box named <paramref name="name"/>, created on first use.</summary>
    public int Box(string name)
    {
        var box = Database.Handle.Boxes.Find(name) ?? Database.Handle.Boxes.Create(name);
        Database.Refresh();
        return checked((int)box.Id);
    }

    public BoxStore Store(string box) => Database.Store(Box(box));

    public async Task Put(string box, byte[] key, byte[] value)
    {
        var write = new OrderedWrite();
        write.Put(Box(box), key, value);
        await Database.ApplyAsync(write, CancellationToken.None);
    }

    /// <summary>
    /// <paramref name="catalog"/> with each stow_box's id replaced by that of the Crystal box of the same name, created on first
    /// use: the catalogue the writer is given in production.
    /// </summary>
    public StowCatalog Bind(StowCatalog catalog)
    {
        var state = catalog.Export();
        var boxes = state.Boxes.Select(b => b with { BoxId = Box(b.Name) }).ToList();
        return StowCatalog.Import(state with { Boxes = boxes });
    }

    public async ValueTask DisposeAsync()
    {
        _store.Dispose();
        Iterators.Dispose();
        if (_deleteOnDispose)
        {
            Delete(Path);
        }

        await Task.CompletedTask;
    }

    public static byte[] Be(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    public static async Task<List<KeyValue>> Collect(IAsyncEnumerable<KeyValue> rows)
    {
        var list = new List<KeyValue>();
        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    public static List<string> Hex(IEnumerable<KeyValue> rows) => rows.Select(row => Convert.ToHexString(row.Key)).ToList();
}

/// <summary>
/// Iterator accounting from one store's SystemD.Crystal instruments: <c>crystal.scan.steps</c> (one measurement per
/// scan, when it ends, also when the caller stops early; the first step is the seek) and <c>crystal.scan.open</c>.
/// </summary>
public sealed class IteratorCounters : IMeterFactory
{
    private readonly List<Meter> _meters = new();
    private readonly MeterListener _listener = new();
    private long _scans;
    private long _steps;
    private long _open;
    private long _opened;

    public IteratorCounters()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            lock (_meters)
            {
                if (_meters.Contains(instrument.Meter) && instrument.Name is "crystal.scan.steps" or "crystal.scan.open")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => Record(instrument.Name, value));
        _listener.SetMeasurementEventCallback<int>((instrument, value, _, _) => Record(instrument.Name, value));
        _listener.Start();
    }

    /// <summary>Scans since the last reset: each began with one seek.</summary>
    public long Seek => Interlocked.Read(ref _scans);

    /// <summary>Steps after the seek, since the last reset.</summary>
    public long Next => Interlocked.Read(ref _steps) - Interlocked.Read(ref _scans);

    /// <summary>Scans ever finished: every iterator opened is counted once it ends.</summary>
    public long Opened => Interlocked.Read(ref _opened);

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

    public Meter Create(MeterOptions options)
    {
        var meter = new Meter(options);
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
            Interlocked.Increment(ref _opened);
            Interlocked.Add(ref _steps, value);
        }
        else
        {
            Interlocked.Exchange(ref _open, value);
        }
    }
}

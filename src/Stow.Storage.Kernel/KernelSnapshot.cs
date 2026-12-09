using System;
using System.Threading.Tasks;
using CrystalSnapshot = SystemD.Crystal.Snapshot;
using Stow.Layout;

namespace Stow.Storage.Kernel;

/// <summary>
/// 235 R7.1 — one Crystal snapshot for every read of a query, a count, an aggregate or an explain, so a page is one
/// instant (V47). Dispose it when the operation ends; the stores it hands out must not outlive it.
/// </summary>
public sealed class KernelSnapshot : IAsyncDisposable, IDisposable
{
    private readonly KernelDatabase _database;
    private readonly CrystalSnapshot _snapshot;

    internal KernelSnapshot(KernelDatabase database, CrystalSnapshot snapshot)
    {
        _database = database;
        _snapshot = snapshot;
    }

    /// <summary>The store over one stow_box's Crystal box, at this snapshot.</summary>
    public BoxStore Read(int boxId) => new(_database, _database.Resolve(boxId), _snapshot);

    public void Dispose() => _snapshot.Dispose();

    public ValueTask DisposeAsync()
    {
        _snapshot.Dispose();
        return ValueTask.CompletedTask;
    }
}

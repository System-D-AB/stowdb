using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Engine;

/// <summary>
/// Instance seam (spec 025 / G1). No storage-library or storage-path types.
/// Composition constructs an implementation in <c>Stow.Server.Local</c> (or a host), not in
/// protocol handlers.
/// </summary>
public interface IStowEngine : IAsyncDisposable, IDisposable
{
    string DataDirectory { get; }

    bool IsOpen { get; }

    Task CreateDatabaseAsync(string name, CancellationToken cancellationToken = default);

    Task DropDatabaseAsync(string name, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DatabaseInfo>> ListDatabasesAsync(CancellationToken cancellationToken = default);

    Task<IStowDatabase> OpenDatabaseAsync(string name, CancellationToken cancellationToken = default);
}

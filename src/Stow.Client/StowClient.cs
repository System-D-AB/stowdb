using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Threading.Tasks;
using Stow.Client.Http;

namespace Stow.Client;

/// <summary>
/// A connection to a StowDB server: its address, credential, timeout, retries and HTTP pipeline (spec 014 R1). It holds
/// no database: <see cref="GetDatabase"/> gives a handle on one, as many as the application needs, all sharing this
/// connection. <see cref="Admin"/> holds the server's own calls. Disposing it ends every handle it gave.
/// </summary>
public sealed class StowClient : IDisposable, IAsyncDisposable
{
    private readonly StowHttpTransport _transport;
    private readonly ConcurrentDictionary<string, StowDatabase> _databases = new(StringComparer.Ordinal);
    private readonly Lazy<Admin.IStowAdminClient> _admin;

    public Admin.IStowAdminClient Admin => _admin.Value;

    public StowHttpTransport Transport => _transport;

    /// <summary>
    /// Spec 004 R1.3: reads made inside the returned scope go where <paramref name="readFrom"/> says, within
    /// <paramref name="maxLag"/>, whatever this connection's options say: <c>using (client.ReadingFrom(StowReadFrom.Any))</c>.
    /// </summary>
    public IDisposable ReadingFrom(StowReadFrom readFrom, TimeSpan? maxLag = null) => _transport.ReadingFrom(readFrom, maxLag);

    /// <summary>Spec 003 R10.5: raised when the connection's primary changes, naming the old and new nodes and the epoch.</summary>
    public event EventHandler<StowPrimaryChangedEventArgs>? PrimaryChanged
    {
        add => _transport.PrimaryChanged += value;
        remove => _transport.PrimaryChanged -= value;
    }

    public StowClient(StowClientOptions options, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _transport = new StowHttpTransport(options, httpClient);
        _admin = new Lazy<Admin.IStowAdminClient>(() => new Admin.StowAdminClient(_transport));
    }

    /// <summary>A connection from a connection string (spec 014 R4). Its <c>Database</c>, if any, is not the connection's.</summary>
    public static StowClient FromConnectionString(string connectionString, HttpClient? httpClient = null) =>
        new(StowConnectionString.Parse(connectionString).ToOptions(), httpClient);

    /// <summary>The database named <paramref name="name"/>: the same handle every time for the same name (spec 014 R2.3).</summary>
    public IStowDatabase GetDatabase(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _databases.GetOrAdd(name, n => new StowDatabase(this, _transport, n));
    }

    public void Dispose() => _transport.Dispose();

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

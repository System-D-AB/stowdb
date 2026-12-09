using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client.Admin;
using Stow.Client.Http;
using Stow.Client.Mapping;

namespace Stow.Client;

internal sealed class StowDatabase : IStowDatabase
{
    private readonly StowHttpTransport _transport;
    private readonly ConcurrentDictionary<(Type, string), object> _boxes = new();

    public StowDatabase(StowClient connection, StowHttpTransport transport, string name)
    {
        Connection = connection;
        _transport = transport;
        Name = name;
    }

    public string Name { get; }

    public StowClient Connection { get; }

    private string Path => $"/v2/dbs/{Uri.EscapeDataString(Name)}";

    public IDocumentBox<T> Box<T>() => Box<T>(ModelMetadataCache<T>.Metadata.DefaultBoxName);

    public IDocumentBox<T> Box<T>(string boxName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(boxName);
        return (IDocumentBox<T>)_boxes.GetOrAdd((typeof(T), boxName), _ => new DocumentBox<T>(_transport, Name, boxName));
    }

    public async Task<StowResult<IReadOnlyList<BoxInfo>>> ListBoxesAsync(CancellationToken ct = default)
    {
        var res = await _transport.SendAsync<JsonElement>(HttpMethod.Get, $"{Path}/boxes", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        return res.IsSuccess
            ? StowResult<IReadOnlyList<BoxInfo>>.Success(StowAdminClient.ReadBoxes(res.Value, Name))
            : StowResult<IReadOnlyList<BoxInfo>>.Failure(res.Error!);
    }

    public Task<StowResult<string>> CreateBoxAsync(string boxName, CancellationToken ct = default) =>
        StowAdminClient.Named(_transport, HttpMethod.Post, $"{Path}/boxes", new { name = boxName }, boxName, ct);

    public Task<StowResult<string>> DropBoxAsync(string boxName, CancellationToken ct = default) =>
        StowAdminClient.Named(_transport, HttpMethod.Delete, $"{Path}/boxes/{Uri.EscapeDataString(boxName)}", null, boxName, ct);

    public Task<DeclarationReport> DeclareAsync(IEnumerable<Type> types, DeclareOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(types);
        return new Reconciler(_transport, Name).RunAsync(types, options ?? new DeclareOptions(), ct);
    }

    public Task<DeclarationReport> DeclareAsync(System.Reflection.Assembly assembly, DeclareOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return DeclareAsync(Reconciler.BoxTypes(assembly), options, ct);
    }

    public Task<StowResult<byte[]>> ExportAsync(CancellationToken ct = default) =>
        _transport.SendAsync<byte[]>(HttpMethod.Get, $"{Path}/_export", StowRequestKind.Read, ct: ct);
}

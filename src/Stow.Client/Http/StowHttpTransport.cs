using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client.Serialization;

namespace Stow.Client.Http;

/// <summary>Whether a request reads or writes (spec 009 R2): reads may be retried, writes never are.</summary>
public enum StowRequestKind
{
    Read,
    Write,
}

/// <summary>
/// The client's one way to the server. It owns the whole pipeline, whatever <see cref="HttpClient"/> it was given
/// (spec 009 R2.4, R2.5): reads are retried on a transient answer with backoff; writes are sent once, each with an
/// idempotency key; every request has the configured timeout; and every error body is read whole, as the server sent it
/// (R1).
/// <para>
/// <b>A cluster</b> (spec 003 R9, R10): with more than one node in <see cref="StowClientOptions.Servers"/>, requests go to
/// the primary it knows, carrying the highest epoch seen. When the primary is lost the client walks the roster in
/// priority order with <c>_elect</c>, one walk at a time. A write is never sent again: refused before it ran, it is
/// <see cref="StowNotAppliedException"/>; cut off after it was sent, <see cref="StowOutcomeUnknownException"/>. A read is
/// tried once more on the primary the walk found. A roster of one never walks.
/// </para>
/// </summary>
public sealed class StowHttpTransport : IDisposable
{
    public const string IdempotencyHeader = "Idempotency-Key";
    public const string EpochHeader = "Stow-Epoch";
    public const string ReadFromHeader = "Stow-Read-From";
    public const string MaxLagHeader = "Stow-Max-Lag";
    public const string ReadMapHeader = "Stow-Read-Map";

    private static readonly System.Text.RegularExpressions.Regex DatabaseOf = new("^/?v2/dbs/([^/?]+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly AsyncLocal<ReadRoute?> Scoped = new();

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private volatile ReadMapView? _map;
    private long _mapSeen;
    private int _turn;

    private readonly IReadOnlyList<string> _roster;
    private readonly SemaphoreSlim _walk = new(1, 1);
    private volatile string _primary;
    private long _epoch;
    private int _clusterChecked;

    /// <summary>Spec 003 R10.5: raised when the client's primary changes.</summary>
    public event EventHandler<StowPrimaryChangedEventArgs>? PrimaryChanged;

    /// <summary>The node requests go to now: the primary, as far as the client knows.</summary>
    public string CurrentNode => _primary;

    /// <summary>Spec 003 R10.3: the highest epoch the client has seen.</summary>
    public long Epoch => Interlocked.Read(ref _epoch);

    private bool Clustered => _roster.Count > 1;

    private readonly HttpClient _httpClient;
    private readonly bool _disposeClient;
    private volatile bool _disposed;
    private readonly StowClientOptions _options;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly StowSerializer _documents;

    public StowClientOptions Options => _options;

    /// <summary>The fixed options for the client's own protocol envelopes. Documents never go through them (spec 010).</summary>
    public JsonSerializerOptions JsonOptions => _jsonOptions;

    /// <summary>How documents, and the query and patch values compared with them, are written (spec 010 R4).</summary>
    internal StowSerializer Documents => _documents;

    public StowHttpTransport(StowClientOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _jsonOptions = CreateDefaultJsonOptions();
        _documents = new StowSerializer(options);
        _roster = options.Servers is { Count: > 0 } servers ? servers : [options.BaseUrl ?? "http://127.0.0.1:5000"];
        _primary = _roster[0];

        if (httpClient != null)
        {
            _httpClient = httpClient;
            _disposeClient = false;
        }
        else
        {
            // The timeout is applied per request, below, so it holds on every construction path alike.
            // Spec 003 R10.2: in a cluster a node that does not accept a connection within the health timeout is lost.
            var handler = new SocketsHttpHandler();
            if (Clustered)
            {
                handler.ConnectTimeout = options.HealthTimeout;
            }

            _httpClient = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            _disposeClient = true;
        }
    }

    private static JsonSerializerOptions CreateDefaultJsonOptions()
    {
        var jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        jsonOptions.Converters.Add(new GuidHexConverter());

        return jsonOptions;
    }

    /// <summary>
    /// Spec 004 R1.3: reads inside the returned scope go where <paramref name="readFrom"/> says, within
    /// <paramref name="maxLag"/>, whatever the connection's options say. Dispose it to return to them.
    /// </summary>
    public IDisposable ReadingFrom(StowReadFrom readFrom, TimeSpan? maxLag = null)
    {
        var previous = Scoped.Value;
        Scoped.Value = new ReadRoute(readFrom, maxLag ?? _options.MaxLag);
        return new Restore(() => Scoped.Value = previous);
    }

    public async Task<StowResult<T>> SendAsync<T>(
        HttpMethod method,
        string endpoint,
        StowRequestKind kind,
        object? body = null,
        long? ifMatchRevision = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Spec 004 R9a: a read-only client never writes, never walks, and reads only from the nodes it was given.
        if (_options.ReadOnly)
        {
            if (kind == StowRequestKind.Write)
            {
                throw new StowReadOnlyClientException(method, endpoint);
            }

            return await ReadOnlyAsync<T>(method, endpoint, body, ct).ConfigureAwait(false);
        }

        var route = Scoped.Value ?? new ReadRoute(_options.ReadFrom, _options.MaxLag);
        if (!Clustered)
        {
            // A roster of one: the caller chose its node; an any read says so, and its bound.
            var single = kind == StowRequestKind.Read && route.From == StowReadFrom.Any ? route : null;
            return await SendToAsync<T>(_primary, method, endpoint, kind, body, ifMatchRevision, ct, single).ConfigureAwait(false);
        }

        await CheckClusterAsync(ct).ConfigureAwait(false);
        if (kind == StowRequestKind.Read && route.From == StowReadFrom.Any
            && await AnyReadAsync<T>(method, endpoint, body, route, ct).ConfigureAwait(false) is { } spread)
        {
            return spread;
        }

        // Spec 004: a read the primary must answer says so, so a standby that is no longer the primary refuses it.
        var primaryOnly = kind == StowRequestKind.Read ? new ReadRoute(StowReadFrom.Primary, null) : null;
        for (var attempt = 0; ; attempt++)
        {
            var node = _primary;
            try
            {
                return await SendToAsync<T>(node, method, endpoint, kind, body, ifMatchRevision, ct, primaryOnly).ConfigureAwait(false);
            }
            catch (StowServerException e) when (e.Error.Code == "not_primary")
            {
                // R5.1: a not_primary naming a primary at an epoch not below the client's is followed directly.
                if (!(e.Error.Primary is { } named && (e.Error.Epoch ?? 0) >= Epoch && Adopt(named, e.Error.Epoch ?? 0)))
                {
                    await WalkAsync(node, ct).ConfigureAwait(false);
                }

                if (kind == StowRequestKind.Write)
                {
                    throw new StowNotAppliedException(
                        $"{method} {endpoint} was refused by {node}, which is not the primary; it was not applied. "
                        + $"Send it again: the next call goes to {_primary}.", node, _primary, Epoch, e);
                }

                if (attempt > 0)
                {
                    throw;
                }
            }
            catch (StowConnectionException e)
            {
                await WalkAsync(node, ct).ConfigureAwait(false);
                if (kind == StowRequestKind.Write)
                {
                    throw new StowNotAppliedException(
                        $"{method} {endpoint} could not reach {node}; it was not sent. Send it again: the next call goes to {_primary}.",
                        node, _primary, Epoch, e);
                }

                if (attempt > 0)
                {
                    throw;
                }
            }
            catch (StowTimeoutException) when (kind == StowRequestKind.Read && attempt == 0)
            {
                await WalkAsync(node, ct).ConfigureAwait(false);
            }
            catch (StowOutcomeUnknownException e)
            {
                try
                {
                    await WalkAsync(node, ct).ConfigureAwait(false);
                }
                catch (StowNotAppliedException)
                {
                    // No primary yet: the application learns of the write's fate first, and its next call walks again.
                }

                throw new StowOutcomeUnknownException(e.Method, e.Path, e.IdempotencyKey, e.InnerException!)
                {
                    Node = node,
                    Primary = _primary == node ? null : _primary,
                    Epoch = Epoch,
                };
            }
        }
    }

    /// <summary>
    /// Spec 004 R9.2, R9.3: an any read goes to the readable node with the fewest of this client's reads in flight (the
    /// map's load next, then round-robin), the primary included. A node that refuses or fails passes it to the next.
    /// Null when the map says reads go to the primary, or every reader refused: the primary path answers.
    /// </summary>
    private async Task<StowResult<T>?> AnyReadAsync<T>(HttpMethod method, string endpoint, object? body, ReadRoute route, CancellationToken ct)
    {
        var map = await ReadMapAsync(ct).ConfigureAwait(false);
        if (map is null || map.Mode == "primary")
        {
            return null;
        }

        var database = Database(endpoint);
        var turn = Interlocked.Increment(ref _turn);
        var candidates = map.Nodes
            .Where(n => database is null ? n.Readable.Values.Any(r => r) : n.Readable.TryGetValue(database, out var r) && r)
            .Select((n, i) => (Node: n, Order: (i + turn) % Math.Max(1, map.Nodes.Count)))
            .OrderBy(c => _inFlight.GetValueOrDefault(c.Node.Api))
            .ThenBy(c => c.Node.Load)
            .ThenBy(c => c.Order)
            .Select(c => c.Node.Api)
            .ToList();
        foreach (var node in candidates)
        {
            if (await TryReadAsync<T>(node, method, endpoint, body, route, ct).ConfigureAwait(false) is { } answer)
            {
                return answer;
            }
        }

        return null;
    }

    /// <summary>Spec 004 R9a.3: over the client's own roster, fewest in flight first; the last answer when none serves.</summary>
    private async Task<StowResult<T>> ReadOnlyAsync<T>(HttpMethod method, string endpoint, object? body, CancellationToken ct)
    {
        var turn = Interlocked.Increment(ref _turn);
        var route = new ReadRoute(null, _options.MaxLag);
        var order = _roster
            .Select((n, i) => (Node: n, Order: (i + turn) % _roster.Count))
            .OrderBy(c => _inFlight.GetValueOrDefault(c.Node))
            .ThenBy(c => c.Order)
            .Select(c => c.Node)
            .ToList();
        Exception? last = null;
        StowResult<T>? refused = null;
        foreach (var node in order)
        {
            try
            {
                if (await TryReadAsync<T>(node, method, endpoint, body, route, ct, keepRefusal: r => refused = r).ConfigureAwait(false) is { } answer)
                {
                    return answer;
                }
            }
            catch (StowClientException ex)
            {
                last = ex;
            }
        }

        return refused ?? throw last ?? new StowConnectionException($"No node of the roster answered {method} {endpoint}.", null!);
    }

    /// <summary>One read on one node: null when that node refuses it as stale or not its to serve, or cannot be reached.</summary>
    private async Task<StowResult<T>?> TryReadAsync<T>(
        string node,
        HttpMethod method,
        string endpoint,
        object? body,
        ReadRoute route,
        CancellationToken ct,
        Action<StowResult<T>>? keepRefusal = null)
    {
        _inFlight.AddOrUpdate(node, 1, (_, n) => n + 1);
        try
        {
            var answer = await SendToAsync<T>(node, method, endpoint, StowRequestKind.Read, body, null, ct, route).ConfigureAwait(false);
            if (answer.Error?.Code == "stale_read")
            {
                keepRefusal?.Invoke(answer);
                return null;
            }

            return answer;
        }
        catch (StowServerException e) when (e.Error.Code == "not_primary" && keepRefusal is null)
        {
            return null;
        }
        catch (Exception e) when (e is StowConnectionException or StowTimeoutException && keepRefusal is null)
        {
            return null;
        }
        finally
        {
            _inFlight.AddOrUpdate(node, 0, (_, n) => n - 1);
        }
    }

    /// <summary>Spec 004 R6.4: the read map, fetched from the primary when a response named a newer version.</summary>
    private async Task<ReadMapView?> ReadMapAsync(CancellationToken ct)
    {
        var map = _map;
        if (map is not null && map.Version >= Interlocked.Read(ref _mapSeen))
        {
            return map;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Resolve(_primary, "/v2/_cluster/_read-map"));
            if (!string.IsNullOrWhiteSpace(_options.AuthToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AuthToken);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(_options.HealthTimeout);
            using var response = await _httpClient.SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return map;
            }

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false), default, deadline.Token)
                .ConfigureAwait(false);
            var root = json.RootElement;
            if (root.TryGetProperty("from", out var from) && from.GetString() == "reader")
            {
                return map;
            }

            var nodes = root.GetProperty("nodes").EnumerateArray().Select(n => new ReadMapNodeView(
                n.GetProperty("api").GetString()!,
                n.GetProperty("readable").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetBoolean(), StringComparer.OrdinalIgnoreCase),
                n.GetProperty("load").GetInt32())).ToList();
            var fresh = new ReadMapView(root.GetProperty("version").GetInt64(), root.GetProperty("mode").GetString()!, nodes);
            _map = fresh;
            return fresh;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            return map;
        }
    }

    private static string? Database(string endpoint)
    {
        var match = DatabaseOf.Match(endpoint);
        return match.Success ? Uri.UnescapeDataString(match.Groups[1].Value) : null;
    }

    /// <summary>Where a read may go and how stale it may be (spec 004 R1).</summary>
    private sealed record ReadRoute(StowReadFrom? From, TimeSpan? MaxLag);

    private sealed record ReadMapNodeView(string Api, IReadOnlyDictionary<string, bool> Readable, int Load);

    private sealed record ReadMapView(long Version, string Mode, IReadOnlyList<ReadMapNodeView> Nodes);

    private sealed class Restore(Action restore) : IDisposable
    {
        private Action? _restore = restore;

        public void Dispose() => Interlocked.Exchange(ref _restore, null)?.Invoke();
    }

    /// <summary>One node, as 009 made the client: reads retried on a transient answer, writes sent once.</summary>
    private async Task<StowResult<T>> SendToAsync<T>(
        string node,
        HttpMethod method,
        string endpoint,
        StowRequestKind kind,
        object? body,
        long? ifMatchRevision,
        CancellationToken ct,
        ReadRoute? route = null)
    {
        var uri = Resolve(node, endpoint);
        var content = body as HttpContent;
        var bytes = content is null ? Bytes(body) : null;
        var key = kind == StowRequestKind.Write ? Guid.CreateVersion7().ToString() : null;

        // In a cluster the walk is the retry: a lost node is not asked again and again first.
        var attempts = kind == StowRequestKind.Read && content is null && !Clustered ? Math.Max(0, _options.MaxRetries) + 1 : 1;

        for (var attempt = 1; ; attempt++)
        {
            using var request = Request(method, uri, content, bytes, key, ifMatchRevision, route);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.Timeout);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested && !timeout.IsCancellationRequested && ex.InnerException is TimeoutException)
            {
                // The connect timeout (spec 003 R10.2): no connection was made, so nothing was sent.
                if (attempt < attempts)
                {
                    await DelayAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                throw new StowConnectionException(
                    $"Failed to connect to StowDB at '{node}' within {_options.HealthTimeout.TotalSeconds} s."
                    + (kind == StowRequestKind.Write ? " The write was not sent." : ""), ex);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                var timedOut = new TimeoutException($"No answer within {_options.Timeout.TotalSeconds}s.", ex);
                if (kind == StowRequestKind.Write)
                {
                    throw new StowOutcomeUnknownException(method, endpoint, key!, timedOut);
                }

                if (attempt < attempts)
                {
                    await DelayAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                throw new StowTimeoutException($"Request to '{endpoint}' timed out after {_options.Timeout.TotalSeconds}s.", timedOut);
            }
            catch (HttpRequestException ex)
            {
                if (kind == StowRequestKind.Write && !NeverSent(ex))
                {
                    throw new StowOutcomeUnknownException(method, endpoint, key!, ex);
                }

                if (attempt < attempts)
                {
                    await DelayAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                throw new StowConnectionException(
                    $"Failed to connect to StowDB at '{node}': {ex.Message}"
                    + (kind == StowRequestKind.Write ? " The write was not sent." : ""), ex);
            }

            using (response)
            {
                if (response.Headers.TryGetValues(EpochHeader, out var epochs)
                    && long.TryParse(epochs.FirstOrDefault(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var epoch))
                {
                    RaiseEpoch(epoch);
                }

                if (response.Headers.TryGetValues(ReadMapHeader, out var maps)
                    && long.TryParse(maps.FirstOrDefault(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seen))
                {
                    var known = Interlocked.Read(ref _mapSeen);
                    while (seen > known && Interlocked.CompareExchange(ref _mapSeen, seen, known) != known)
                    {
                        known = Interlocked.Read(ref _mapSeen);
                    }
                }

                if (attempt < attempts && IsTransient(response.StatusCode))
                {
                    await DelayAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                var result = await ReadAsync<T>(response, endpoint, ct).ConfigureAwait(false);
                if (response.Headers.TryGetValues("Stow-Node", out var nodes))
                {
                    result = result with
                    {
                        Node = nodes.FirstOrDefault(),
                        Lag = response.Headers.TryGetValues("Stow-Lag", out var lags)
                            && long.TryParse(lags.FirstOrDefault(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms)
                                ? TimeSpan.FromMilliseconds(ms)
                                : null,
                    };
                }

                return result;
            }
        }
    }

    private static Uri Resolve(string node, string endpoint)
    {
        if (Uri.TryCreate(endpoint, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            return absolute;
        }

        var baseUrl = node.EndsWith('/') ? node : node + "/";
        return new Uri(new Uri(baseUrl), endpoint.TrimStart('/'));
    }

    // ---- the cluster (spec 003 R5.1, R5.2, R10) ----

    /// <summary>R10.2: once, the cluster's W from <c>_capabilities</c>; a health timeout above it is refused.</summary>
    private async Task CheckClusterAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _clusterChecked) != 0)
        {
            return;
        }

        foreach (var node in _roster)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(_options.HealthTimeout);
                using var response = await _httpClient.GetAsync(Resolve(node, "/v2/_capabilities"), deadline.Token).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false), default, deadline.Token)
                    .ConfigureAwait(false);
                if (json.RootElement.TryGetProperty("cluster", out var cluster)
                    && cluster.TryGetProperty("willingAfterSeconds", out var w)
                    && _options.HealthTimeout.TotalSeconds > w.GetDouble())
                {
                    throw new InvalidOperationException(
                        $"The client's health timeout ({_options.HealthTimeout.TotalSeconds} s) is above the cluster's W ({w.GetDouble()} s): "
                        + "a standby could take over while the client still waits on the primary. Set HealthTimeout to W or less.");
                }

                Volatile.Write(ref _clusterChecked, 1);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                // That node is not answering: the next one is asked.
            }
        }
    }

    /// <summary>
    /// R5.2: asks each node in priority order to <c>_elect</c>, until one is or becomes primary, or names one. One walk at a
    /// time: a request that finds the primary already moved on does not walk again. Gives up at the request's deadline.
    /// </summary>
    private async Task WalkAsync(string lost, CancellationToken ct)
    {
        await _walk.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_primary != lost)
            {
                return;
            }

            var deadline = DateTime.UtcNow + _options.Timeout;
            var delay = TimeSpan.FromMilliseconds(250);
            var answers = new string[_roster.Count];
            while (true)
            {
                for (var i = 0; i < _roster.Count; i++)
                {
                    var (answer, epoch, primary, reason) = await ElectAsync(_roster[i], lost, ct).ConfigureAwait(false);
                    answers[i] = $"{_roster[i]}: {answer ?? "no answer"}" + (reason is null ? "" : $" ({reason})");
                    if (answer is "primary" or "promoted" && epoch >= Epoch && Adopt(primary ?? _roster[i], epoch, force: true))
                    {
                        return;
                    }

                    if (answer == "follow" && primary is not null && epoch >= Epoch && Adopt(primary, epoch, force: true))
                    {
                        return;
                    }
                }

                if (DateTime.UtcNow + delay > deadline)
                {
                    throw new StowNotAppliedException(
                        $"No primary was found by the request's deadline; the request was not sent. The nodes answered: {string.Join("; ", answers)}.",
                        lost, null, Epoch);
                }

                await Task.Delay(delay, ct).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TimeSpan.FromSeconds(2).Ticks));
            }
        }
        finally
        {
            _walk.Release();
        }
    }

    private async Task<(string? Answer, long Epoch, string? Primary, string? Reason)> ElectAsync(string node, string lost, CancellationToken ct)
    {
        try
        {
            var body = new MemoryStream();
            using (var writer = new Utf8JsonWriter(body))
            {
                writer.WriteStartObject();
                writer.WriteString("lost", lost);
                writer.WriteNumber("epoch", Epoch);
                writer.WriteEndObject();
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, Resolve(node, "/v2/_cluster/_elect"))
            {
                Content = new ByteArrayContent(body.ToArray()),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            if (!string.IsNullOrWhiteSpace(_options.AuthToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AuthToken);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(_options.HealthTimeout);
            using var response = await _httpClient.SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, 0, null, $"HTTP {(int)response.StatusCode}");
            }

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false), default, deadline.Token)
                .ConfigureAwait(false);
            var root = json.RootElement;
            return (
                root.GetProperty("answer").GetString(),
                root.GetProperty("epoch").GetInt64(),
                root.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null,
                root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException && !ct.IsCancellationRequested)
        {
            return (null, 0, null, null);
        }
    }

    /// <summary>Takes <paramref name="url"/> as the primary at <paramref name="epoch"/>; false when it is not new.</summary>
    private bool Adopt(string url, long epoch, bool force = false)
    {
        var node = _roster.FirstOrDefault(r => SameNode(r, url)) ?? url;
        RaiseEpoch(epoch);
        var previous = _primary;
        if (SameNode(previous, node))
        {
            return force;
        }

        _primary = node;
        PrimaryChanged?.Invoke(this, new StowPrimaryChangedEventArgs(previous, node, Epoch));
        return true;
    }

    private void RaiseEpoch(long epoch)
    {
        var seen = Interlocked.Read(ref _epoch);
        while (epoch > seen)
        {
            var was = Interlocked.CompareExchange(ref _epoch, epoch, seen);
            if (was == seen)
            {
                return;
            }

            seen = was;
        }
    }

    private static bool SameNode(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y)
            ? Uri.Compare(x, y, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
            : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private byte[]? Bytes(object? body) => body switch
    {
        null => null,
        byte[] raw => raw,
        string json => Encoding.UTF8.GetBytes(json),
        _ => JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), _jsonOptions),
    };

    private HttpRequestMessage Request(HttpMethod method, Uri uri, HttpContent? content, byte[]? bytes, string? key, long? ifMatchRevision, ReadRoute? route)
    {
        var request = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrWhiteSpace(_options.AuthToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AuthToken);
        }

        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation(IdempotencyHeader, key);
        }

        // Spec 004 R1: where a read may go, and how stale it may be.
        if (route?.From is { } from)
        {
            request.Headers.TryAddWithoutValidation(ReadFromHeader, from == StowReadFrom.Any ? "any" : "primary");
        }

        if (route?.MaxLag is { } maxLag)
        {
            request.Headers.TryAddWithoutValidation(MaxLagHeader, ((long)maxLag.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // Spec 003 R10.3: a node behind the epoch the client has seen refuses the request before it runs.
        if ((Clustered || _options.ReadOnly) && Epoch > 0)
        {
            request.Headers.TryAddWithoutValidation(EpochHeader, Epoch.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (ifMatchRevision.HasValue)
        {
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatchRevision.Value}\"");
        }

        if (content is not null)
        {
            request.Content = content;
        }
        else if (bytes is not null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        return request;
    }

    /// <summary>A connection that was never made means the request was never sent, so a write was not applied.</summary>
    private static bool NeverSent(HttpRequestException ex) =>
        ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError;

    private bool IsTransient(HttpStatusCode status) => IsTransientStatus(status) && !(Clustered && status == HttpStatusCode.ServiceUnavailable);

    private static bool IsTransientStatus(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or (HttpStatusCode)429 or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private Task DelayAsync(int attempt, CancellationToken ct)
    {
        // Exponential backoff with full jitter.
        var ceiling = Math.Min(_options.MaxRetryDelay.TotalMilliseconds, _options.BaseRetryDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
        return Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * ceiling), ct);
    }

    private async Task<StowResult<T>> ReadAsync<T>(HttpResponseMessage response, string endpoint, CancellationToken ct)
    {
        var revision = Revision(response);

        if (response.IsSuccessStatusCode)
        {
            if (typeof(T) == typeof(byte[]))
            {
                var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                return StowResult<T>.Success((T)(object)bytes, revision);
            }

            if (typeof(T) == typeof(string))
            {
                var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return StowResult<T>.Success((T)(object)text, revision);
            }

            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return StowResult<T>.Success(default!, revision);
            }

            try
            {
                var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                var value = await JsonSerializer.DeserializeAsync<T>(stream, _jsonOptions, ct).ConfigureAwait(false);
                return StowResult<T>.Success(value!, revision);
            }
            catch (JsonException ex)
            {
                throw new StowProtocolException($"Failed to deserialize server response from '{endpoint}' into '{typeof(T).Name}': {ex.Message}", ex);
            }
        }

        var error = await ErrorAsync(response, ct).ConfigureAwait(false);

        // Spec 231: typed, so a caller can tell a bad credential from a role that is too low.
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new StowUnauthenticatedException(error);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            throw new StowForbiddenException(error);
        }

        if ((int)response.StatusCode >= 500)
        {
            throw new StowServerException(error);
        }

        // Domain outcomes: 400, 404, 409, 412, 422
        return StowResult<T>.Failure(error);
    }

    private static long? Revision(HttpResponseMessage response) =>
        long.TryParse(response.Headers.ETag?.Tag?.Trim('"'), out var revision) ? revision : null;

    /// <summary>
    /// The error exactly as the server sent it (spec 009 R1.1). With no body, or one that is not the protocol's envelope,
    /// the code stays empty and <see cref="StowErrorDetails.ServerSent"/> false: no code is invented (R1.2).
    /// </summary>
    private async Task<StowErrorDetails> ErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                var sent = JsonSerializer.Deserialize<StowErrorDetails>(text, _jsonOptions);
                if (sent is not null && !string.IsNullOrEmpty(sent.Code))
                {
                    return sent with { StatusCode = status, ServerSent = true };
                }
            }
            catch (JsonException)
            {
                // Not the protocol's envelope: reported as such below.
            }
        }

        var said = string.IsNullOrWhiteSpace(text) ? "with no body" : "with a body that is not a StowDB error";
        return new StowErrorDetails("", $"HTTP {status} {response.ReasonPhrase} {said}.", statusCode: status) { ServerSent = false };
    }

    public void Dispose()
    {
        _disposed = true;
        if (_disposeClient)
        {
            _httpClient.Dispose();
        }
    }
}

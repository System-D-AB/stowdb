using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Stow.Client;
using Vaxel;

namespace Stow.Explorer.Services;

/// <summary>
/// A request to watch an index on a stow_box until its build reaches <c>Ready</c> (spec 007-0 D8), on behalf of
/// one principal: its pushes reach that principal's connections only.
/// </summary>
public sealed record IndexWatchRequest(string Principal, string ServerUrl, string Token, string Db, string Box, string IndexName)
{
    public string Key => $"{Principal}|{ServerUrl}|{Db}|{Box}|{IndexName}";
}

/// <summary>
/// One observed state of an index build, pushed over <c>vx-sse</c> via <see cref="IPushChannel.From{T}"/>.
/// </summary>
public sealed record IndexStateChange(string Db, string Box, string IndexName, string State, string Answers);

/// <summary>
/// Watches building indexes on the server and pushes <c>#ix-state-{name}</c> and <c>#ix-answers-{name}</c> patches
/// over <c>/_vaxel/stream</c> using Vaxel 2.0's <see cref="IBus{T}"/> and <see cref="IPushChannel.From{T}"/>
/// pipeline (spec 007-0 D8). One pipeline per principal, scoped <see cref="PushScope.User"/>, so nobody sees the
/// index names of a database they did not open. Idle when no index is building; never uses a client timer.
/// </summary>
public sealed class IndexBuildWatcher : BackgroundService
{
    private readonly IBus<IndexWatchRequest> _bus;
    private readonly IPushChannel _push;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ConcurrentDictionary<string, IndexWatchRequest> _active = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _pipelines = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, StowClient> _connections = new(StringComparer.Ordinal);

    public IndexBuildWatcher(IBus<IndexWatchRequest> bus, IPushChannel push, IHttpClientFactory httpFactory)
    {
        _bus = bus;
        _push = push;
        _httpFactory = httpFactory;
    }

    private StowClient Connection(string serverUrl, string token) =>
        _connections.GetOrAdd($"{serverUrl}|{token}", _ => new StowClient(
            new StowClientOptions { BaseUrl = serverUrl, AuthToken = token, Timeout = TimeSpan.FromSeconds(15), MaxRetries = 1 },
            _httpFactory.CreateClient()));

    public Task WatchAsync(string principal, string? serverUrl, string? token, string db, string box, string indexName, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(serverUrl) || string.IsNullOrEmpty(token))
        {
            return Task.CompletedTask;
        }

        var req = new IndexWatchRequest(principal, serverUrl, token, db, box, indexName);
        _active[req.Key] = req;
        return _bus.PublishAsync(req, ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var req in _bus.Subscribe(stoppingToken))
        {
            // One pipeline per principal; a request while theirs runs is picked up by its next poll.
            if (_pipelines.TryGetValue(req.Principal, out var running) && !running.IsCompleted)
            {
                continue;
            }

            _pipelines[req.Principal] = RunAsync(req.Principal, stoppingToken);
        }
    }

    private Task RunAsync(string principal, CancellationToken ct) =>
        _push
            .From(PollActiveAsync(principal, ct))
            .DistinctUntilChanged(e => (e.Db, e.Box, e.IndexName, e.State, e.Answers))
            .Throttle(TimeSpan.FromMilliseconds(500))
            .Select(async (e, composer, ct2) =>
            {
                var badgeHtml = await composer.PartialAsync("_IndexStateBadge", e.State);
                var answersHtml = await composer.PartialAsync("_IndexAnswers", e.Answers);
                return Patch.Ok()
                    .Replace($"#ix-state-{e.IndexName}", badgeHtml)
                    .Replace($"#ix-answers-{e.IndexName}", answersHtml);
            })
            .To(PushScope.User(principal), ct);

    private async IAsyncEnumerable<IndexStateChange> PollActiveAsync(string principal, [EnumeratorCancellation] CancellationToken ct)
    {
        var attempts = new Dictionary<string, int>(StringComparer.Ordinal);

        while (!ct.IsCancellationRequested)
        {
            var mine = _active.Values.Where(r => r.Principal == principal).ToList();
            if (mine.Count == 0)
            {
                yield break;
            }

            foreach (var group in mine.GroupBy(r => (r.ServerUrl, r.Token, r.Db, r.Box)))
            {
                var (serverUrl, token, db, box) = group.Key;
                var stowBox = Connection(serverUrl, token).GetDatabase(db).Box<JsonElement>(box);
                var indexesRes = await stowBox.ListIndexesAsync(ct);
                var queryableRes = await stowBox.GetQueryableAsync(ct);

                if (!indexesRes.IsSuccess || indexesRes.Value is null)
                {
                    foreach (var item in group)
                    {
                        _active.TryRemove(item.Key, out _);
                    }
                    continue;
                }

                foreach (var item in group)
                {
                    var match = indexesRes.Value.FirstOrDefault(i => string.Equals(i.Name, item.IndexName, StringComparison.Ordinal));
                    if (match is null)
                    {
                        _active.TryRemove(item.Key, out _);
                        continue;
                    }

                    var state = match.State.ToString();
                    var ready = state.Equals("Ready", StringComparison.OrdinalIgnoreCase);
                    var lead = match.Fields.FirstOrDefault();
                    var qField = queryableRes.IsSuccess && queryableRes.Value is not null
                        ? queryableRes.Value.Fields.FirstOrDefault(f => string.Equals(f.Path, lead, StringComparison.Ordinal))
                        : null;
                    var answers = qField is null
                        ? (ready ? "—" : "waits for the build")
                        : string.Join(", ", qField.SupportedOperators);

                    yield return new IndexStateChange(db, box, item.IndexName, state, answers);

                    var tries = attempts.GetValueOrDefault(item.Key) + 1;
                    attempts[item.Key] = tries;
                    if (ready || tries >= 60)
                    {
                        _active.TryRemove(item.Key, out _);
                    }
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }
}

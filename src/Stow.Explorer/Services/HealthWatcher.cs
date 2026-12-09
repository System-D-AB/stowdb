using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Stow.Client;
using Vaxel;

namespace Stow.Explorer.Services;

/// <summary>A principal looking at the Operations pane wants the server's health kept current.</summary>
public sealed record HealthWatchRequest(string Principal, string ServerUrl, string Token);

/// <summary>One reading of <c>/health/live</c> and <c>/health/ready</c>.</summary>
public sealed record HealthReading(bool Live, bool Ready);

/// <summary>
/// Keeps the Operations pane's two health labels current over <c>/_vaxel/stream</c>: a pipeline per principal
/// samples the server every five seconds and pushes <c>#health-live</c> and <c>#health-ready</c> only when a
/// reading changes. Vaxel stops the pipeline when the principal's stream closes (the pane left, or the tab).
/// </summary>
public sealed class HealthWatcher : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(30);

    private readonly IBus<HealthWatchRequest> _bus;
    private readonly IPushChannel _push;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ConcurrentDictionary<string, Task> _pipelines = new(StringComparer.Ordinal);

    public HealthWatcher(IBus<HealthWatchRequest> bus, IPushChannel push, IHttpClientFactory httpFactory)
    {
        _bus = bus;
        _push = push;
        _httpFactory = httpFactory;
    }

    public Task WatchAsync(string principal, string? serverUrl, string? token, CancellationToken ct = default) =>
        string.IsNullOrEmpty(serverUrl) || string.IsNullOrEmpty(token)
            ? Task.CompletedTask
            : _bus.PublishAsync(new HealthWatchRequest(principal, serverUrl, token), ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var req in _bus.Subscribe(stoppingToken))
        {
            if (_pipelines.TryGetValue(req.Principal, out var running) && !running.IsCompleted)
            {
                continue;
            }

            _pipelines[req.Principal] = _push
                .From(ReadAsync(req, stoppingToken))
                .DistinctUntilChanged()
                .Select(async (h, composer, ct) => Patch.Ok()
                    .Replace("#health-live", await composer.PartialAsync("_HealthLabel", (h.Live, "live", "not answering")))
                    .Replace("#health-ready", await composer.PartialAsync("_HealthLabel", (h.Ready, "ready", "not ready"))))
                .To(PushScope.User(req.Principal), stoppingToken);
        }
    }

    private async IAsyncEnumerable<HealthReading> ReadAsync(HealthWatchRequest req, [EnumeratorCancellation] CancellationToken ct)
    {
        var admin = new StowClient(
            new StowClientOptions { BaseUrl = req.ServerUrl, AuthToken = req.Token, Timeout = TimeSpan.FromSeconds(4), MaxRetries = 0 },
            _httpFactory.CreateClient()).Admin;
        var until = DateTimeOffset.UtcNow + Longest;

        while (!ct.IsCancellationRequested && DateTimeOffset.UtcNow < until)
        {
            bool live, ready;
            try { live = (await admin.GetHealthLiveAsync(ct)).IsSuccess; } catch (Exception ex) when (ex is not OperationCanceledException) { live = false; }
            try { ready = (await admin.GetHealthReadyAsync(ct)).IsSuccess; } catch (Exception ex) when (ex is not OperationCanceledException) { ready = false; }
            yield return new HealthReading(live, ready);
            await Task.Delay(Interval, ct);
        }
    }
}

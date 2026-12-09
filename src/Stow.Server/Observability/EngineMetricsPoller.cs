using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stow.Engine;
using Stow.Server.Hosting;

namespace Stow.Server.Observability;

/// <summary>
/// Copies the engine's status (SystemD.Crystal's <c>StoreStatus</c>, 235 R10) into <see cref="StowMeter"/> each
/// interval, and logs when the engine starts or stops holding writes back. Health is "engine is open".
/// </summary>
[OperationalHostedService]
public sealed class EngineMetricsPoller : BackgroundService
{
    private readonly IStowEngine _engine;
    private readonly StowMeter _meter;
    private readonly ObservabilityOptions _options;
    private ILogger<EngineMetricsPoller> _logger;
    private readonly IStowEngineMetrics _metrics;

    public bool IsHealthy => _engine?.IsOpen ?? false;

    public EngineMetricsPoller(
        IStowEngine engine,
        StowMeter meter,
        ObservabilityOptions options,
        ILogger<EngineMetricsPoller> logger = null,
        IStowEngineMetrics metrics = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _metrics = metrics;
        _meter = meter ?? throw new ArgumentNullException(nameof(meter));
        _options = options ?? new ObservabilityOptions();
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.MetricsPollIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                PollOnce();
                await PollMetricsAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Failed to poll engine metrics");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// The poller is built before the host (the health check needs it), so the host's logger is attached once the
    /// app exists (235 D5: without it, the stall transitions were never logged).
    /// </summary>
    internal void AttachLogger(ILogger<EngineMetricsPoller> logger) => _logger ??= logger;

    public void PollOnce()
    {
        _ = _meter;
    }

    /// <summary>
    /// 229 H1. Fills the storage gauges from an engine that reports them (<see cref="IStowEngineMetrics"/>).
    /// An engine that does not leaves them at zero, as before.
    /// </summary>
    public async Task PollMetricsAsync(CancellationToken cancellationToken)
    {
        if (_metrics == null)
        {
            return;
        }

        var report = await _metrics.ReadMetricsAsync(cancellationToken);
        var snapshot = _meter.Snapshot;
        snapshot.BlockCacheUsageBytes = report.BlockCacheUsageBytes;
        snapshot.BlockCacheCapacityBytes = report.BlockCacheCapacityBytes;
        snapshot.SstFilesTotalBytes = report.SstFilesTotalBytes;
        snapshot.SstFilesLiveBytes = report.SstFilesLiveBytes;
        snapshot.CompactionPending = report.CompactionPending;
        snapshot.MemtableActiveBytes = report.MemtableActiveBytes;
        snapshot.WriteIsStopped = report.WriteStopped ? 1 : 0;
        snapshot.WriteDelayedRate = report.WriteDelayedRate;
        snapshot.EstimateNumKeys = report.EstimateNumKeys;
        for (var level = 0; level < snapshot.LevelFiles.Length && level < report.LevelFiles.Length; level++)
        {
            snapshot.LevelFiles[level] = report.LevelFiles[level];
        }

        LogStallTransitions(report);
    }

    private bool _writesStopped;
    private bool _writesDelayed;

    /// <summary>
    /// 235 D5: one log line when the engine begins to stop or slow writes, and one when it lets them go, so a stall is
    /// visible in the log as it starts and ends, not only on a dashboard.
    /// </summary>
    private void LogStallTransitions(EngineMetrics report)
    {
        if (report.WriteStopped != _writesStopped)
        {
            _writesStopped = report.WriteStopped;
            if (_writesStopped)
            {
                _logger?.LogWarning(
                    "The storage engine has stopped writes (memtables or level-0 files over their limit) and holds them until compaction catches up. Pending compaction: {PendingBytes} bytes; level-0 files: {Level0Files}.",
                    report.CompactionPending, report.LevelFiles.Length > 0 ? report.LevelFiles[0] : 0);
            }
            else
            {
                _logger?.LogInformation("The storage engine accepts writes again.");
            }
        }

        var delayed = report.WriteDelayedRate > 0;
        if (delayed != _writesDelayed)
        {
            _writesDelayed = delayed;
            if (delayed)
            {
                _logger?.LogWarning(
                    "The storage engine is slowing writes to {DelayedRate} bytes/s while compaction catches up. Pending compaction: {PendingBytes} bytes.",
                    report.WriteDelayedRate, report.CompactionPending);
            }
            else
            {
                _logger?.LogInformation("The storage engine no longer slows writes.");
            }
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading;

namespace Stow.Server.Observability;

/// <summary>
/// Container for cached engine metrics snapshot updated by EngineMetricsPoller (R2.2, R2.3).
/// </summary>
public sealed class EngineMetricsSnapshot
{
    public long BlockCacheUsageBytes { get; set; }
    public long BlockCacheCapacityBytes { get; set; }
    public long SstFilesTotalBytes { get; set; }
    public long SstFilesLiveBytes { get; set; }
    public long CompactionPending { get; set; }
    public long MemtableActiveBytes { get; set; }
    public long WriteIsStopped { get; set; }
    public long WriteDelayedRate { get; set; }
    public long EstimateNumKeys { get; set; }
    public int[] LevelFiles { get; set; } = new int[7];

    public ConcurrentDictionary<string, long> BoxDocumentCounts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentDictionary<(string Box, string Index), double> IndexBuildProgress { get; } = new();
}

/// <summary>
/// Metric definitions for StowDB using System.Diagnostics.Metrics (R3.4, R9.1).
/// </summary>
public sealed class StowMeter : IDisposable
{
    public const string MeterName = "Stow";
    public static readonly Meter Meter = new(MeterName, "1.0.0");

    // Request metrics (R3.1)
    public static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>(
        "stow.request.duration_seconds",
        "s",
        "Duration of HTTP requests in seconds.");

    public static readonly Counter<long> RequestsTotal = Meter.CreateCounter<long>(
        "stow.request.total",
        "{request}",
        "Total number of HTTP requests processed.");

    public static readonly Counter<long> RequestErrorsTotal = Meter.CreateCounter<long>(
        "stow.request.errors_total",
        "{error}",
        "Total number of request errors.");

    public static readonly UpDownCounter<long> RequestsInFlight = Meter.CreateUpDownCounter<long>(
        "stow.request.in_flight",
        "{request}",
        "Number of currently active requests.");

    private readonly EngineMetricsSnapshot _snapshot = new();
    private readonly ObservableGauge<long> _blockCacheUsage;
    private readonly ObservableGauge<long> _blockCacheCapacity;
    private readonly ObservableGauge<long> _sstFilesTotal;
    private readonly ObservableGauge<long> _sstFilesLive;
    private readonly ObservableGauge<long> _compactionPending;
    private readonly ObservableGauge<long> _memtableActive;
    private readonly ObservableGauge<long> _writeIsStopped;
    private readonly ObservableGauge<long> _writeDelayedRate;
    private readonly ObservableGauge<long> _estimateKeys;
    private readonly ObservableGauge<long> _boxDocuments;
    private readonly ObservableGauge<double> _indexProgress;

    public EngineMetricsSnapshot Snapshot => _snapshot;

    public StowMeter()
    {
        _blockCacheUsage = Meter.CreateObservableGauge("stow.engine.block_cache.usage_bytes", () => _snapshot.BlockCacheUsageBytes, "By", "Block cache usage in bytes.");
        _blockCacheCapacity = Meter.CreateObservableGauge("stow.engine.block_cache.capacity_bytes", () => _snapshot.BlockCacheCapacityBytes, "By", "Block cache capacity in bytes.");
        _sstFilesTotal = Meter.CreateObservableGauge("stow.engine.sst_files.total_bytes", () => _snapshot.SstFilesTotalBytes, "By", "Total size of SST files.");
        _sstFilesLive = Meter.CreateObservableGauge("stow.engine.sst_files.live_bytes", () => _snapshot.SstFilesLiveBytes, "By", "Live size of SST files.");
        _compactionPending = Meter.CreateObservableGauge("stow.engine.compaction.pending_bytes", () => _snapshot.CompactionPending, "By", "Bytes compaction estimates it must rewrite, summed over the open databases.");
        _memtableActive = Meter.CreateObservableGauge("stow.engine.memtable.active_bytes", () => _snapshot.MemtableActiveBytes, "By", "Current active memtable size in bytes.");
        _writeIsStopped = Meter.CreateObservableGauge("stow.engine.write.is_stopped", () => _snapshot.WriteIsStopped, "1", "Write stall stop flag (1 if stopped).");
        _writeDelayedRate = Meter.CreateObservableGauge("stow.engine.write.delayed_rate", () => _snapshot.WriteDelayedRate, "By/s", "Delayed write rate.");
        _estimateKeys = Meter.CreateObservableGauge("stow.engine.estimate.num_keys", () => _snapshot.EstimateNumKeys, "{key}", "Estimated total number of keys.");

        _boxDocuments = Meter.CreateObservableGauge("stow.box.documents", () =>
        {
            var measurements = new List<Measurement<long>>();
            foreach (var kvp in _snapshot.BoxDocumentCounts)
            {
                measurements.Add(new Measurement<long>(kvp.Value, new KeyValuePair<string, object>("box", kvp.Key)));
            }
            return measurements;
        }, "{document}", "Document count per box.");

        _indexProgress = Meter.CreateObservableGauge("stow.index.build_progress", () =>
        {
            var measurements = new List<Measurement<double>>();
            foreach (var kvp in _snapshot.IndexBuildProgress)
            {
                measurements.Add(new Measurement<double>(kvp.Value,
                    new KeyValuePair<string, object>("box", kvp.Key.Box),
                    new KeyValuePair<string, object>("index", kvp.Key.Index)));
            }
            return measurements;
        }, "1", "Index build progress (0.0 - 1.0).");
    }

    public void Dispose()
    {
    }
}

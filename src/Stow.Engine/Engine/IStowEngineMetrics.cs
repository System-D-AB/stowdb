using System.Threading;
using System.Threading.Tasks;

namespace Stow.Engine;

/// <summary>Storage-engine gauges, summed over every open database.</summary>
public sealed record EngineMetrics(
    long BlockCacheUsageBytes,
    long BlockCacheCapacityBytes,
    long SstFilesTotalBytes,
    long SstFilesLiveBytes,
    long CompactionPending,
    long MemtableActiveBytes,
    bool WriteStopped,
    long WriteDelayedRate,
    long EstimateNumKeys,
    int[] LevelFiles);

/// <summary>
/// An engine that can report storage gauges opts in by implementing this beside <see cref="IStowEngine"/>; the
/// server checks with <c>engine as IStowEngineMetrics</c>, so <see cref="IStowEngine"/> itself does not change.
/// An engine that does not implement it reports nothing, as before.
/// </summary>
public interface IStowEngineMetrics
{
    Task<EngineMetrics> ReadMetricsAsync(CancellationToken cancellationToken = default);
}

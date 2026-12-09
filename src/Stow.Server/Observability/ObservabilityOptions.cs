using System;

namespace Stow.Server.Observability;

/// <summary>
/// Profiler mode for slow operations (R6.4).
/// </summary>
public enum ProfilerMode
{
    Off = 0,
    Slow = 1,
    Sample = 2,
    All = 3
}

/// <summary>
/// Configuration options for Observability (R9.3).
/// </summary>
public sealed class ObservabilityOptions
{
    public int MetricsPollIntervalSeconds { get; set; } = 5;
    public double SlowOpsThresholdMs { get; set; } = 100.0;
    public ProfilerMode SlowOpsMode { get; set; } = ProfilerMode.Slow;
    public int SlowOpsCapacity { get; set; } = 1000;
    public int SlowOpsSampleRate { get; set; } = 10;
}

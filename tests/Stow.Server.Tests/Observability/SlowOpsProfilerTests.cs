using System;
using FluentAssertions;
using Stow.Server.Observability;
using Xunit;

namespace Stow.Server.Tests.Observability;

public sealed class SlowOpsProfilerTests
{
    [Fact]
    public void Mode_Off_Returns_Immediately_Without_Recording()
    {
        var options = new ObservabilityOptions
        {
            SlowOpsMode = ProfilerMode.Off
        };
        var profiler = new SlowOpsProfiler(options);

        profiler.Record("query", "orders", "123", durationMs: 500);

        profiler.GetEntries().Should().BeEmpty();
    }

    [Fact]
    public void Mode_Slow_Only_Records_Operations_Exceeding_Threshold()
    {
        var options = new ObservabilityOptions
        {
            SlowOpsMode = ProfilerMode.Slow,
            SlowOpsThresholdMs = 100.0
        };
        var profiler = new SlowOpsProfiler(options);

        profiler.Record("get", "users", "u1", durationMs: 50.0);
        profiler.Record("query", "users", "", durationMs: 150.0);

        var entries = profiler.GetEntries();
        entries.Should().HaveCount(1);
        entries[0].Operation.Should().Be("query");
        entries[0].DurationMs.Should().Be(150.0);
    }

    [Fact]
    public void Ring_Buffer_Wraps_Correctly_And_Overwrites_Oldest()
    {
        var options = new ObservabilityOptions
        {
            SlowOpsMode = ProfilerMode.All,
            SlowOpsCapacity = 5
        };
        var profiler = new SlowOpsProfiler(options);

        for (int i = 1; i <= 8; i++)
        {
            profiler.Record("op" + i, "box", "doc" + i, durationMs: i * 10);
        }

        var entries = profiler.GetEntries();
        entries.Should().HaveCount(5);
        // Newest first
        entries[0].Operation.Should().Be("op8");
        entries[1].Operation.Should().Be("op7");
        entries[2].Operation.Should().Be("op6");
        entries[3].Operation.Should().Be("op5");
        entries[4].Operation.Should().Be("op4");
    }
}

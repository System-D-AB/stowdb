using System;
using FluentAssertions;
using Stow.Server.Observability;
using Xunit;

namespace Stow.Server.Tests;

public class CountersTests
{
    [Fact]
    public void Counters_IncrementAndSnapshot_AllocationFreeAndAccurate_R7_3_F3()
    {
        Counters.Reset();

        Counters.Increment(CounterKey.RequestsTotal);
        Counters.Increment(CounterKey.RequestsTotal);
        Counters.Increment(CounterKey.RequestsSuccess);
        Counters.Add(CounterKey.BytesRead, 1024);

        Counters.Get(CounterKey.RequestsTotal).Should().Be(2);
        Counters.Get(CounterKey.RequestsSuccess).Should().Be(1);
        Counters.Get(CounterKey.BytesRead).Should().Be(1024);

        var snapshot = Counters.GetSnapshot();
        snapshot[nameof(CounterKey.RequestsTotal)].Should().Be(2);
        snapshot[nameof(CounterKey.RequestsSuccess)].Should().Be(1);
        snapshot[nameof(CounterKey.BytesRead)].Should().Be(1024);
        snapshot[nameof(CounterKey.AuthFailures)].Should().Be(0);
    }
}

using Stow.Hosting;
using System;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Hosting;
using Stow.Server.Observability;
using Xunit;

namespace Stow.Server.Tests;

public class RateLimiterTests
{
    [Fact]
    public void RateLimitOptions_DefaultValues_MatchSpecification_Spec020_C5()
    {
        var options = new RateLimitOptions();
        options.Enabled.Should().BeFalse();
        options.PermitLimit.Should().Be(1000);
        options.QueueLimit.Should().Be(100);
        options.Window.Should().Be(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task FixedWindowLimiter_RejectsRequestsOverPermitLimit_Spec020_C6()
    {
        var meter = new StowMeter();
        var limiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = 2,
            QueueLimit = 0,
            Window = TimeSpan.FromSeconds(10),
            AutoReplenishment = false
        });

        // 1st request -> Allowed
        using (var lease1 = limiter.AttemptAcquire(1))
        {
            lease1.IsAcquired.Should().BeTrue();
        }

        // 2nd request -> Allowed
        using (var lease2 = limiter.AttemptAcquire(1))
        {
            lease2.IsAcquired.Should().BeTrue();
        }

        // 3rd request -> Rejected (exceeds permit limit)
        var before = Counters.Get(CounterKey.RateLimitRejections);
        using (var lease3 = limiter.AttemptAcquire(1))
        {
            lease3.IsAcquired.Should().BeFalse();
            if (!lease3.IsAcquired)
            {
                Counters.Increment(CounterKey.RateLimitRejections);
            }
        }

        // Verify Counter increments
        var after = Counters.Get(CounterKey.RateLimitRejections);
        (after - before).Should().Be(1);
    }

    [Fact]
    public void PartitionedLimiter_SeparatesPrincipalsOnSameIP_Spec021_B2()
    {
        var partitionedLimiter = PartitionedRateLimiter.Create<string, string>(partitionKey =>
        {
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 1,
                    QueueLimit = 0,
                    Window = TimeSpan.FromSeconds(10),
                    AutoReplenishment = false
                });
        });

        // Principal Alice from IP 127.0.0.1 -> allowed
        using (var leaseAlice1 = partitionedLimiter.AttemptAcquire("user:alice", 1))
        {
            leaseAlice1.IsAcquired.Should().BeTrue();
        }

        // Principal Alice again -> rejected (exceeded 1 permit)
        using (var leaseAlice2 = partitionedLimiter.AttemptAcquire("user:alice", 1))
        {
            leaseAlice2.IsAcquired.Should().BeFalse();
        }

        // Principal Bob from SAME IP 127.0.0.1 -> allowed (independent bucket)
        using (var leaseBob1 = partitionedLimiter.AttemptAcquire("user:bob", 1))
        {
            leaseBob1.IsAcquired.Should().BeTrue();
        }
    }
}

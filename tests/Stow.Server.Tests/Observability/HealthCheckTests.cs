using System;
using FluentAssertions;
using NSubstitute;
using Stow.Engine;
using Stow.Server.Observability;
using Xunit;

namespace Stow.Server.Tests.Observability;

public sealed class HealthCheckTests
{
    [Fact]
    public void Healthy_When_Engine_Is_Open_And_Poller_Is_Healthy()
    {
        var engine = Substitute.For<IStowEngine>();
        engine.IsOpen.Returns(true);

        var poller = new EngineMetricsPoller(engine, new StowMeter(), new ObservabilityOptions());
        var health = new StowHealthCheck(engine, poller);

        health.IsHealthy().Should().BeTrue();
    }

    [Fact]
    public void Unhealthy_When_Engine_Is_Closed()
    {
        var engine = Substitute.For<IStowEngine>();
        engine.IsOpen.Returns(false);

        var health = new StowHealthCheck(engine);
        health.IsHealthy().Should().BeFalse();
    }

    [Fact]
    public void Readiness_Is_Ready_When_Engine_Is_Open()
    {
        var engine = Substitute.For<IStowEngine>();
        engine.IsOpen.Returns(true);

        var health = new StowHealthCheck(engine);
        var readiness = new StowReadinessCheck(engine, health);

        var result = readiness.Check();
        result.IsReady.Should().BeTrue();
        result.Status.Should().Be("ready");
    }
}

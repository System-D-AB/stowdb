using System;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Hosting;
using Stow.Server.Hosting;
using Stow.Server.Services;
using Xunit;

namespace Stow.Server.Tests;

public class HostedServicesHygieneTests
{
    [Fact]
    public void BackgroundService_CalculatesLagAccurately()
    {
        var testService = new TestBackgroundService("TestApplier");
        testService.UpdateSequences(current: 10500, applied: 10000);

        testService.ServiceName.Should().Be("TestApplier");
        testService.CurrentSequence.Should().Be(10500);
        testService.AppliedSequence.Should().Be(10000);
        testService.Lag.Should().Be(500);
        testService.IsHealthy.Should().BeTrue();
    }

    [Fact]
    public void AllRegisteredHostedServices_MustHaveOperationalMarker_Spec021_B4()
    {
        // Spec 021 (B4): Structural hygiene test verifying every concrete IHostedService in Stow.Server
        // carries the [OperationalHostedService] marker proving it is an active operational service.
        var serverAssembly = typeof(StowServerApp).Assembly;
        var hostedServiceTypes = serverAssembly.GetTypes()
            .Where(t => typeof(IHostedService).IsAssignableFrom(t) && !t.IsAbstract && t.IsClass)
            .ToList();

        hostedServiceTypes.Should().NotBeEmpty();

        foreach (var type in hostedServiceTypes)
        {
            type.GetCustomAttribute<OperationalHostedServiceAttribute>()
                .Should().NotBeNull($"every hosted service in Stow.Server must be an operational service decorated with [OperationalHostedService], but {type.Name} was not.");
        }
    }

    private sealed class TestBackgroundService : StowBackgroundService
    {
        private readonly string _name;
        private long _currentSequence;
        private long _appliedSequence;

        public TestBackgroundService(string name) => _name = name;

        public override string ServiceName => _name;
        public override long CurrentSequence => System.Threading.Interlocked.Read(ref _currentSequence);
        public override long AppliedSequence => System.Threading.Interlocked.Read(ref _appliedSequence);

        public void UpdateSequences(long current, long applied)
        {
            System.Threading.Interlocked.Exchange(ref _currentSequence, current);
            System.Threading.Interlocked.Exchange(ref _appliedSequence, applied);
        }

        protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken stoppingToken)
        {
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }
}

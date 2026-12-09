using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Stow.Client;

/// <summary>What the startup step does when an index the model declares is there under its name with another definition.</summary>
public enum DifferencePolicy
{
    /// <summary>Fail the start, listing every difference. The default in <c>Production</c>.</summary>
    Stop,

    /// <summary>Log each difference and start. The default in every other environment.</summary>
    Warn,
}

/// <summary>The startup step's options (spec 013 R12.3, R12.4).</summary>
public sealed class StartupDeclareOptions
{
    /// <summary>Null takes the environment's default: <see cref="DifferencePolicy.Stop"/> in <c>Production</c>, <see cref="DifferencePolicy.Warn"/> elsewhere.</summary>
    public DifferencePolicy? OnDiffers { get; set; }

    /// <summary>On by default, so the application does not serve queries an index still building would refuse.</summary>
    public bool WaitUntilReady { get; set; } = true;

    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>One <c>.Declare(…)</c> on a database registration: the database's service key and the types.</summary>
internal sealed record StowDeclarationRegistration(string? Key, Func<IEnumerable<Type>> Types, StartupDeclareOptions Options);

public static class StowDatabaseBuilderExtensions
{
    /// <summary>
    /// Declares <paramref name="types"/> in this registration's database when the host starts, before it serves requests
    /// (spec 013 R12). Without a <c>.Declare</c>, nothing is declared.
    /// </summary>
    public static StowDatabaseBuilder Declare(this StowDatabaseBuilder builder, params Type[] types) =>
        builder.Declare((IEnumerable<Type>)types);

    public static StowDatabaseBuilder Declare(this StowDatabaseBuilder builder, IEnumerable<Type> types, Action<StartupDeclareOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(types);
        var list = types.ToList();
        return builder.Add(() => list, configure);
    }

    /// <summary>Declares every <c>[Box]</c> type in <paramref name="assembly"/> when the host starts (spec 013 R12.1).</summary>
    public static StowDatabaseBuilder Declare(this StowDatabaseBuilder builder, Assembly assembly, Action<StartupDeclareOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return builder.Add(() => Reconciler.BoxTypes(assembly), configure);
    }

    private static StowDatabaseBuilder Add(this StowDatabaseBuilder builder, Func<IEnumerable<Type>> types, Action<StartupDeclareOptions>? configure)
    {
        var options = new StartupDeclareOptions();
        configure?.Invoke(options);
        builder.Services.AddSingleton(new StowDeclarationRegistration(builder.Key, types, options));
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, StowDeclarationService>());
        return builder;
    }
}

/// <summary>
/// Spec 013 R12: runs each registration's declaration, in registration order, in <see cref="StartingAsync"/>, before
/// any hosted service starts, so before the application listens. A refusal or an index not ready fails the start; a
/// difference fails it or is logged, as the registration's policy says.
/// </summary>
internal sealed class StowDeclarationService(
    IServiceProvider services,
    IEnumerable<StowDeclarationRegistration> registrations,
    ILogger<StowDeclarationService>? logger = null,
    IHostEnvironment? environment = null) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        foreach (var registration in registrations)
        {
            var database = registration.Key is null
                ? services.GetRequiredService<IStowDatabase>()
                : services.GetRequiredKeyedService<IStowDatabase>(registration.Key);
            var report = await database.DeclareAsync(registration.Types(), new DeclareOptions
            {
                WaitUntilReady = registration.Options.WaitUntilReady,
                ReadyTimeout = registration.Options.ReadyTimeout,
            }, cancellationToken).ConfigureAwait(false);

            foreach (var item in report.Items)
            {
                logger?.LogInformation("StowDB declare {Database}: {Item}", report.Database, item);
            }

            if (report.Items.Any(i => i.Outcome is DeclarationOutcome.Refused or DeclarationOutcome.NotReady))
            {
                throw new StowDeclarationException(report);
            }

            var differs = report.Items.Where(i => i.Outcome == DeclarationOutcome.Differs).ToList();
            if (differs.Count == 0)
            {
                continue;
            }

            var policy = registration.Options.OnDiffers ?? (environment is null || environment.IsProduction() ? DifferencePolicy.Stop : DifferencePolicy.Warn);
            if (policy == DifferencePolicy.Stop)
            {
                throw new StowDeclarationException(report);
            }

            foreach (var item in differs)
            {
                logger?.LogWarning("StowDB declare {Database}: {Item}", report.Database, item);
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

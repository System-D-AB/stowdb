// Origin: Highway, src/Highway.Server.Host/HostFactory.cs (spec 002 design § 2). Changed: StowServerApp builds a
// WebApplication, so the factory opens the engine, makes the first admin token and hands both to it, and adds the
// logs, the service lifetimes and the shutdown window through its hook.
using System;
using System.Collections;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Stow.Engine;
using Stow.Hosting;
using Stow.Server.Auth;
using Stow.Server.Hosting;
using Stow.Storage.Crystal;

namespace Stow.Server.Host;

/// <summary>
/// A built server: the application to run, the engine under it and what the start found. Disposing it closes the
/// engine if the host's own shutdown did not, so a start that failed half-way still releases the directory lock.
/// </summary>
internal sealed class ServerHost : IAsyncDisposable
{
    private readonly EngineLifetime _lifetime;

    internal ServerHost(WebApplication app, EngineLifetime lifetime, StowServerOptions options, string? adminTokenFile)
    {
        App = app;
        _lifetime = lifetime;
        Options = options;
        AdminTokenFile = adminTokenFile;
    }

    public WebApplication App { get; }
    public StowServerOptions Options { get; }

    /// <summary>The file the first admin token was written to on this start; null when an admin existed already.</summary>
    public string? AdminTokenFile { get; }

    /// <summary>What an operator reads first in the log: what runs, where, and where the first token is.</summary>
    public void Announce(string? configurationPath)
    {
        App.Logger.LogInformation(
            "stowdbs {Version} ({Storage}). Configuration: {Configuration}. Data: {DataDir}. API: {Scheme}://{Host}:{Port}. Explorer: {Explorer}.",
            Program.ProductVersion(),
            CrystalEngine.StorageFormat,
            configurationPath ?? "none, code defaults",
            Options.DataDir,
            Options.Api.Tls.Enabled ? "https" : "http",
            Options.Api.Host,
            Options.Api.Port,
            Options.Explorer.Enabled ? $"{(Options.Explorer.Tls.Enabled ? "https" : "http")}://{Options.Explorer.Host}:{Options.Explorer.Port}" : "off");

        if (AdminTokenFile is not null)
        {
            // R6.1: the log names the file, never the token.
            App.Logger.LogInformation("Admin token written to {Path}. Read it and keep it; StowDB does not show it again.", AdminTokenFile);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync().ConfigureAwait(false);
        await _lifetime.CloseAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Closes the engine as the last step of the host's graceful stop (spec 002 R1.2): Kestrel has drained and every
/// other service has stopped, then SystemD.Crystal syncs every WAL with unsynced writes and the directory lock is
/// released. It is registered first, so it stops last.
/// </summary>
internal sealed class EngineLifetime(IStowEngine engine) : IHostedService
{
    private int _closed;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => CloseAsync().AsTask();

    public async ValueTask CloseAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            await engine.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Builds the server for a loaded configuration (spec 002 design § 3). Apart from <c>Program</c> so the tests drive
/// the exact host the executable runs, start and stop, without a process.
/// </summary>
internal static class HostFactory
{
    /// <summary>
    /// How long the host waits for the graceful stop before its shutdown timeout cancels the stop token (R1.2). The
    /// window keeps service managers honest; the stop itself is still awaited.
    /// </summary>
    internal static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Opens the data directory and builds the application; nothing is listening until it is started.
    /// <paramref name="tokenDirectory"/> is where the first admin token is written: the configuration file's folder,
    /// or the executable's when there is no file.
    /// </summary>
    public static ServerHost Create(StowServerOptions options, string tokenDirectory, string logDirectory, IDictionary environment)
    {
        // Design § 3: the development host's checks, shared. A directory the server must not open is refused by name
        // before anything is created in it.
        var dataDirectory = DataDirectory.Resolve(options.DataDir);
        DataDirectory.ValidatePath(dataDirectory);
        DataDirectory.EnsureDirectoryExists(dataDirectory);
        options.DataDir = dataDirectory;

        // Spec 005 R1.1: a root that breaks the rules is refused here, by name, before the store is opened.
        options.Backup.Validate(dataDirectory);
        if (options.Backup.IsConfigured && CrystalBackups.CheckRoot(options.Backup.Root) is { } rootProblem)
        {
            throw new ConfigurationValidationException($"backup.root: {rootProblem}. Choose an empty folder, or one a backup was written to.");
        }

        var engine = OpenEngine(options);
        var lifetime = new EngineLifetime(engine);
        try
        {
            // Spec 003: a cluster node that is not primary makes no credential; the primary's arrive by replication.
            var makesCredentials = engine is not IStowReplication { Enabled: true } replicated || replicated.Role == ReplicaRole.Primary;
            IAuthCatalog catalog = PersistentAuthCatalog.Load(engine);
            var tokenFile = makesCredentials ? FirstAdminToken.Ensure(catalog, tokenDirectory, environment) : null;

            var backups = options.Backup.IsConfigured
                ? new CrystalBackups(engine, new CrystalBackupSettings(options.Backup.Root, options.Backup.RateLimitBytesPerSecond, options.Backup.BackgroundOperations))
                : null;

            var (app, _, _) = StowServerApp.Build(options, engine, catalog, backup: backups, configure: builder =>
            {
                builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = ShutdownTimeout);

                // One pipeline: the default console and event-log providers go, Serilog writes the console and the files.
                builder.Logging.ClearProviders();
                builder.Logging.SetMinimumLevel(LogLevel.Information);
                builder.Services.AddSerilog(HostLogging.CreateLogger(logDirectory), dispose: true);

                // The mode is detected, never declared: both are registered and each does nothing off its platform
                // (R1.8). Under systemd the host signals readiness (Type=notify).
                builder.Services.AddWindowsService();
                builder.Services.AddSystemd();

                // Hosted services stop in the reverse of their registration, so the first registered stops last.
                builder.Services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(lifetime));
            });

            return new ServerHost(app, lifetime, options, tokenFile);
        }
        catch
        {
            // BOOTSTRAP: nothing serves yet (playbook § 6, rule 4); the store is closed before the failure is reported.
            lifetime.CloseAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    /// <summary>
    /// BOOTSTRAP, before the server serves: the store opens synchronously (playbook § 6, rule 4), with the durability
    /// and the storage resources of the configuration, and the cluster's replication when there is one.
    /// </summary>
    private static CrystalEngine OpenEngine(StowServerOptions options) =>
        CrystalEngine.Open(
            options.DataDir,
            options.DurabilityMode,
            options.SyncIntervalMs,
            new CrystalEngineOptions
            {
                BlockCacheBytes = (long)options.Storage.BlockCacheMb << 20,
                WriteBufferBudgetBytes = (long)options.Storage.WriteBufferBudgetMb << 20,
                MaxOpenDatabases = options.Storage.MaxOpenDatabases,
                KeyLockStripes = options.Storage.KeyLockStripes,
                Replication = options.Cluster is { } cluster
                    ? new CrystalReplicationSettings
                    {
                        Secret = cluster.Secret,
                        ListenEndpoint = cluster.ReplicationEndpoint,
                        Certificate = cluster.Tls?.Certificate,
                        TrustedCertificates = cluster.Tls?.TrustedPeers,
                        RequireClientCertificate = cluster.Tls?.RequireClientCertificate ?? false,

                        // Spec 003 R2.2: a new node starts primary only at priority 1.
                        NewStoreStartsStandby = cluster.Self.Priority != 1,
                    }
                    : null,
            });
}

using Stow.Hosting;
using System;
using System.Net;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Backups;
using Stow.Server.Cluster;
using Stow.Server.Engine;
using Stow.Server.Explorer;
using Stow.Server.Hosting;
using Stow.Server.Observability;
using Stow.Server.Protocol;
using Stow.Server.Services;

namespace Stow.Server.Hosting;

/// <summary>
/// Core builder and runtime for Stow.Server (R1, R2, R7).
/// Spec 025 / G1: the host does not open storage. Local (or a test)
/// constructs <see cref="IStowEngine"/> and passes it in.
/// </summary>
public static class StowServerApp
{
    public static (WebApplication App, IAuthCatalog AuthCatalog, IStowEngine Engine) Build(
        StowServerOptions options,
        IStowEngine engine,
        IAuthCatalog authCatalog = null,
        string[] args = null,
        IStowBackup backup = null,
        Action<WebApplicationBuilder> configure = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(engine);
        options.Query?.Validate();
        options.Backup?.Validate(options.DataDir);

        // Spec 003: a cluster node needs an engine that replicates; a node that is not primary makes no credential of its
        // own, since the primary's arrive by replication.
        var replication = engine as IStowReplication;
        var clustered = options.Cluster is not null;
        if (clustered)
        {
            options.Cluster.Validate();
            if (replication is not { Enabled: true })
            {
                throw new ConfigurationValidationException("A cluster node needs an engine opened with replication options.");
            }
        }

        var isPrimary = replication is not { Enabled: true } || replication.Role == ReplicaRole.Primary;

        // V52: an engine that keeps users (IStowSecurityStore) gets a persisted catalogue, loaded once here.
        authCatalog ??= engine is IStowSecurityStore securityStore
            ? PersistentAuthCatalog.Load(securityStore)
            : new AuthCatalog();

        // Spec 002 R6.3: this host reads no token file. The first admin credential is the composition root's: the server
        // executable makes it and hands the catalogue in, and the development host keeps its own file beside its data.

        // 231 (V56): background services hold the engine itself; request handlers resolve a per-request
        // AuthorizingStowEngine (below) and cannot reach this one.
        var tokenAuthenticator = new TokenAuthenticator(authCatalog);

        var hasAdmin = authCatalog.HasAnyAdminCredential();
        SecurityPosture.Validate(options, hasAdmin || !isPrimary);

        var builder = WebApplication.CreateSlimBuilder(args ?? Array.Empty<string>());
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseKestrelHttpsConfiguration();

        var obsOptions = new ObservabilityOptions();
        var stowMeter = new StowMeter();
        var profiler = new SlowOpsProfiler(obsOptions);
        var poller = new EngineMetricsPoller(engine, stowMeter, obsOptions, metrics: engine as IStowEngineMetrics);
        var healthCheck = new StowHealthCheck(engine, poller);
        var readinessCheck = new StowReadinessCheck(engine, healthCheck);

        builder.Services.AddSingleton(obsOptions);
        builder.Services.AddSingleton(stowMeter);
        builder.Services.AddSingleton(profiler);
        builder.Services.AddSingleton(poller);
        builder.Services.AddSingleton(healthCheck);
        builder.Services.AddSingleton(readinessCheck);
        builder.Services.AddHostedService(sp => sp.GetRequiredService<EngineMetricsPoller>());


        var idempotencyStore = new IdempotencyStore();
        builder.Services.AddSingleton(idempotencyStore);

        // 231 R8.2: the engine a handler resolves is built per request from what AccessMiddleware decided.
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IStowEngine>(sp =>
        {
            var http = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
            return new AuthorizingStowEngine(
                engine,
                http?.Items[AccessMiddleware.PrincipalKey] as Principal,
                http?.Items[AccessMiddleware.RequiredRoleKey] as StowRole?);
        });
        builder.Services.AddSingleton<IAuthCatalog>(authCatalog);
        builder.Services.AddSingleton(tokenAuthenticator);
        builder.Services.AddSingleton(options);

        // Spec 005: with a backup root the composition root hands over the engine's IStowBackup; without one the backup
        // routes are mapped all the same and answer backup_not_configured.
        if (backup is not null)
        {
            builder.Services.AddSingleton(backup);
            builder.Services.AddSingleton<BackupService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupService>());
        }

        if (clustered)
        {
            builder.Services.AddSingleton(sp => new ClusterService(options, replication, authCatalog, sp.GetRequiredService<ILogger<ClusterService>>()));
            builder.Services.AddHostedService(sp => sp.GetRequiredService<ClusterService>());
        }

        if (options.RateLimit != null && options.RateLimit.Enabled)
        {
            builder.Services.AddRateLimiter(rl =>
            {
                rl.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                rl.OnRejected = (context, token) =>
                {
                    Counters.Increment(CounterKey.RateLimitRejections);
                    return ValueTask.CompletedTask;
                };
                rl.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                {
                    string partitionKey = null;

                    if (httpContext.Request.Headers.TryGetValue("Authorization", out var authHeader) &&
                        !string.IsNullOrWhiteSpace(authHeader))
                    {
                        var auth = httpContext.RequestServices.GetService<TokenAuthenticator>();
                        var result = auth?.AuthenticateRequest(httpContext);
                        if (result.HasValue && result.Value.IsSuccess && result.Value.Principal != null)
                        {
                            partitionKey = $"user:{result.Value.Principal.Name}";
                        }
                    }

                    partitionKey ??= $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "global"}";

                    return RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey,
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = options.RateLimit.PermitLimit,
                            QueueLimit = options.RateLimit.QueueLimit,
                            Window = options.RateLimit.Window,
                            AutoReplenishment = true
                        });
                });
            });
        }

        builder.Services.AddOpenApi();

        // Spec 002 design § 2: what a host adds to the process and not to the server: its logs, its service lifetime,
        // its shutdown window. Nothing here changes what is served.
        configure?.Invoke(builder);

        builder.WebHost.ConfigureKestrel(k =>
        {
            var apiEp = options.Api.ToIPEndPoint();
            k.Listen(apiEp, l =>
            {
                options.Api.Tls?.Apply(l);
            });

            if (options.Explorer != null && options.Explorer.Enabled)
            {
                var expEp = options.Explorer.ToIPEndPoint();
                k.Listen(expEp, l =>
                {
                    options.Explorer.Tls?.Apply(l);
                });
            }
        });

        var app = builder.Build();
        poller.AttachLogger(app.Services.GetRequiredService<ILogger<EngineMetricsPoller>>());

        // Index builds backfill within the declaration; no background service runs today.
        var backgroundServices = System.Array.Empty<StowBackgroundService>();

        if (options.RateLimit != null && options.RateLimit.Enabled)
        {
            app.UseRateLimiter();
        }

        app.UseMiddleware<RequestMetricsMiddleware>(profiler);
        app.UseStowErrors();

        // 231 (V56): routing first, so the endpoint's declared access is known; then the decision, before any handler.
        app.UseRouting();
        ClusterService cluster = null;
        if (clustered)
        {
            cluster = app.Services.GetRequiredService<ClusterService>();
            app.UseMiddleware<ClusterGateMiddleware>();
        }

        app.UseMiddleware<AccessMiddleware>();
        app.MapStatsEndpoints(engine, stowMeter, profiler, healthCheck, readinessCheck);
        app.MapHealthEndpoints(() => engine.IsOpen, backgroundServices, options, cluster is null ? null : () => ClusterService.RoleName(cluster.Role));
        app.MapCapabilities(options, cluster is null
            ? null
            : () => new CapabilitiesEndpoint.ClusterCapabilities(ClusterService.RoleName(cluster.Role), cluster.Epoch, options.Cluster.WillingAfter.TotalSeconds));

        // Spec 003: mapped on every server, so the surface is the same; one that runs alone answers not_supported.
        app.MapCluster();

        app.MapDocuments();
        app.MapBatch();
        app.MapQuery();
        app.MapAdmin();
        app.MapBackups();
        app.MapOpenApi();

        if (options.Explorer != null && options.Explorer.Enabled)
        {
            app.MapExplorer();
        }

        return (app, authCatalog, engine);
    }
}

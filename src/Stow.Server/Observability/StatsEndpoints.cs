using System;
using System.Collections.Generic;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Hosting;

namespace Stow.Server.Observability;

/// <summary>
/// Mappings for /stats and /stats/slow diagnostic endpoints (R5.1, R5.2, R5.3, R5.4, R6.3).
/// </summary>
public static class StatsEndpoints
{
    /// <summary>
    /// Set when the endpoints are mapped, at server start. A static initialiser ran at the first <c>/stats</c> call,
    /// so the first answer always read an uptime of 0 (235 D5).
    /// </summary>
    private static DateTimeOffset StartedAt;

    public static void MapStatsEndpoints(
        this IEndpointRouteBuilder app,
        IStowEngine engine,
        StowMeter meter,
        SlowOpsProfiler profiler,
        StowHealthCheck healthCheck,
        StowReadinessCheck readinessCheck)
    {
        StartedAt = DateTimeOffset.UtcNow;
        app.MapGet("/stats", (HttpContext ctx) =>
        {
            if (!IsAuthorizedForStats(ctx))
            {
                return Results.Json(new { error = "unauthorized", message = "Admin role required on non-loopback" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            ctx.Response.Headers.CacheControl = "max-age=5";

            var now = DateTimeOffset.UtcNow;
            var uptime = (now - StartedAt).TotalSeconds;
            var snap = meter.Snapshot;

            var stats = new
            {
                server = new
                {
                    uptime_seconds = Math.Round(uptime, 1),
                    data_directory = engine?.DataDirectory,
                    started_at = StartedAt
                },
                // 235 D5: every field SystemD.Crystal's StoreStatus reports, as the poller last read it. No hit ratio:
                // Crystal does not measure one, and a 0 would be a false reading.
                engine = new
                {
                    open = engine?.IsOpen == true,
                    block_cache = new
                    {
                        usage_bytes = snap.BlockCacheUsageBytes,
                        capacity_bytes = snap.BlockCacheCapacityBytes
                    },
                    sst_files = new
                    {
                        total_bytes = snap.SstFilesTotalBytes,
                        live_bytes = snap.SstFilesLiveBytes
                    },
                    level_files = snap.LevelFiles,
                    memtable_active_bytes = snap.MemtableActiveBytes,
                    compaction_pending_bytes = snap.CompactionPending,
                    write = new
                    {
                        stopped = snap.WriteIsStopped == 1,
                        delayed_rate_bytes_per_second = snap.WriteDelayedRate
                    },
                    estimated_keys = snap.EstimateNumKeys
                },
                boxes = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase),
                indexes_building = Array.Empty<object>(),

                // Spec 003 R11.3: on a cluster node, what GET /v2/_cluster answers.
                cluster = (ctx.RequestServices.GetService(typeof(Stow.Server.Cluster.ClusterService)) as Stow.Server.Cluster.ClusterService)?.Describe(),

                // Spec 005 § 5: the running backup, and how the last one ended. Null when no backup root is configured.
                backup = DescribeBackup(ctx.RequestServices.GetService(typeof(Stow.Server.Backups.BackupService)) as Stow.Server.Backups.BackupService)
            };

            return Results.Ok(stats);
        }).RequireAccess(StowAccess.AdminOrLoopback);

        app.MapGet("/stats/slow", (HttpContext ctx) =>
        {
            if (!IsAuthorizedForStats(ctx))
            {
                return Results.Json(new { error = "unauthorized", message = "Admin role required on non-loopback" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            int limit = 100;
            if (ctx.Request.Query.TryGetValue("limit", out var lVal) && int.TryParse(lVal, out var parsed))
            {
                limit = Math.Clamp(parsed, 1, 1000);
            }

            var entries = profiler?.GetEntries(limit) ?? Array.Empty<SlowOpEntry>();
            return Results.Ok(entries);
        }).RequireAccess(StowAccess.AdminOrLoopback);
    }

    /// <summary>Spec 005 § 5: snake_case as the rest of <c>/stats</c>; null (no section's content) without a backup root.</summary>
    private static object DescribeBackup(Stow.Server.Backups.BackupService service)
    {
        if (service is null)
        {
            return null;
        }

        var running = service.Running;
        var last = service.Last;
        return new
        {
            running = running is null ? null : new
            {
                started_at = running.Started,
                databases_done = running.Progress?.DatabasesDone ?? 0,
                databases_total = running.Progress?.DatabasesTotal ?? 0,
                bytes_copied = running.Progress?.BytesCopied ?? 0L,
            },
            last = last is null ? null : new
            {
                succeeded = last.Succeeded,
                at = last.At,
                set = last.SetId,
                message = last.Message,
            },
        };
    }

    private static bool IsAuthorizedForStats(HttpContext ctx)
    {
        var remoteIp = ctx.Connection.RemoteIpAddress;
        if (remoteIp != null && IPAddress.IsLoopback(remoteIp))
            return true;

        var principal = ctx.Items["Principal"] as Principal;
        return principal != null && principal.IsAdmin;
    }
}

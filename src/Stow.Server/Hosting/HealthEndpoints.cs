using Stow.Hosting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stow.Server.Services;
using Stow.Server.Auth;

namespace Stow.Server.Hosting;

/// <summary>
/// Health check endpoint mappings (R7.2, F2).
/// Distinguishes liveness (process is up) from readiness (store open + appliers caught up).
/// </summary>
public static class HealthEndpoints
{
    public static void MapHealthEndpoints(
        this IEndpointRouteBuilder app,
        Func<bool> isStoreOpen,
        IEnumerable<StowBackgroundService> services,
        StowServerOptions options,
        Func<string> clusterRole = null)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" })).RequireAccess(StowAccess.Public);

        app.MapGet("/health/ready", () =>
        {
            var storeOpen = isStoreOpen();
            if (!storeOpen)
            {
                return Results.Json(new
                {
                    status = "not ready",
                    reason = "Store is not open",
                    services = Array.Empty<object>()
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            // Spec 003 R11.1: on a cluster node only the primary is ready, so a load balancer routes only to it.
            if (clusterRole?.Invoke() is { } role && role != "primary")
            {
                return Results.Json(new
                {
                    status = "not ready",
                    reason = role == "syncing" ? "bootstrapping" : role,
                    services = Array.Empty<object>()
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var serviceList = services?.ToList() ?? new List<StowBackgroundService>();
            const long maxAllowedLag = 1000;
            var serviceReports = serviceList.Select(s => new
            {
                name = s.ServiceName,
                current = s.CurrentSequence,
                applied = s.AppliedSequence,
                lag = s.Lag,
                healthy = s.IsHealthy && s.Lag <= maxAllowedLag
            }).ToList();

            var anyUnhealthy = serviceReports.Any(s => !s.healthy);

            if (anyUnhealthy)
            {
                return Results.Json(new
                {
                    status = "not ready",
                    reason = "One or more background service appliers exceed max allowed lag",
                    maxAllowedLag,
                    services = serviceReports
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Ok(new
            {
                status = "ready",
                maxAllowedLag,
                services = serviceReports
            });
        }).RequireAccess(StowAccess.Public);
    }
}

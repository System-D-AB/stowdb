using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stow.Engine;
using Stow.Server.Auth;

namespace Stow.Server.Cluster;

/// <summary>
/// Spec 003 R3, R4, design § 5; spec 004 R1, R2, design § 2: on a cluster node, after routing and before access. Every
/// response carries <c>Stow-Epoch</c>, <c>Stow-Read-Map</c> and, when known, <c>Stow-Primary</c>. A request carrying an
/// epoch above this node's is refused with <c>503 not_primary</c>. On a node that is not primary, a write, or a read asked
/// of the primary (<c>Stow-Read-From: primary</c>), is refused with <c>not_primary</c>; any other read is served unless
/// the node is syncing or fenced, or past the read's bound (<c>422 stale_read</c>), and its answer carries
/// <c>Stow-Lag</c> and <c>Stow-Node</c>.
/// </summary>
public sealed class ClusterGateMiddleware
{
    public const string EpochHeader = "Stow-Epoch";
    public const string PrimaryHeader = "Stow-Primary";
    public const string ReadFromHeader = "Stow-Read-From";
    public const string MaxLagHeader = "Stow-Max-Lag";
    public const string LagHeader = "Stow-Lag";
    public const string NodeHeader = "Stow-Node";
    public const string ReadMapHeader = "Stow-Read-Map";

    /// <summary>Set on a request a reader serves; its value is the primary's URL, when known.</summary>
    public const string ServedByReaderKey = "StowServedByReader";

    private const string LagKey = "StowLag";

    private readonly RequestDelegate _next;
    private readonly ClusterService _cluster;

    public ClusterGateMiddleware(RequestDelegate next, ClusterService cluster)
    {
        _next = next;
        _cluster = cluster;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers[EpochHeader] = _cluster.Epoch.ToString(CultureInfo.InvariantCulture);
            headers[ReadMapHeader] = _cluster.MapVersion.ToString(CultureInfo.InvariantCulture);
            if (_cluster.KnownPrimary is { } primary)
            {
                headers[PrimaryHeader] = primary.Api;
            }

            if (context.Items.TryGetValue(LagKey, out var lag))
            {
                headers[LagHeader] = lag is TimeSpan known ? ((long)known.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) : "unknown";
                headers[NodeHeader] = _cluster.Self.Name;
            }

            return Task.CompletedTask;
        });

        var access = context.GetEndpoint()?.Metadata.GetMetadata<StowAccess>();
        if (access is { NeedsPrimary: true })
        {
            _cluster.NoteClientContact();
            if (context.Request.Headers.TryGetValue(EpochHeader, out var sent)
                && long.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out var epoch)
                && epoch > _cluster.Epoch)
            {
                _cluster.Wake();
                throw new NotPrimaryException(
                    $"This node is at epoch {_cluster.Epoch}, behind the epoch {epoch} the request has seen.", null, _cluster.Epoch);
            }

            if (_cluster.Role == NodeRole.Primary)
            {
                context.Items[LagKey] = TimeSpan.Zero;
            }
            else
            {
                await AdmitReadAsync(context, access).ConfigureAwait(false);
            }

            // Spec 004 R6.1: a node's load is its data requests in flight, not the cluster's own calls.
            _cluster.Entered();
            try
            {
                await _next(context).ConfigureAwait(false);
            }
            finally
            {
                _cluster.Left();
            }

            return;
        }

        await _next(context).ConfigureAwait(false);
    }

    /// <summary>Spec 004 design § 2: whether a node that is not primary serves this request.</summary>
    private async Task AdmitReadAsync(HttpContext context, StowAccess access)
    {
        var primary = _cluster.KnownPrimary;
        string readFrom = context.Request.Headers.TryGetValue(ReadFromHeader, out var from) ? from.ToString().Trim().ToLowerInvariant() : null;
        if (readFrom is not (null or ReadPolicy.Any or ReadPolicy.PrimaryOnly))
        {
            throw new InvalidParameterException($"Stow-Read-From is '{readFrom}'; it is 'primary' or 'any'.", field: ReadFromHeader);
        }

        if (!access.IsRead || readFrom == ReadPolicy.PrimaryOnly || _cluster.Role is NodeRole.Syncing or NodeRole.Fenced)
        {
            throw new NotPrimaryException(
                $"This node is {ClusterService.RoleName(_cluster.Role)}, not the primary"
                + (!access.IsRead ? ", and the request writes" : readFrom == ReadPolicy.PrimaryOnly ? ", and the read asks for the primary" : "")
                + (primary is null ? "; the primary is not known." : $"; the primary is '{primary.Name}'."),
                primary?.Api,
                _cluster.Epoch);
        }

        // R1.2a: a read with no Stow-Read-From chose this node, and is bounded only if it says so.
        TimeSpan? bound = context.Request.Headers.TryGetValue(MaxLagHeader, out var maxLag)
            ? ClusterService.ParseMaxLag(maxLag.ToString())
            : readFrom == ReadPolicy.Any ? _cluster.Policy.MaxLag : null;
        var database = context.GetRouteValue("db") as string;
        var lag = _cluster.LagFor(database);
        if (bound is { } limit && (lag is null || lag > limit))
        {
            _cluster.CountRead(served: false, readFrom);
            throw new StaleReadException(lag, limit, primary?.Api);
        }

        await _cluster.EnsureCredentialsCurrentAsync(database, context.RequestAborted).ConfigureAwait(false);
        _cluster.CountRead(served: true, readFrom);
        context.Items[LagKey] = lag;
        context.Items[ServedByReaderKey] = primary?.Api;
    }
}

/// <summary>Spec 003 R5.2, R6, R7: the <c>/v2/_cluster</c> endpoints (design § 10).</summary>
public static class ClusterEndpoints
{
    public sealed record ElectRequest(string Lost, long Epoch);

    public sealed record TakeoverRequest(string Confirm);

    public sealed record GoodbyeRequest(string To, int? TimeoutSeconds);

    public sealed record ReasonRequest(string Reason);

    public sealed record RejoinRequest(bool DiscardDivergent);

    public sealed record AnnounceRequest(string Name, long Epoch);

    public sealed record PromoteRequest(string From, long Floor);

    /// <summary>Spec 004 R6.2: <c>{ "mode": "any" | "primary", "maxLagMs": 5000 }</c>; either may be left out.</summary>
    public sealed record ReadPolicyRequest(string Mode, long? MaxLagMs);

    public static void MapCluster(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v2/_cluster", (HttpContext context) => Results.Ok(Of(context).Describe()))
            .RequireAccess(StowAccess.ClusterAdmin);

        app.MapPost("/v2/_cluster/_elect", async (ElectRequest request, HttpContext context) =>
                Results.Ok(await Of(context).ElectAsync(request?.Epoch ?? 0, Who(context), CancellationToken.None).ConfigureAwait(false)))
            .RequireAccess(StowAccess.SelfOnAnyNode);

        app.MapPost("/v2/_cluster/_takeover", async (HttpContext context) =>
            {
                var request = await ReadOptionalAsync<TakeoverRequest>(context).ConfigureAwait(false);
                return Results.Ok(await Of(context).TakeoverAsync(request?.Confirm, Who(context), context.RequestAborted).ConfigureAwait(false));
            })
            .RequireAccess(StowAccess.ClusterAdmin);

        app.MapPost("/v2/_cluster/_goodbye", async (HttpContext context) =>
            {
                var request = await ReadOptionalAsync<GoodbyeRequest>(context).ConfigureAwait(false);
                var timeout = TimeSpan.FromSeconds(Math.Clamp(request?.TimeoutSeconds ?? 30, 1, 3600));
                return Results.Ok(await Of(context).GoodbyeAsync(request?.To, timeout, context.RequestAborted).ConfigureAwait(false));
            })
            .RequireAccess(StowAccess.ClusterAdmin);

        app.MapPost("/v2/_cluster/_fence", async (HttpContext context) =>
            {
                var request = await ReadOptionalAsync<ReasonRequest>(context).ConfigureAwait(false);
                await Of(context).FenceAsync(request?.Reason, context.RequestAborted).ConfigureAwait(false);
                return Results.Ok(new { role = ClusterService.RoleName(Of(context).Role), epoch = Of(context).Epoch });
            })
            .RequireAccess(StowAccess.ClusterAdmin);

        app.MapPost("/v2/_cluster/_unfence", async (HttpContext context) =>
            {
                var request = await ReadOptionalAsync<ReasonRequest>(context).ConfigureAwait(false);
                await Of(context).UnfenceAsync(request?.Reason, context.RequestAborted).ConfigureAwait(false);
                return Results.Ok(new { role = ClusterService.RoleName(Of(context).Role), epoch = Of(context).Epoch });
            })
            .RequireAccess(StowAccess.ClusterAdmin);

        app.MapPost("/v2/_cluster/_rejoin", async (HttpContext context) =>
            {
                var request = await ReadOptionalAsync<RejoinRequest>(context).ConfigureAwait(false);
                await Of(context).RejoinAsync(request?.DiscardDivergent ?? false, context.RequestAborted).ConfigureAwait(false);
                return Results.Ok(new { role = ClusterService.RoleName(Of(context).Role), epoch = Of(context).Epoch });
            })
            .RequireAccess(StowAccess.ClusterAdmin);

        app.MapGet("/v2/_cluster/_read-map", (HttpContext context) => Results.Ok(Of(context).Map))
            .RequireAccess(StowAccess.SelfOnAnyNode);

        app.MapPut("/v2/_cluster/_read-policy", async (ReadPolicyRequest request, HttpContext context) =>
                Results.Ok(await Of(context).SetPolicyAsync(request?.Mode, request?.MaxLagMs, context.RequestAborted).ConfigureAwait(false)))
            .RequireAccess(StowAccess.Admin);

        app.MapGet("/v2/_cluster/quarantine", (HttpContext context) => Results.Ok(new { sets = Of(context).Quarantines() }))
            .RequireAccess(StowAccess.ClusterAdmin);

        app.MapGet("/v2/_cluster/_peer/status", (HttpContext context) => Results.Ok(Of(context).Report()))
            .RequireAccess(StowAccess.Peer);

        app.MapPost("/v2/_cluster/_peer/announce", (AnnounceRequest request, HttpContext context) =>
            {
                Of(context).OnAnnounce(request.Name, request.Epoch);
                return Results.Ok(new { epoch = Of(context).Epoch });
            })
            .RequireAccess(StowAccess.Peer);

        app.MapPost("/v2/_cluster/_peer/promote", async (PromoteRequest request, HttpContext context) =>
                Results.Ok(new { epoch = await Of(context).PromoteForGoodbyeAsync(request.From, request.Floor, context.RequestAborted).ConfigureAwait(false) }))
            .RequireAccess(StowAccess.Peer);
    }

    /// <summary>The node's cluster service; a server that runs alone answers <c>422 not_supported</c> (R1.4).</summary>
    private static ClusterService Of(HttpContext context) =>
        context.RequestServices.GetService(typeof(ClusterService)) as ClusterService
        ?? throw new ClusterRefusedException("not_supported", 422, "This server is not a cluster node: it runs alone, with no cluster options (spec 003 R1.4).");

    private static string Who(HttpContext context) =>
        (context.Items[AccessMiddleware.PrincipalKey] as Principal)?.Name ?? "unknown";

    /// <summary>An operator command's body is optional: none, or empty, means every default.</summary>
    private static async Task<T> ReadOptionalAsync<T>(HttpContext context) where T : class
    {
        if (context.Request.ContentLength is 0 || (context.Request.ContentLength is null && !context.Request.HasJsonContentType()))
        {
            return null;
        }

        return await context.Request.ReadFromJsonAsync<T>(context.RequestAborted).ConfigureAwait(false);
    }
}

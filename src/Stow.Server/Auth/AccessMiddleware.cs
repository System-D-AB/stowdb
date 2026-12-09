using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stow.Engine;
using Stow.Server.Protocol;

namespace Stow.Server.Auth;

/// <summary>
/// Spec 231, the deciding layer (V56): runs after routing and before every handler, and enforces the route's
/// <see cref="StowAccess"/>.
/// <list type="bullet">
/// <item>No credential where one is needed → <c>401</c>.</item>
/// <item>Database scope, no grant on <c>{db}</c> → the <b>same</b> <see cref="DatabaseNotFoundException"/> a missing
/// database produces, so the caller cannot learn the database exists.</item>
/// <item>Database scope, a lower role → <c>403</c>, naming the role needed on that database only.</item>
/// <item>Server scope, not the server admin → <c>403</c>.</item>
/// <item>A <c>/v2</c> route that declares nothing → not served (fail closed).</item>
/// </list>
/// The principal and the decided role are left in <see cref="HttpContext.Items"/> for the engine-boundary guard.
/// </summary>
public sealed class AccessMiddleware
{
    public const string PrincipalKey = "Principal";
    public const string RequiredRoleKey = "StowRequiredRole";

    private readonly RequestDelegate _next;

    public AccessMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var access = endpoint.Metadata.GetMetadata<StowAccess>();
        if (access is null)
        {
            if (context.Request.Path.StartsWithSegments("/v2", StringComparison.OrdinalIgnoreCase))
            {
                // Fail closed: a data route nobody declared is a defect, never served (231 R1.3).
                throw new InvalidOperationException($"Endpoint '{endpoint.DisplayName}' declares no access (231 R1.3).");
            }

            await _next(context).ConfigureAwait(false);
            return;
        }

        if (access.Scope == AccessScope.None)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (access.Scope == AccessScope.Cluster)
        {
            await AdmitPeerAsync(context).ConfigureAwait(false);
            await _next(context).ConfigureAwait(false);
            return;
        }

        var authenticator = (TokenAuthenticator)context.RequestServices.GetService(typeof(TokenAuthenticator))
            ?? throw new InvalidOperationException("TokenAuthenticator is not registered.");
        var result = await authenticator.AuthenticateRequestAsync(context).ConfigureAwait(false);
        if (!result.IsSuccess || result.Principal is null)
        {
            if (access.LoopbackAdmits && IsLoopback(context))
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            throw new UnauthenticatedException();
        }

        var principal = result.Principal;
        context.Items[PrincipalKey] = principal;

        switch (access.Scope)
        {
            case AccessScope.Self:
                break;

            case AccessScope.Server:
                if (!principal.IsAdmin && !(access.LoopbackAdmits && IsLoopback(context)))
                {
                    throw new UnauthorizedException(
                        $"'{Operation(context)}' needs the server admin role; this credential is not a server admin.");
                }

                context.Items[RequiredRoleKey] = StowRole.Admin;
                break;

            case AccessScope.Database:
                var database = context.GetRouteValue("db") as string
                    ?? throw new InvalidOperationException($"Endpoint '{endpoint.DisplayName}' declares database access and has no {{db}}.");
                var role = principal.GetRole(database);
                if (role is null)
                {
                    // V56: identical to a database that does not exist.
                    throw new DatabaseNotFoundException(database);
                }

                if (role.Value < access.Role)
                {
                    throw new UnauthorizedException(
                        $"'{Operation(context)}' on database '{database}' needs the {Name(access.Role)} role; this credential holds {Name(role.Value)}.");
                }

                context.Items[RequiredRoleKey] = access.Role;
                break;
        }

        await _next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// 231 R3.3: a handler that learns, after reading the request, that it needs more (a batch that writes) asks again.
    /// Same rules and messages as the middleware; raises the role the engine-boundary guard enforces.
    /// </summary>
    public static void Require(HttpContext context, StowRole role)
    {
        // Spec 004 R1.4: a request a reader admitted as a read (a get-only _batch) that turns out to write is the primary's.
        if (role >= StowRole.Writer && context.Items.ContainsKey(Stow.Server.Cluster.ClusterGateMiddleware.ServedByReaderKey))
        {
            throw new NotPrimaryException(
                "This node serves reads only: the request writes, and writes are the primary's.",
                context.Items[Stow.Server.Cluster.ClusterGateMiddleware.ServedByReaderKey] as string);
        }

        var principal = context.Items[PrincipalKey] as Principal
            ?? throw new UnauthenticatedException();
        var database = context.GetRouteValue("db") as string;
        var held = principal.GetRole(database);
        if (held is null)
        {
            throw new DatabaseNotFoundException(database);
        }

        if (held.Value < role)
        {
            throw new UnauthorizedException(
                $"'{Operation(context)}' on database '{database}' needs the {Name(role)} role; this credential holds {Name(held.Value)}.");
        }

        if (context.Items[RequiredRoleKey] is not StowRole current || current < role)
        {
            context.Items[RequiredRoleKey] = role;
        }
    }

    /// <summary>Spec 003 R7.1: a node-to-node call is admitted by the cluster secret's signature, never by a user's credential.</summary>
    private static async Task AdmitPeerAsync(HttpContext context)
    {
        var cluster = (Stow.Server.Cluster.ClusterService)context.RequestServices.GetService(typeof(Stow.Server.Cluster.ClusterService))
            ?? throw new UnauthenticatedException("This server is not a cluster node.");
        context.Request.EnableBuffering();
        using var buffer = new System.IO.MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
        context.Request.Body.Position = 0;
        var node = Stow.Server.Cluster.ClusterAuth.Verify(
            context.Request.Headers[Stow.Server.Cluster.ClusterAuth.Header],
            cluster.Options.Secret,
            name => cluster.Options.Nodes.Exists(n => n.Name == name && n.Name != cluster.Self.Name),
            context.Request.Method,
            context.Request.Path.Value,
            buffer.ToArray(),
            DateTimeOffset.UtcNow,
            out var refusal);
        if (node is null)
        {
            throw new UnauthenticatedException($"Node-to-node call refused: {refusal}.");
        }

        context.Items[PeerKey] = node;
        cluster.NotePeerContact();
    }

    public const string PeerKey = "StowClusterPeer";

    private static string Operation(HttpContext context) => $"{context.Request.Method} {context.Request.Path}";

    private static string Name(StowRole role) => role.ToString().ToLowerInvariant();

    private static bool IsLoopback(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address);
}

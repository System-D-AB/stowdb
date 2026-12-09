using System;
using Microsoft.AspNetCore.Builder;

namespace Stow.Server.Auth;

/// <summary>Whose permission a route needs (spec 231, V56).</summary>
public enum AccessScope
{
    /// <summary>Reachable without a credential; discloses nothing about data.</summary>
    None,

    /// <summary>Any authenticated principal, about itself (<c>_whoami</c>).</summary>
    Self,

    /// <summary>A role on the route's <c>{db}</c>.</summary>
    Database,

    /// <summary>The server administrator (a grant of <c>admin</c> on <c>*</c>).</summary>
    Server,

    /// <summary>Another node of the cluster, proven by the cluster secret (spec 003 R7.1), never a user.</summary>
    Cluster,
}

/// <summary>
/// The access a route declares, as the protocol catalogue's <c>Auth</c> column states it (231 R1.1). Attached where the
/// route is mapped; <see cref="AccessMiddleware"/> enforces it before any handler runs. A <c>/v2</c> route without one is
/// not served.
/// </summary>
/// <para>
/// <b>Which nodes serve it</b> (spec 003 R3): a route with a database or server scope is the primary's, and any other
/// node answers <c>503 not_primary</c>, unless it is declared <see cref="AnyNode"/>.
/// </para>
public sealed record StowAccess(AccessScope Scope, StowRole Role, bool LoopbackAdmits = false, bool AnyNode = false)
{
    public static readonly StowAccess Public = new(AccessScope.None, default);
    public static readonly StowAccess Self = new(AccessScope.Self, default);
    public static readonly StowAccess Reader = new(AccessScope.Database, StowRole.Reader);
    public static readonly StowAccess Writer = new(AccessScope.Database, StowRole.Writer);
    public static readonly StowAccess Owner = new(AccessScope.Database, StowRole.Owner);
    public static readonly StowAccess Admin = new(AccessScope.Server, StowRole.Admin);

    /// <summary><c>/stats</c>: admin, or any caller on loopback, as the catalogue documents.</summary>
    public static readonly StowAccess AdminOrLoopback = new(AccessScope.Server, StowRole.Admin, LoopbackAdmits: true, AnyNode: true);

    /// <summary>Spec 003 R6: the cluster's operator commands, served by every node.</summary>
    public static readonly StowAccess ClusterAdmin = new(AccessScope.Server, StowRole.Admin, AnyNode: true);

    /// <summary>Spec 003 R3.2, R5.2: <c>_whoami</c> and <c>_elect</c>, asked by any authenticated principal of every node.</summary>
    public static readonly StowAccess SelfOnAnyNode = new(AccessScope.Self, default, AnyNode: true);

    /// <summary>Spec 003 R7.1: node-to-node calls.</summary>
    public static readonly StowAccess Peer = new(AccessScope.Cluster, default, AnyNode: true);

    /// <summary>Whether this route is the primary's, or a reader's when it is a read (spec 003 R3.1, spec 004 R2).</summary>
    public bool NeedsPrimary => !AnyNode && Scope != AccessScope.None;

    /// <summary>
    /// Spec 004 R1.4, R1.5: the route's class in the protocol catalogue. <c>node</c>: served by every node. <c>read</c>:
    /// a route that needs the <c>reader</c> role, and the caller's database lists; a reader may serve it. <c>write</c>:
    /// everything else, the primary's alone.
    /// </summary>
    public string ClassName => !NeedsPrimary ? "node"
        : Scope == AccessScope.Self || (Scope == AccessScope.Database && Role == StowRole.Reader) ? "read"
        : "write";

    public bool IsRead => ClassName == "read";

    /// <summary>The catalogue's spelling: <c>none</c>, <c>self</c>, <c>reader</c>, <c>writer</c>, <c>owner</c>, <c>admin</c>.</summary>
    public string CatalogueName => Scope switch
    {
        AccessScope.None => "none",
        AccessScope.Self => "self",
        AccessScope.Server => "admin",
        AccessScope.Cluster => "cluster",
        _ => Role.ToString().ToLowerInvariant(),
    };
}

public static class StowAccessExtensions
{
    /// <summary>Declares the access a route needs (231 R1.1).</summary>
    public static TBuilder RequireAccess<TBuilder>(this TBuilder builder, StowAccess access)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(access);
        builder.WithMetadata(access);
        return builder;
    }
}

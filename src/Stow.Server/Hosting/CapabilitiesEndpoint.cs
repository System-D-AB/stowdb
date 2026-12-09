using Stow.Hosting;
using System.Collections.Generic;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stow.Server.Auth;

namespace Stow.Server.Hosting;

/// <summary>
/// `GET /v2/_capabilities` (v2-006 A5, R3.4).
///
/// Unauthenticated on purpose. A client that cannot speak this server's protocol should learn
/// so in one round trip, not by sending a real request and interpreting the failure. A version
/// mismatch surfacing as 404 or 401 costs an afternoon of debugging the wrong thing.
///
/// It discloses no data, no schema, and not even whether a given database exists.
/// </summary>
public static class CapabilitiesEndpoint
{
    /// <summary>The protocol version this server serves, and the `/v{n}/` path segment.</summary>
    public const string ProtocolVersion = "v2";

    /// <summary>
    /// On-disk format version, deliberately separate from <see cref="ProtocolVersion"/>: a
    /// server can gain endpoints without changing its format, and change format without
    /// changing the wire.
    /// </summary>
    public const int StorageFormatVersion = 1;

    private static readonly string[] DeclaredUnsupportedFeatures = new[]
    {
        "ttl",
        "change_feed",
        "replication"
    };



    public static void MapCapabilities(this IEndpointRouteBuilder app, StowServerOptions options = null, System.Func<ClusterCapabilities> cluster = null)
    {
        // Spec 003 R11.2: a cluster node replicates.
        var unsupported = cluster is null ? DeclaredUnsupportedFeatures : System.Array.FindAll(DeclaredUnsupportedFeatures, f => f != "replication");
        var durability = new DurabilityCapabilities(
            (options?.DurabilityMode ?? Stow.Engine.DurabilityMode.Buffered).ToString().ToLowerInvariant(),
            options?.DurabilityMode == Stow.Engine.DurabilityMode.Interval ? options.SyncIntervalMs : null);

        var queryOpts = options?.Query ?? new QueryOptions();
        var queryCaps = new QueryCapabilities(queryOpts.MaxSortProbes, queryOpts.MaxPredicateDepth, queryOpts.MaxPredicateFanout, queryOpts.MaxPredicateLeaves, queryOpts.CountBound, queryOpts.ShapeSample, WhereText: true, MaxPageBytes: queryOpts.MaxPageBytes);
        var aggregateOpts = options?.Aggregates ?? new AggregateOptions();
        var aggregateCaps = new AggregateCapabilities(Stow.Engine.AggregateSurface.Operations, aggregateOpts.MaxGroups, aggregateOpts.MaxEntries);
        app.MapGet("/v2/_capabilities", () => Results.Ok(new CapabilitiesResponse(
            ProtocolVersion,
            StorageFormatVersion,
            ServerVersion.Value,
            durability,
            queryCaps,
            unsupported,
            IgnoreCaseRecommendedMaxChars: 80,
            IgnoreCaseSlotMaxBytes: 255,
            IgnoreCaseImplementation: "fold_invariant",
            Aggregates: aggregateCaps,
            Cluster: cluster?.Invoke())))
           .WithName("Capabilities")
           .WithSummary("Protocol and storage-format versions.")
           .RequireAccess(StowAccess.Public);
    }

    public sealed record DurabilityCapabilities(string Mode, int? SyncIntervalMs);
    public sealed record QueryCapabilities(int MaxSortProbes, int MaxPredicateDepth, int MaxPredicateFanout, int MaxPredicateLeaves, long CountBound, int ShapeSample, bool WhereText = true, int MaxPageBytes = 10 * 1024 * 1024);
    public sealed record AggregateCapabilities(IReadOnlyList<string> Operations, int MaxGroups, long MaxEntries);

    /// <summary>Spec 003 R11.2: this node's role and epoch, and <b>W</b>, which a client's health timeout must not exceed.</summary>
    public sealed record ClusterCapabilities(string Role, long Epoch, double WillingAfterSeconds);

    public sealed record CapabilitiesResponse(
        string Protocol,
        int StorageFormat,
        string Server,
        DurabilityCapabilities Durability,
        QueryCapabilities Query = null,
        IReadOnlyList<string> UnsupportedFeatures = null,
        int IgnoreCaseRecommendedMaxChars = 80,
        int IgnoreCaseSlotMaxBytes = 255,
        string IgnoreCaseImplementation = "fold_invariant",
        AggregateCapabilities Aggregates = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        ClusterCapabilities Cluster = null);
}

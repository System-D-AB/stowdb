using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Stow.Client;

/// <summary>Spec 004 R1.1: where a read may be answered.</summary>
public enum StowReadFrom
{
    /// <summary>Only the primary: every acknowledged write is seen. The default.</summary>
    Primary,

    /// <summary>Any readable node within the bound, the primary included: reads spread over the cluster.</summary>
    Any,
}


public sealed class StowClientOptions
{
    public string BaseUrl { get; set; } = "http://localhost:5500";

    /// <summary>
    /// Spec 003 R10.1: a cluster's nodes, by priority (the connection string's <c>Server</c>, comma-separated). Empty means
    /// <see cref="BaseUrl"/> alone: a roster of one, which never walks.
    /// </summary>
    public IReadOnlyList<string> Servers { get; set; } = [];

    /// <summary>
    /// Spec 003 R10.2: how long a node may take to accept a connection, and to answer an <c>_elect</c>, before it is
    /// counted as lost. It must not exceed the cluster's W, which the client reads from <c>_capabilities</c>.
    /// </summary>
    public TimeSpan HealthTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Spec 004 R1.3: where reads go. <see cref="StowReadFrom.Any"/> may miss writes the primary has acknowledged, up to
    /// the lag the answering node reports. <c>StowClient.ReadingFrom</c> sets it for a scope.
    /// </summary>
    public StowReadFrom ReadFrom { get; set; } = StowReadFrom.Primary;

    /// <summary>Spec 004 R1.2: the staleness a read off the primary accepts; unset, the cluster's bound (5 s by default).</summary>
    public TimeSpan? MaxLag { get; set; }

    /// <summary>
    /// Spec 004 R9a: a read-only client. Its servers may be standbys and read-only nodes only; it refuses every write
    /// before sending it, reads from the servers it was given, and never takes part in failover.
    /// </summary>
    public bool ReadOnly { get; set; }

    // There is no database here: a connection holds none (spec 014 R1.3). StowClient.GetDatabase gives one.
    public string? AuthToken { get; set; }
    public int MaxRetries { get; set; } = 3;
    public TimeSpan BaseRetryDelay { get; set; } = TimeSpan.FromMilliseconds(50);
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxBatchChunkSize { get; set; } = 500;

    /// <summary>How documents are named and enums written (spec 010 R4.2).</summary>
    public StowConventions Conventions { get; set; } = new();

    /// <summary>
    /// Converters for the application's own value types (spec 010 R4.3). A converter for Guid or DateTime is refused:
    /// their wire forms are fixed.
    /// </summary>
    public IList<JsonConverter> Converters { get; } = new List<JsonConverter>();

    /// <summary>A source-generated context, for AOT (spec 010 R4.3). The client's rules are layered on top of it.</summary>
    public IJsonTypeInfoResolver? TypeInfoResolver { get; set; }
}

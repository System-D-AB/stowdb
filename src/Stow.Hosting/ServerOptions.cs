#nullable disable
using System;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using Stow.Engine;

namespace Stow.Hosting;

/// <summary>
/// TLS configuration options. The listener applies them in <c>Stow.Server</c> (<c>TlsListen.Apply</c>); this type
/// only holds the settings, so the tools can read a server's configuration without a web host (spec 002 A1).
/// </summary>
public sealed class TlsOptions
{
    public bool Enabled { get; set; }
    public string CertificatePath { get; set; }
    public string CertificatePassword { get; set; }

    /// <summary>A certificate given in code by a composition root. Not a configuration key.</summary>
    [JsonIgnore]
    public X509Certificate2 Certificate { get; set; }
}

/// <summary>
/// Endpoint listener options.
/// </summary>
public sealed class EndpointOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5000;
    public TlsOptions Tls { get; set; } = new();

    [JsonIgnore]
    public bool IsLoopback
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Host))
                return false;

            if (Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                return true;

            if (IPAddress.TryParse(Host, out var ip))
                return IPAddress.IsLoopback(ip);

            return false;
        }
    }

    public IPEndPoint ToIPEndPoint()
    {
        var ip = Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Loopback
            : IPAddress.Parse(Host);
        return new IPEndPoint(ip, Port);
    }
}

/// <summary>
/// Explorer listener options.
/// </summary>
public sealed class ExplorerOptions
{
    public bool Enabled { get; set; } = true;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5001;
    public TlsOptions Tls { get; set; } = new();

    [JsonIgnore]
    public bool IsLoopback
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Host))
                return false;

            if (Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                return true;

            if (IPAddress.TryParse(Host, out var ip))
                return IPAddress.IsLoopback(ip);

            return false;
        }
    }

    public IPEndPoint ToIPEndPoint()
    {
        var ip = Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Loopback
            : IPAddress.Parse(Host);
        return new IPEndPoint(ip, Port);
    }
}

/// <summary>
/// Rate limiting options.
/// </summary>
public sealed class RateLimitOptions
{
    public bool Enabled { get; set; }
    public int PermitLimit { get; set; } = 1000;
    public int QueueLimit { get; set; } = 100;
    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Query execution and predicate tree options (Spec 022 R2.5, R4.4, Task 4.2).
/// </summary>
public sealed class QueryOptions
{
    public int MaxSortProbes { get; set; } = 10000;
    public int MaxPredicateDepth { get; set; } = 8;
    public int MaxPredicateFanout { get; set; } = 32;
    public int MaxPredicateLeaves { get; set; } = 64;

    /// <summary>Spec 011 R4.2: <c>_count</c> stops here and answers <c>gte</c>.</summary>
    public long CountBound { get; set; } = 10_000;

    /// <summary>Spec 011 R6.5: the newest documents <c>_shape</c> reads.</summary>
    public int ShapeSample { get; set; } = 1_000;

    /// <summary>
    /// Spec 017 R1 (V80): a page of <c>_query</c> or of the document list stops before the document that would take
    /// its document bytes past this. A page always holds at least one document, so a larger document is sent alone.
    /// </summary>
    public int MaxPageBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>Refuses, before the server serves, a value no page could be built with.</summary>
    public void Validate()
    {
        if (MaxPageBytes < 1)
        {
            throw new ConfigurationValidationException(
                $"Query:MaxPageBytes is {MaxPageBytes}; it is the most document bytes one page may hold, and must be at least 1.");
        }
    }
}

/// <summary>
/// The 50 ms guard for aggregates (V32, spec 230 R6): carried by every <c>_aggregate</c> request to the engine and
/// published at <c>_capabilities</c>.
/// </summary>
public sealed class AggregateOptions
{
    public int MaxGroups { get; set; } = Stow.Engine.AggregateLimits.Default.MaxGroups;
    public long MaxEntries { get; set; } = Stow.Engine.AggregateLimits.Default.MaxEntries;

    public Stow.Engine.AggregateLimits ToLimits() => new(MaxGroups, MaxEntries);
}

/// <summary>
/// 235 R2.7: the storage engine's resources. Defaults are SystemD.Crystal's.
/// </summary>
public sealed class StorageOptions
{
    /// <summary>The block cache shared by every database, in MiB.</summary>
    public int BlockCacheMb { get; set; } = 256;

    /// <summary>The write-buffer memory shared by every open database, in MiB.</summary>
    public int WriteBufferBudgetMb { get; set; } = 512;

    /// <summary>The most databases open at once.</summary>
    public int MaxOpenDatabases { get; set; } = 256;

    /// <summary>The stripes of the per-key locks a document write takes.</summary>
    public int KeyLockStripes { get; set; } = 256;
}

/// <summary>
/// Spec 005 R1: where physical backups are kept and how fast they copy. With no <see cref="Root"/> configured every
/// backup endpoint answers <c>422 backup_not_configured</c>; logical export and import still work.
/// </summary>
public sealed class BackupOptions
{
    /// <summary>The backup root (<c>backup.root</c>): an absolute path, neither inside the data directory nor containing it.</summary>
    public string Root { get; set; }

    /// <summary>The copy rate limit in bytes per second; unset for none (R1.3).</summary>
    public long? RateLimitBytesPerSecond { get; set; }

    /// <summary>The background copy threads per database (R1.3).</summary>
    public int BackgroundOperations { get; set; } = 2;

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Root);

    /// <summary>
    /// R1.1, the part that needs no storage: absolute, and neither inside the data directory nor containing it (full
    /// paths compared, as SystemD.Crystal compares them). Whether a non-empty folder is already a backup root is the
    /// adapter's check. Each refusal names the setting, the path and the rule.
    /// </summary>
    public void Validate(string dataDirectory)
    {
        if (BackgroundOperations < 1)
        {
            throw new ConfigurationValidationException(
                $"backup.backgroundOperations is {BackgroundOperations}; it is the copy threads per database, and must be at least 1.");
        }

        if (RateLimitBytesPerSecond is < 1)
        {
            throw new ConfigurationValidationException(
                $"backup.rateLimitBytesPerSecond is {RateLimitBytesPerSecond}; leave it unset for no limit, or give a rate of at least 1.");
        }

        if (!IsConfigured)
        {
            return;
        }

        if (!System.IO.Path.IsPathFullyQualified(Root))
        {
            throw new ConfigurationValidationException(
                $"backup.root '{Root}' is not an absolute path. Give the full path of a folder outside the data directory.");
        }

        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return;
        }

        var root = Normalise(Root);
        var data = Normalise(dataDirectory);
        if (Within(root, data))
        {
            throw new ConfigurationValidationException(
                $"backup.root '{Root}' is inside the data directory '{dataDirectory}'. A backup kept in the data it protects is lost with it; choose a folder outside it.");
        }

        if (Within(data, root))
        {
            throw new ConfigurationValidationException(
                $"backup.root '{Root}' contains the data directory '{dataDirectory}'. Choose a folder that does not contain it.");
        }
    }

    private static string Normalise(string path) =>
        System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
        + System.IO.Path.DirectorySeparatorChar;

    /// <summary>Whether <paramref name="inner"/> is <paramref name="outer"/> or below it. Both end in a separator.</summary>
    private static bool Within(string inner, string outer) => inner.StartsWith(
        outer,
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>
/// Complete Stow server options. <c>stowdb.json</c> is this type's camel-cased JSON (spec 002 R3.1).
/// </summary>
public sealed class StowServerOptions
{
    public string DataDir { get; set; }
    public EndpointOptions Api { get; set; } = new();
    public ExplorerOptions Explorer { get; set; } = new();
    public RateLimitOptions RateLimit { get; set; } = new();
    public QueryOptions Query { get; set; } = new();
    public AggregateOptions Aggregates { get; set; } = new();
    public DurabilityMode DurabilityMode { get; set; } = DurabilityMode.Buffered;
    public int SyncIntervalMs { get; set; } = 50;
    public StorageOptions Storage { get; set; } = new();

    /// <summary>Spec 003: the cluster this node belongs to; unset, the server runs alone (R1.4).</summary>
    public ClusterOptions Cluster { get; set; }

    /// <summary>Spec 005 R1: the backup root and its limits; with no root, every backup endpoint answers <c>backup_not_configured</c>.</summary>
    public BackupOptions Backup { get; set; } = new();
}

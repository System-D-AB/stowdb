// Origin: Highway, src/Highway.Server.Host/Configuration/ConfigurationLoader.cs (spec 002 design § 2). Changed: it
// binds StowServerOptions, unknown keys are refused by ConfigurationValidator (all of them, by name), and the JSON is
// read by a source-generated context.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Hosting;

/// <summary>The result of loading: the merged options and the file they came from, when any.</summary>
public sealed class LoadedConfiguration
{
    public required StowServerOptions Options { get; init; }

    /// <summary>The configuration file these values came from; null when only defaults, environment or command line apply.</summary>
    public string? SourcePath { get; init; }
}

/// <summary>
/// Loads a server's configuration in precedence order, <b>code defaults, then the file, then the environment, then
/// the command line</b> (spec 002 R3.3), then resolves relative paths (R2.4) and validates, naming the key on any
/// failure. <c>stowdbs</c> and <c>stowdb</c> both load through here, so a tool reads <c>stowdb.json</c> exactly as
/// the server does.
/// </summary>
public static class ConfigurationLoader
{
    /// <summary>The configuration file's name in every place it is looked for.</summary>
    public const string FileName = "stowdb.json";

    /// <summary>
    /// Loads and validates. <paramref name="configPath"/> is an explicit file (finding the default places is the
    /// host's job, not the loader's); the <c>cli*</c> values are the command line's, which beat everything.
    /// </summary>
    public static LoadedConfiguration Load(
        string? configPath,
        IDictionary? environment = null,
        int? cliPort = null,
        string? cliBindAddress = null,
        string? cliDataDir = null)
    {
        var options = new StowServerOptions();   // the defaults live in the options
        var overridden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? source = null;

        if (configPath is not null)
        {
            source = Path.GetFullPath(configPath);
            if (!File.Exists(source))
            {
                throw new ConfigurationException($"Configuration file not found: {source}");
            }

            options = ReadFile(source);
        }

        EnvironmentOverrides.Apply(options, environment ?? Environment.GetEnvironmentVariables(), overridden);

        if (cliPort is not null)
        {
            options.Api.Port = cliPort.Value;
            overridden.Add("api.port");
        }

        if (cliBindAddress is not null)
        {
            options.Api.Host = cliBindAddress;
            overridden.Add("api.host");
        }

        if (cliDataDir is not null)
        {
            options.DataDir = cliDataDir;
            overridden.Add("dataDir");
        }

        ResolveRelativePaths(options, source is null ? null : Path.GetDirectoryName(source), overridden);
        Validate(options);
        return new LoadedConfiguration { Options = options, SourcePath = source };
    }

    private static StowServerOptions ReadFile(string source)
    {
        string text;
        try
        {
            text = File.ReadAllText(source);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ConfigurationException($"Configuration file {source} could not be read: {e.Message}");
        }

        try
        {
            using (var document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
            {
                ConfigurationValidator.Validate(document.RootElement, source);
            }

            var options = JsonSerializer.Deserialize(text, HostingJsonContext.Default.StowServerOptions)
                          ?? throw new ConfigurationException($"{source} is empty.");

            // A section written as null in the file means "the defaults", not "no section": every reader expects one.
            options.Api ??= new EndpointOptions();
            options.Api.Tls ??= new TlsOptions();
            options.Explorer ??= new ExplorerOptions();
            options.Explorer.Tls ??= new TlsOptions();
            options.RateLimit ??= new RateLimitOptions();
            options.Query ??= new QueryOptions();
            options.Aggregates ??= new AggregateOptions();
            options.Storage ??= new StorageOptions();
            options.Backup ??= new BackupOptions();
            if (options.Cluster is { } cluster)
            {
                cluster.Nodes ??= [];
            }

            return options;
        }
        catch (JsonException e)
        {
            var where = string.IsNullOrEmpty(e.Path) || e.Path == "$" ? "" : $" at '{e.Path.TrimStart('$', '.')}'";
            var line = e.LineNumber is { } n ? $" (line {n + 1})" : "";
            throw new ConfigurationException($"{source}{where}{line}: {e.Message}");
        }
    }

    /// <summary>
    /// A relative path from the file resolves against the file's own directory; one that arrived by the environment
    /// or the command line resolves against the working directory (where the operator is standing); an absolute path
    /// is taken as it is.
    /// </summary>
    private static void ResolveRelativePaths(StowServerOptions options, string? configDirectory, HashSet<string> overridden)
    {
        foreach (var leaf in ConfigurationSchema.Leaves)
        {
            if (!leaf.IsPath || leaf.Read(options, out var set) is not string value || !set || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var basis = !overridden.Contains(leaf.Path) && configDirectory is not null ? configDirectory : Directory.GetCurrentDirectory();
            leaf.Write(options, Path.IsPathRooted(value) ? Path.GetFullPath(value) : Path.GetFullPath(Path.Combine(basis, value)));
        }
    }

    /// <summary>The values a server cannot start with, each refused by its key (R1.4).</summary>
    private static void Validate(StowServerOptions options)
    {
        Port("api.port", options.Api.Port);
        Host("api.host", options.Api.Host);
        Tls("api.tls", options.Api.Tls);
        if (options.Explorer.Enabled)
        {
            Port("explorer.port", options.Explorer.Port);
            Host("explorer.host", options.Explorer.Host);
            Tls("explorer.tls", options.Explorer.Tls);
            if (options.Explorer.Port == options.Api.Port && options.Api.Port != 0)
            {
                throw new ConfigurationValidationException(
                    $"explorer.port and api.port are both {options.Api.Port}. Give the Explorer a port of its own, or set explorer.enabled to false.");
            }
        }

        AtLeastOne("syncIntervalMs", options.SyncIntervalMs);
        AtLeastOne("storage.blockCacheMb", options.Storage.BlockCacheMb);
        AtLeastOne("storage.writeBufferBudgetMb", options.Storage.WriteBufferBudgetMb);
        AtLeastOne("storage.maxOpenDatabases", options.Storage.MaxOpenDatabases);
        AtLeastOne("storage.keyLockStripes", options.Storage.KeyLockStripes);
        AtLeastOne("query.maxSortProbes", options.Query.MaxSortProbes);
        AtLeastOne("query.maxPredicateDepth", options.Query.MaxPredicateDepth);
        AtLeastOne("query.maxPredicateFanout", options.Query.MaxPredicateFanout);
        AtLeastOne("query.maxPredicateLeaves", options.Query.MaxPredicateLeaves);
        AtLeastOne("query.countBound", options.Query.CountBound);
        AtLeastOne("query.shapeSample", options.Query.ShapeSample);
        AtLeastOne("aggregates.maxGroups", options.Aggregates.MaxGroups);
        AtLeastOne("aggregates.maxEntries", options.Aggregates.MaxEntries);
        if (options.RateLimit.Enabled)
        {
            AtLeastOne("rateLimit.permitLimit", options.RateLimit.PermitLimit);
            if (options.RateLimit.QueueLimit < 0)
            {
                throw new ConfigurationValidationException($"rateLimit.queueLimit is {options.RateLimit.QueueLimit}; it must be 0 or more.");
            }

            if (options.RateLimit.Window <= TimeSpan.Zero)
            {
                throw new ConfigurationValidationException($"rateLimit.window is {options.RateLimit.Window}; give a duration above zero, for example \"00:00:01\".");
            }
        }

        options.Query.Validate();
        options.Backup.Validate(options.DataDir);
        options.Cluster?.Validate();
    }

    private static void Port(string key, int port)
    {
        if (port is < 0 or > 65535)
        {
            throw new ConfigurationValidationException($"{key} is {port}; a port is a number from 0 to 65535.");
        }
    }

    private static void Host(string key, string host)
    {
        if (string.IsNullOrWhiteSpace(host)
            || (!host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !IPAddress.TryParse(host, out _)))
        {
            throw new ConfigurationValidationException(
                $"{key} is '{host}'; give an IP address to listen on: 127.0.0.1 for this machine only, 0.0.0.0 for every interface.");
        }
    }

    private static void Tls(string key, TlsOptions tls)
    {
        if (!tls.Enabled)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(tls.CertificatePath))
        {
            throw new ConfigurationValidationException($"{key}.enabled is true and {key}.certificatePath is not set. Give the path of a PKCS#12 (.pfx) certificate.");
        }

        if (!File.Exists(tls.CertificatePath))
        {
            throw new ConfigurationValidationException($"{key}.certificatePath '{tls.CertificatePath}' does not exist.");
        }
    }

    private static void AtLeastOne(string key, long value)
    {
        if (value < 1)
        {
            throw new ConfigurationValidationException($"{key} is {value}; it must be at least 1.");
        }
    }
}

/// <summary>
/// <c>stowdb.json</c> read without reflection (playbook § 9): camel-cased names matched without regard to case,
/// comments and trailing commas allowed, enums by name.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(StowServerOptions))]
internal sealed partial class HostingJsonContext : JsonSerializerContext;

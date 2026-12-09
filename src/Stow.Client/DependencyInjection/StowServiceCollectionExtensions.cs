using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Http;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;

namespace Stow.Client;

/// <summary>
/// What a connection string does not hold (spec 014 R5.3): a token from a secret store, the conventions, and the name
/// of the <see cref="HttpClient"/> the factory builds for the connection.
/// </summary>
public sealed class StowDatabaseOptions
{
    /// <summary>The bearer token; wins over the connection string's <c>Token</c>.</summary>
    public string? Token { get; set; }

    /// <summary>How documents are named and enums written (spec 010). Registrations share a connection only when they pass the same object.</summary>
    public StowConventions? Conventions { get; set; }

    /// <summary>The <see cref="IHttpClientFactory"/> name; registrations with different names never share a connection.</summary>
    public string? HttpClientName { get; set; }
}

/// <summary>A database registration, returned so later calls (spec 013's <c>.Declare</c>) can extend it.</summary>
public sealed class StowDatabaseBuilder
{
    internal StowDatabaseBuilder(IServiceCollection services, string? key)
    {
        Services = services;
        Key = key;
    }

    public IServiceCollection Services { get; }

    /// <summary>The service key, or null for the unkeyed database.</summary>
    public string? Key { get; }
}

public static class StowServiceCollectionExtensions
{
    /// <summary>
    /// Registers the database a connection string names, as a keyed <see cref="IStowDatabase"/> under
    /// <paramref name="name"/> (spec 014 R5.1). Registrations with equal connection settings share one connection.
    /// </summary>
    public static StowDatabaseBuilder AddStowDatabase(
        this IServiceCollection services, string name, string connectionString, Action<StowDatabaseOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var (key, database) = Resolve(connectionString, configure, requireDatabase: true);
        services.AddStowConnections();
        services.AddKeyedSingleton<IStowDatabase>(name, (sp, _) => sp.GetRequiredService<StowConnectionRegistry>().Client(key).GetDatabase(database!));
        return new StowDatabaseBuilder(services, name);
    }

    /// <summary>Registers the application's one unkeyed <see cref="IStowDatabase"/> (spec 014 R5.2); a second is refused.</summary>
    public static StowDatabaseBuilder AddStowDatabase(
        this IServiceCollection services, string connectionString, Action<StowDatabaseOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(IStowDatabase) && !d.IsKeyedService))
        {
            throw new InvalidOperationException(
                "An unkeyed IStowDatabase is already registered; an application has at most one. Register further databases by name: AddStowDatabase(name, connectionString).");
        }

        var (key, database) = Resolve(connectionString, configure, requireDatabase: true);
        services.AddStowConnections();
        services.AddSingleton<IStowDatabase>(sp => sp.GetRequiredService<StowConnectionRegistry>().Client(key).GetDatabase(database!));
        return new StowDatabaseBuilder(services, null);
    }

    /// <summary>
    /// Registers a <see cref="StowClient"/> for server administration (spec 014 R5.5). It is the same connection as any
    /// database registered with equal settings. The connection string's <c>Database</c>, if any, is ignored.
    /// </summary>
    public static IServiceCollection AddStowClient(
        this IServiceCollection services, string connectionString, Action<StowDatabaseOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(StowClient) && !d.IsKeyedService))
        {
            throw new InvalidOperationException("A StowClient is already registered.");
        }

        var (key, _) = Resolve(connectionString, configure, requireDatabase: false);
        services.AddStowConnections();
        services.AddSingleton(sp => sp.GetRequiredService<StowConnectionRegistry>().Client(key));
        return services;
    }

    private static void AddStowConnections(this IServiceCollection services)
    {
        services.AddHttpClient();
        if (!services.Any(d => d.ServiceType == typeof(StowConnectionRegistry)))
        {
            services.AddSingleton<StowConnectionRegistry>();
        }
    }

    private static (StowConnectionKey Key, string? Database) Resolve(string connectionString, Action<StowDatabaseOptions>? configure, bool requireDatabase)
    {
        var parsed = StowConnectionString.Parse(connectionString);
        if (requireDatabase && parsed.Database is null)
        {
            throw new ArgumentException("The connection string names no 'Database'; a database registration needs one.", nameof(connectionString));
        }

        var options = new StowDatabaseOptions();
        configure?.Invoke(options);
        var key = new StowConnectionKey(
            string.Join(",", parsed.Servers), options.Token ?? parsed.Token, parsed.Timeout, parsed.Retries, parsed.HealthTimeout,
            options.Conventions, options.HttpClientName ?? $"stow:{parsed.Server.Authority}")
        {
            ReadFrom = parsed.ReadFrom,
            MaxLag = parsed.MaxLag,
            ReadOnly = parsed.ReadOnly,
        };
        return (key, parsed.Database);
    }
}

/// <summary>
/// What makes two registrations one connection (spec 014 R5.4). Conventions are compared by reference: a convention
/// may be a closure, so only the same object is known to be the same.
/// </summary>
internal sealed record StowConnectionKey(
    string Servers,
    string? Token,
    TimeSpan Timeout,
    int Retries,
    TimeSpan HealthTimeout,
    StowConventions? Conventions,
    string HttpClientName)
{
    public StowReadFrom ReadFrom { get; init; }

    public TimeSpan? MaxLag { get; init; }

    public bool ReadOnly { get; init; }

    public bool Equals(StowConnectionKey? other) =>
        other is not null && Servers == other.Servers && Token == other.Token && Timeout == other.Timeout && Retries == other.Retries
        && HealthTimeout == other.HealthTimeout && ReferenceEquals(Conventions, other.Conventions) && HttpClientName == other.HttpClientName
        && ReadFrom == other.ReadFrom && MaxLag == other.MaxLag && ReadOnly == other.ReadOnly;

    public override int GetHashCode() =>
        HashCode.Combine(Servers, Token, Timeout, Retries, HealthTimeout,
            Conventions is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Conventions), HttpClientName);
}

/// <summary>The container's connections: one per <see cref="StowConnectionKey"/>, made on first use, disposed with the container (spec 014 R5.7).</summary>
internal sealed class StowConnectionRegistry(IHttpClientFactory httpClients) : IDisposable
{
    private readonly ConcurrentDictionary<StowConnectionKey, Lazy<StowClient>> _clients = new();

    public StowClient Client(StowConnectionKey key) =>
        _clients.GetOrAdd(key, k => new Lazy<StowClient>(() => Create(k), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private StowClient Create(StowConnectionKey key)
    {
        var http = httpClients.CreateClient(key.HttpClientName);
        http.Timeout = Timeout.InfiniteTimeSpan;   // the transport applies the connection's timeout per request (009 R2.5)
        var options = new StowClientOptions
        {
            BaseUrl = key.Servers.Split(',')[0],
            Servers = key.Servers.Contains(',') ? key.Servers.Split(',') : [],
            HealthTimeout = key.HealthTimeout,
            ReadFrom = key.ReadFrom,
            MaxLag = key.MaxLag,
            ReadOnly = key.ReadOnly,
            AuthToken = key.Token,
            Timeout = key.Timeout,
            MaxRetries = key.Retries,
        };
        if (key.Conventions is not null)
        {
            options.Conventions = key.Conventions;
        }

        return new StowClient(options, http);
    }

    public void Dispose()
    {
        foreach (var client in _clients.Values.Where(c => c.IsValueCreated))
        {
            client.Value.Dispose();
        }
    }
}

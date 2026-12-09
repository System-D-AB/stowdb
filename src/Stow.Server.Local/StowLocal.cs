using Stow.Hosting;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Hosting;
using Stow.Storage.Crystal;

namespace Stow.Server.Local;

/// <summary>
/// Options for configuring StowLocal instance (ephemeral or persistent profile).
/// </summary>
public sealed class StowLocalOptions
{
    public string DataDir { get; set; }

    public int? Port { get; set; }

    public bool EnableExplorer { get; set; }

    public bool AllowCloudSync { get; set; }

    public bool AllowNetworkPath { get; set; }

    public Stow.Engine.DurabilityMode DurabilityMode { get; set; } = Stow.Engine.DurabilityMode.Buffered;

    public int SyncIntervalMs { get; set; } = 50;

    /// <summary>The aggregate limits (230 R6.1). Unset means the server's defaults.</summary>
    public AggregateOptions Aggregates { get; set; }

    /// <summary>The storage engine's resources (235 R2.7). Unset means SystemD.Crystal's defaults.</summary>
    public StorageOptions Storage { get; set; }

    /// <summary>The query limits, among them the page byte bound (spec 017 R1.1). Unset means the server's defaults.</summary>
    public QueryOptions Query { get; set; }

    /// <summary>Spec 003: the cluster this server is a node of; unset, it runs alone.</summary>
    public ClusterOptions Cluster { get; set; }

    /// <summary>Spec 005 R1: the backup root and its limits. Unset or with no root, every backup endpoint answers <c>backup_not_configured</c>.</summary>
    public BackupOptions Backup { get; set; }

}

/// <summary>
/// StowDB.Local — the StowDB server running locally (V21). The composition root: constructs <see cref="CrystalEngine"/> and passes
/// <see cref="IStowEngine"/> into the host.
/// </summary>
public sealed class StowLocal : IAsyncDisposable, IDisposable
{
    private const string AdminTokenFileName = ".stow_admin_token";
    public const int DefaultPersistentPort = 5500;

    private readonly WebApplication _app;
    private readonly IStowEngine _engine;
    private readonly string _tempDir;
    private readonly bool _ownsTempDir;
    private bool _disposed;

    public IServiceProvider Services => _app.Services;

    public string AdminToken { get; }
    public string AdminCredentialId { get; }
    public Uri ApiUri { get; }
    public IStowEngine Engine { get; }
    public IAuthCatalog AuthCatalog { get; }
    public StowServerOptions ServerOptions { get; }
    public bool IsPersistent => !_ownsTempDir;

    /// <summary>
    /// The credential id and secret `StowDB.Local` always answers to — "admin" / "admin", giving
    /// the constant token below. Convention, not configuration: a developer can start the host and
    /// use it immediately, and every sample, script and README can name one token that always
    /// works. Safe because `StowDB.Local` binds loopback only and refuses `--host` by name; the
    /// production server never creates it.
    /// </summary>
    public const string WellKnownDevId = "admin";
    public const string WellKnownDevSecret = "admin";
    public const string WellKnownDevToken = "stow_" + WellKnownDevId + "_" + WellKnownDevSecret;

    private static void EnsureWellKnownDevCredential(IAuthCatalog authCatalog)
    {
        var salt = TokenHasher.GenerateSalt();
        authCatalog.SaveCredential(new CredentialRecord
        {
            Id = WellKnownDevId,
            Kind = PrincipalKind.User,
            Salt = salt,
            Hash = TokenHasher.HashSecret(WellKnownDevSecret, salt),
            Grants = new() { ["*"] = StowRole.Admin },
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    private StowLocal(
        WebApplication app,
        IStowEngine engine,
        string tempDir,
        bool ownsTempDir,
        string adminToken,
        string adminCredentialId,
        Uri apiUri,
        IAuthCatalog authCatalog,
        StowServerOptions serverOptions)
    {
        _app = app;
        _engine = engine;
        _tempDir = tempDir;
        _ownsTempDir = ownsTempDir;
        AdminToken = adminToken;
        AdminCredentialId = adminCredentialId;
        ApiUri = apiUri;
        Engine = engine;
        AuthCatalog = authCatalog;
        ServerOptions = serverOptions;
    }

    public static async Task<StowLocal> StartAsync(StowLocalOptions options = null)
    {
        var rawDir = options?.DataDir;
        var isEphemeral = string.IsNullOrWhiteSpace(rawDir);
        string dataDir;

        if (isEphemeral)
        {
            dataDir = Path.Combine(Path.GetTempPath(), "stow-local-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
        }
        else
        {
            dataDir = DataDirectory.Resolve(rawDir);
            DataDirectory.ValidatePath(dataDir, options?.AllowCloudSync == true, options?.AllowNetworkPath == true);
            DataDirectory.EnsureDirectoryExists(dataDir);
        }

        var defaultPort = isEphemeral ? 0 : DefaultPersistentPort;
        var chosenPort = options?.Port ?? defaultPort;

        var serverOptions = new StowServerOptions
        {
            DataDir = dataDir,
            DurabilityMode = options?.DurabilityMode ?? Stow.Engine.DurabilityMode.Buffered,
            SyncIntervalMs = options?.SyncIntervalMs ?? 50,
            Aggregates = options?.Aggregates ?? new AggregateOptions(),
            Storage = options?.Storage ?? new StorageOptions(),
            Query = options?.Query ?? new QueryOptions(),
            Cluster = options?.Cluster,
            Backup = options?.Backup ?? new BackupOptions(),
            Api = new EndpointOptions
            {
                Host = "127.0.0.1",
                Port = chosenPort
            },
            Explorer = new ExplorerOptions
            {
                Enabled = options?.EnableExplorer == true,
                Host = "127.0.0.1",
                Port = isEphemeral ? 0 : chosenPort + 1
            }
        };

        WebApplication app;
        IAuthCatalog authCatalog;
        IStowEngine engine;

        try
        {
            // Spec 005 R1.1: a root that breaks the rules is refused here, by name, before the store is opened.
            serverOptions.Backup.Validate(dataDir);
            if (serverOptions.Backup.IsConfigured && CrystalBackups.CheckRoot(serverOptions.Backup.Root) is { } rootProblem)
            {
                throw new ConfigurationValidationException($"backup.root: {rootProblem}. Choose an empty folder, or one a backup was written to.");
            }

            var storage = OpenEngine(serverOptions);
            var backups = serverOptions.Backup.IsConfigured
                ? new CrystalBackups(
                    (CrystalEngine)storage,
                    new CrystalBackupSettings(serverOptions.Backup.Root, serverOptions.Backup.RateLimitBytesPerSecond, serverOptions.Backup.BackgroundOperations))
                : null;
            (app, authCatalog, engine) = StowServerApp.Build(serverOptions, storage, backup: backups);
        }
        catch (Exception ex)
        {
            if (DataDirectory.TryTranslateLockException(ex, dataDir, out var lockedEx))
            {
                throw lockedEx;
            }
            throw;
        }

        var tokenFile = Path.Combine(dataDir, AdminTokenFileName);
        string token;
        string id;

        // Spec 003: a cluster node that is not primary makes no credential; the primary's arrive by replication.
        var makesCredentials = engine is not IStowReplication { Enabled: true } replicated || replicated.Role == ReplicaRole.Primary;
        if (!makesCredentials)
        {
            (token, id) = (WellKnownDevToken, WellKnownDevId);
        }
        else if (!isEphemeral && File.Exists(tokenFile))
        {
            var existingToken = File.ReadAllText(tokenFile).Trim();
            if (TokenHasher.TryParseToken(existingToken, out var existingId, out var existingSecret))
            {
                token = existingToken;
                id = existingId;
                if (authCatalog.GetCredential(id) == null)
                {
                    var salt = TokenHasher.GenerateSalt();
                    var hash = TokenHasher.HashSecret(existingSecret, salt);
                    authCatalog.SaveCredential(new CredentialRecord
                    {
                        Id = id,
                        Kind = PrincipalKind.User,
                        Salt = salt,
                        Hash = hash,
                        Grants = new() { ["*"] = StowRole.Admin },
                        CreatedAt = DateTimeOffset.UtcNow
                    });
                }
            }
            else
            {
                (token, id) = CreateAndPersistAdminCredential(authCatalog, tokenFile, isEphemeral);
            }
        }
        else
        {
            (token, id) = CreateAndPersistAdminCredential(authCatalog, tokenFile, isEphemeral);
        }

        // Development convention: the local host always answers to a well-known admin credential,
        // so a developer never has to copy a generated token out of a banner before using the
        // database. Nothing in the product changes — this is an ordinary credential, authenticated
        // by the ordinary code path, and it is contained because StowDB.Local refuses to bind
        // anything but loopback (CommandLine rejects --host by name).
        if (makesCredentials)
        {
            EnsureWellKnownDevCredential(authCatalog);
        }

        token = WellKnownDevToken;
        id = WellKnownDevId;

        try
        {
            await app.StartAsync();
        }
        catch (Exception ex)
        {
            await engine.DisposeAsync();
            if (ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase) ||
                ex.InnerException?.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase) == true)
            {
                throw new InvalidOperationException(
                    $"Port {chosenPort} is already in use (R5.3). Specify a different port using --port <port>.", ex);
            }
            throw;
        }

        var server = app.Services.GetRequiredService<IServer>();
        var addressesFeature = server.Features.Get<IServerAddressesFeature>();
        var boundAddress = addressesFeature?.Addresses.FirstOrDefault();

        var apiUri = !string.IsNullOrEmpty(boundAddress)
            ? new Uri(boundAddress)
            : new Uri($"http://127.0.0.1:{chosenPort}");

        return new StowLocal(app, engine, dataDir, isEphemeral, token, id, apiUri, authCatalog, serverOptions);
    }

    /// <summary>
    /// Bootstrap, before the server serves: the store opens synchronously (playbook § 6, rule 4), taking the
    /// durability settings and the storage resources from the server's options.
    /// </summary>
    private static IStowEngine OpenEngine(StowServerOptions serverOptions)
    {
        serverOptions.Cluster?.Validate();
        return CrystalEngine.Open(
            serverOptions.DataDir,
            serverOptions.DurabilityMode,
            serverOptions.SyncIntervalMs,
            new CrystalEngineOptions
            {
                BlockCacheBytes = (long)serverOptions.Storage.BlockCacheMb << 20,
                WriteBufferBudgetBytes = (long)serverOptions.Storage.WriteBufferBudgetMb << 20,
                MaxOpenDatabases = serverOptions.Storage.MaxOpenDatabases,
                KeyLockStripes = serverOptions.Storage.KeyLockStripes,
                Replication = serverOptions.Cluster is { } cluster
                    ? new CrystalReplicationSettings
                    {
                        Secret = cluster.Secret,
                        ListenEndpoint = cluster.ReplicationEndpoint,
                        Certificate = cluster.Tls?.Certificate,
                        TrustedCertificates = cluster.Tls?.TrustedPeers,
                        RequireClientCertificate = cluster.Tls?.RequireClientCertificate ?? false,

                        // R2.2: a new node starts primary only at priority 1.
                        NewStoreStartsStandby = cluster.Self.Priority != 1,
                    }
                    : null,
            });
    }

    private static (string Token, string Id) CreateAndPersistAdminCredential(IAuthCatalog authCatalog, string tokenFile, bool isEphemeral)
    {
        var (token, id, secret) = TokenHasher.GenerateToken("admin");
        var salt = TokenHasher.GenerateSalt();
        var hash = TokenHasher.HashSecret(secret, salt);

        authCatalog.SaveCredential(new CredentialRecord
        {
            Id = id,
            Kind = PrincipalKind.User,
            Salt = salt,
            Hash = hash,
            Grants = new() { ["*"] = StowRole.Admin },
            CreatedAt = DateTimeOffset.UtcNow
        });

        if (!isEphemeral)
        {
            try
            {
                File.WriteAllText(tokenFile, token);
            }
            catch
            {
                // Best effort — V17 persistence is spec 029.
            }
        }

        return (token, id);
    }

    public HttpClient CreateClient()
    {
        var client = new HttpClient { BaseAddress = ApiUri };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminToken);
        return client;
    }

    public HttpClient CreateUnauthenticatedClient()
    {
        return new HttpClient { BaseAddress = ApiUri };
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            await _app.StopAsync().ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (_engine != null)
            {
                await _engine.DisposeAsync().ConfigureAwait(false);
            }
            DeleteTempDirectory();
        }
    }

    private void DeleteTempDirectory()
    {
        if (!_ownsTempDir || !Directory.Exists(_tempDir))
            return;

        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

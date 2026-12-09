using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Stow.Client;
using Stow.Client.Admin;
using Stow.Engine;
using Stow.Hosting;
using Stow.Storage.Crystal;

namespace Stow.Tools;

/// <summary>The data directory is missing, holds no StowDB store, or one this build does not read (exit 3).</summary>
public sealed class DataDirectoryException(string message) : Exception(message);

/// <summary>
/// Spec 006 R1 and spec 002 R7.2, R7.3. <c>--dir</c> is the data directory, <c>--root</c> the backup root,
/// <c>--url</c> the server, <c>--token</c> (or <c>STOWDB_TOKEN</c>) the admin token.
/// <para>
/// <b>A tool finds its server by configuration, never by where it is installed.</b> <c>--config</c>, else
/// <c>STOWDB_CONFIG</c>, names the server's <c>stowdb.json</c>. It is read by the server's own loader, with the
/// <c>STOWDB_*</c> overrides applied, and gives the defaults of <c>--dir</c> (<c>dataDir</c>), <c>--root</c>
/// (<c>backup.root</c>) and <c>--url</c> (the API endpoint); the admin token is then also looked for in
/// <c>admin.token</c> beside that file. With neither given, every location is on the command line.
/// </para>
/// <para>
/// <b>Online or offline is decided, never declared</b> (R1.3): the tool tries the data directory's lock. Free, it opens
/// the store itself and holds it until the verb ends, so no server starts under it; held, a server runs there and the
/// verb goes through its HTTP API. <c>--online</c> and <c>--offline</c> force the choice.
/// </para>
/// </summary>
public sealed class ToolContext : IAsyncDisposable
{
    /// <summary>The default endpoint of <c>stowdbs</c> (spec 002, open question 1): the code's own default port.</summary>
    public const string DefaultUrl = "http://127.0.0.1:5000";

    /// <summary>The variable that names the server's configuration file when <c>--config</c> is not given.</summary>
    public const string ConfigVariable = "STOWDB_CONFIG";

    /// <summary>The file the server wrote its first admin token to, beside its configuration (spec 002 R6).</summary>
    public const string AdminTokenFileName = "admin.token";

    private readonly Printer _printer;
    private CrystalEngine? _engine;
    private StowClient? _client;
    private StowClient? _waiting;

    private ToolContext(Arguments args, Printer printer)
    {
        _printer = printer;

        // Spec 002 R7.2: the server's own file, read as the server reads it. A file that cannot be used is refused by
        // the loader, naming the key (exit 2).
        var configPath = args.Option("config") ?? NotEmpty(Environment.GetEnvironmentVariable(ConfigVariable));
        var server = configPath is null ? null : ConfigurationLoader.Load(configPath);
        ConfigPath = server?.SourcePath;

        DataDirectory = Full(args.Option("dir")) ?? NotEmpty(server?.Options.DataDir);
        Root = Full(args.Option("root")) ?? NotEmpty(server?.Options.Backup.Root);
        Url = args.Option("url") ?? (server is null ? null : UrlOf(server.Options.Api));
        Token = args.Option("token");
        ForceOnline = args.Flag("online");
        ForceOffline = args.Flag("offline");
        if (ForceOnline && ForceOffline)
        {
            throw new UsageException("Give --online or --offline, not both.");
        }
    }

    public static ToolContext Read(Arguments args, Printer printer) => new(args, printer);

    /// <summary>The server's configuration file, when one was given; its settings are the defaults of the locations.</summary>
    public string? ConfigPath { get; }

    public string? DataDirectory { get; }
    public string? Root { get; }
    public string? Url { get; }
    public string? Token { get; }
    public bool ForceOnline { get; }
    public bool ForceOffline { get; }

    /// <summary>The engine of an offline verb. Set by <see cref="OpenStoreOrServer"/>.</summary>
    public CrystalEngine Engine => _engine ?? throw new InvalidOperationException("The verb is not offline.");

    public string ServerUrl => Url ?? DefaultUrl;

    /// <summary>
    /// A verb that needs a store (backup, restore as a copy, swap, drop): true offline, with <see cref="Engine"/> open
    /// and its lock held; false online.
    /// </summary>
    public bool OpenStoreOrServer()
    {
        if (ForceOnline)
        {
            return false;
        }

        if (DataDirectory is null)
        {
            if (ForceOffline)
            {
                throw new UsageException("--offline needs --dir, the data directory to open.");
            }

            _printer.Note($"No --dir: working through the server at {ServerUrl}.");
            return false;
        }

        // Design § 0: an offline verb never creates a store. The probe opens only a directory that holds one.
        RequireStore(DataDirectory);
        try
        {
            // BOOTSTRAP: the tool opens the store before anything serves it (playbook § 6, rule 4); opening is synchronous.
            _engine = CrystalEngine.Open(DataDirectory);
            return true;
        }
        catch (StorageLockedException) when (!ForceOffline)
        {
            _printer.Note($"A server holds {DataDirectory}: working through it at {ServerUrl}.");
            return false;
        }
        catch (StorageLockedException e)
        {
            throw new BusyException($"--offline: {e.Message}");
        }
        catch (InvalidDataException e)
        {
            throw new DataDirectoryException(e.Message);
        }
    }

    /// <summary>The backup root, for a verb that works on it offline.</summary>
    public string RequireRoot(string why) =>
        Root ?? throw new UsageException($"--root is required {why}: the backup root's absolute path.");

    /// <summary>The server's admin client. <paramref name="waiting"/> gives one with no request timeout, for a backup that waits.</summary>
    public IStowAdminClient Admin(bool waiting = false)
    {
        var token = FindToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            // Spec 006 R1.4, spec 002 R7.3: the three places, by name.
            var third = ConfigPath is null
                ? $"{AdminTokenFileName} beside the server's configuration file (none was given: name it with --config or {ConfigVariable})"
                : $"'{AdminTokenFile}'";
            throw new UsageException($"Online needs an admin token, and none was found: tried --token, STOWDB_TOKEN and {third}.");
        }

        if (waiting)
        {
            _waiting ??= new StowClient(new StowClientOptions { BaseUrl = ServerUrl, AuthToken = token, Timeout = System.Threading.Timeout.InfiniteTimeSpan });
            return _waiting.Admin;
        }

        _client ??= new StowClient(new StowClientOptions { BaseUrl = ServerUrl, AuthToken = token });
        return _client.Admin;
    }

    /// <summary>Whether a server could be asked: a token is at hand.</summary>
    public bool CanGoOnline => !ForceOffline && !string.IsNullOrWhiteSpace(FindToken());

    /// <summary>Where the server's first admin token is, when a configuration file was given.</summary>
    private string? AdminTokenFile => ConfigPath is null ? null : Path.Combine(Path.GetDirectoryName(ConfigPath)!, AdminTokenFileName);

    /// <summary>The admin token: <c>--token</c>, else <c>STOWDB_TOKEN</c>, else <c>admin.token</c> beside the configuration file.</summary>
    private string? FindToken()
    {
        if (NotEmpty(Token) is { } given)
        {
            return given;
        }

        if (NotEmpty(Environment.GetEnvironmentVariable("STOWDB_TOKEN")) is { } fromEnvironment)
        {
            return fromEnvironment;
        }

        try
        {
            return AdminTokenFile is { } file && File.Exists(file) ? NotEmpty(File.ReadAllText(file).Trim()) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The file is readable only by the server's account and Administrators (spec 002 R6.1).
            throw new UsageException($"The admin token file '{AdminTokenFile}' could not be read: {e.Message} Run as an administrator, or give the token with --token or STOWDB_TOKEN.");
        }
    }

    /// <summary>
    /// Where the tool reaches the server it was configured for: on this machine, at the API's port. A server that
    /// listens on every interface is reached on loopback.
    /// </summary>
    private static string UrlOf(EndpointOptions api)
    {
        var host = api.Host;
        if (IPAddress.TryParse(host, out var address))
        {
            if (address.Equals(IPAddress.Any))
            {
                host = "127.0.0.1";
            }
            else if (address.Equals(IPAddress.IPv6Any))
            {
                host = "[::1]";
            }
            else if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                host = $"[{address}]";
            }
        }

        return $"{(api.Tls.Enabled ? "https" : "http")}://{host}:{api.Port}";
    }

    private static string? NotEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static void RequireStore(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new DataDirectoryException($"The data directory '{directory}' does not exist. Give --dir the server's data directory.");
        }

        // Every StowDB store holds -sys-, so it has at least one database folder.
        if (!Directory.EnumerateDirectories(directory, "db-*").Any())
        {
            throw new DataDirectoryException($"'{directory}' holds no StowDB store. Give --dir the server's data directory; the tools never create one.");
        }
    }

    private static string? Full(string? path) => string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _waiting?.Dispose();
        if (_engine is not null)
        {
            await _engine.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>A backup is running, or the root or the data directory is held (exit 8).</summary>
public sealed class BusyException(string message) : Exception(message);

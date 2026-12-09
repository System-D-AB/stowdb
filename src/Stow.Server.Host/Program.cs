// Origin: Highway, src/Highway.Server.Host/Program.cs (spec 002 design § 2). Changed: StowDB's names and ports;
// without the cluster verbs, --compact and --wipe-data; a data-directory failure is recognised by its type, never by
// the words of its message.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Stow.Engine;
using Stow.Hosting;
using Stow.Server.Hosting;
using Stow.Server.Host.Service;
using Stow.Storage.Crystal;

namespace Stow.Server.Host;

/// <summary>
/// <c>stowdbs</c>: the StowDB server as a standalone executable (spec 002 R1). It hosts the same
/// <see cref="StowServerApp"/> the development host does, on the same engine, and adds configuration loading, logs,
/// service lifetime and the verbs. It adds no database behaviour.
/// </summary>
public static class Program
{
    /// <summary>Entry point. Returns an exit code from <see cref="ExitCodes"/>.</summary>
    public static Task<int> Main(string[] args) => RunAsync(args);

    /// <summary>
    /// Dispatches the command line. Verbs are handled before any host exists; with no verb the process runs the
    /// server. <paramref name="environment"/> can be given by a test; null means the process's own.
    /// </summary>
    internal static async Task<int> RunAsync(string[] args, IDictionary? environment = null)
    {
        HostArguments parsed;
        try
        {
            parsed = HostArguments.Parse(args);
        }
        catch (CommandLineException e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine("Known arguments:");
            Console.Error.WriteLine(Usage());
            return ExitCodes.Unexpected;
        }

        if (parsed.ShowVersion)
        {
            PrintVersion(Console.Out);
            return ExitCodes.Success;
        }

        if (parsed.Verb is not null)
        {
            return ServiceVerbs.Dispatch(parsed);
        }

        environment ??= Environment.GetEnvironmentVariables();
        LoadedConfiguration loaded;
        try
        {
            var configPath = parsed.ConfigPath ?? DiscoverConfigFile();
            loaded = ConfigurationLoader.Load(configPath, environment, parsed.Port, parsed.BindAddress, parsed.DataDir);

            // R3.2: with no data directory configured, the data is beside the executable.
            if (string.IsNullOrWhiteSpace(loaded.Options.DataDir))
            {
                loaded.Options.DataDir = Path.Combine(AppContext.BaseDirectory, "data");
                loaded.Options.Backup.Validate(loaded.Options.DataDir);
            }

            if (parsed.Validate)
            {
                Console.WriteLine(loaded.SourcePath is null
                    ? $"No configuration file found: showing code defaults with environment and command-line overrides. {LookedIn()}"
                    : $"Configuration file: {loaded.SourcePath}");
                EffectiveConfigurationPrinter.Print(loaded.Options, Console.Out);
                return ExitCodes.Success;
            }

            if (loaded.SourcePath is null)
            {
                Console.Error.WriteLine(
                    $"warning: no {ConfigurationLoader.FileName} found. {LookedIn()} Running with code defaults: " +
                    $"loopback, API port {loaded.Options.Api.Port}, data in '{loaded.Options.DataDir}'.");
            }
        }
        catch (ConfigurationException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.ConfigurationInvalid;
        }

        // Run mode: the data directory, the host, then serve until Ctrl+C, SIGTERM or a service stop.
        try
        {
            var tokenDirectory = loaded.SourcePath is null ? AppContext.BaseDirectory : Path.GetDirectoryName(loaded.SourcePath)!;
            await using var host = HostFactory.Create(loaded.Options, tokenDirectory, HostLogging.ResolveLogDirectory(), environment);
            host.Announce(loaded.SourcePath);
            await host.App.RunAsync().ConfigureAwait(false);   // blocks; the graceful stop closes the engine (EngineLifetime)
            return ExitCodes.Success;
        }
        catch (Exception e) when (DataDirectoryFailure(e) is { } message)
        {
            Console.Error.WriteLine(message);
            return ExitCodes.DataDirectoryUnusable;
        }
        catch (Exception e) when (e is ConfigurationException or SecurityPostureException)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.ConfigurationInvalid;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Unexpected;
        }
    }

    /// <summary>
    /// Configuration discovery (R3.2): the working directory first (where the operator is standing), then its
    /// <c>config/</c>, then beside the executable, then its <c>config/</c>. An explicit <c>--config</c> always wins and
    /// never reaches this method.
    /// </summary>
    internal static string? DiscoverConfigFile() => DiscoveryCandidates().FirstOrDefault(File.Exists);

    private static string[] DiscoveryCandidates() =>
    [
        Path.Combine(Directory.GetCurrentDirectory(), ConfigurationLoader.FileName),
        Path.Combine(Directory.GetCurrentDirectory(), "config", ConfigurationLoader.FileName),
        Path.Combine(AppContext.BaseDirectory, ConfigurationLoader.FileName),
        Path.Combine(AppContext.BaseDirectory, "config", ConfigurationLoader.FileName),
    ];

    private static string LookedIn() =>
        $"Looked for: {string.Join("; ", DiscoveryCandidates().Distinct(StringComparer.OrdinalIgnoreCase))}.";

    /// <summary>
    /// The operator-fixable class, by type (R1.7): the directory is held by another process, holds a store of a
    /// format this build does not read, or is refused by its path. The message is the cause's own; the host maps the
    /// code and never paraphrases a storage error.
    /// </summary>
    private static string? DataDirectoryFailure(Exception e) => e switch
    {
        StorageLockedException locked => locked.Message,
        InvalidDataException format => format.Message,
        DataDirectoryException directory => directory.Message,
        _ => null,
    };

    /// <summary>
    /// The product version, the storage format and the runtime identifier (R1.3): an operator upgrading in place can
    /// ask both executables, the server and the tools, what they are before touching data.
    /// </summary>
    internal static void PrintVersion(TextWriter writer)
    {
        writer.WriteLine($"stowdbs {ProductVersion()}");
        writer.WriteLine($"  storage format : {CrystalEngine.StorageFormat}");
        writer.WriteLine($"  runtime        : {RuntimeInformation.RuntimeIdentifier}");
    }

    internal static string ProductVersion()
    {
        var assembly = typeof(Program).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
               ?? assembly.GetName().Version?.ToString()
               ?? "unknown";
    }

    internal static string Usage() => """
          --version                 print version, storage format and runtime, then exit
          --validate                load and validate the configuration, print it with secrets masked, exit
          --config <path>           configuration file (default: stowdb.json here, in config/, or beside the executable)
          --port <n>                override api.port
          --bind <addr>             override api.host
          --data-dir <path>         override dataDir
          --install [--start]       install as a Windows service
          --uninstall               stop if running, then remove the service
          --status                  report the service's state
          --start | --stop          control an installed service
          --service-name <name>     the service a verb acts on (default: StowDB)
          --service-display <name>  the service's display name, with --install
        """;
}

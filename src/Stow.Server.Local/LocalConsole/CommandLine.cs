using System;
using System.IO;
using Stow.Server.Hosting;

namespace Stow.Server.Local.LocalConsole;

/// <summary>
/// Parsed command line options for the stowdb-local console host (R2.4, E4).
/// </summary>
public sealed class CommandLineOptions
{
    public string DataDir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".stowdb", "data");
    public int Port { get; set; } = StowLocal.DefaultPersistentPort;
    public bool EnableExplorer { get; set; } = true;
    public bool AllowCloudSync { get; set; }
    public bool AllowNetworkPath { get; set; }
    public bool ShowHelp { get; set; }

    /// <summary>Spec 002 R11.1: the backup root (spec 005 R1); unset, the backup endpoints answer backup_not_configured.</summary>
    public string BackupRoot { get; set; }

}

/// <summary>
/// Command line and environment variable parser enforcing precedence:
/// CLI argument > environment variable (STOWDB_*) > default (R2.4, E4).
/// </summary>
public static class CommandLine
{
    public static CommandLineOptions Parse(string[] args)
    {
        var options = new CommandLineOptions();

        // 1. Apply Environment Variables (STOWDB_*)
        var envDir = Environment.GetEnvironmentVariable("STOWDB_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            options.DataDir = envDir;

        var envPort = Environment.GetEnvironmentVariable("STOWDB_PORT");
        if (int.TryParse(envPort, out var p))
            options.Port = p;

        var envExp = Environment.GetEnvironmentVariable("STOWDB_EXPLORER");
        if (bool.TryParse(envExp, out var exp))
            options.EnableExplorer = exp;

        var envCloud = Environment.GetEnvironmentVariable("STOWDB_ALLOW_CLOUD_SYNC");
        if (bool.TryParse(envCloud, out var cloud))
            options.AllowCloudSync = cloud;

        var envNet = Environment.GetEnvironmentVariable("STOWDB_ALLOW_NETWORK_PATH");
        if (bool.TryParse(envNet, out var net))
            options.AllowNetworkPath = net;

        // 2. Apply CLI Arguments (overrides environment)
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                var arg = args[i];

                if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase))
                {
                    options.ShowHelp = true;
                    return options;
                }

                if (arg.Equals("--dir", StringComparison.OrdinalIgnoreCase) || arg.Equals("-d", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                        options.DataDir = args[++i];
                }
                else if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                {
                    options.DataDir = arg.Substring(6);
                }
                else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase) || arg.Equals("-p", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && int.TryParse(args[++i], out var portVal))
                        options.Port = portVal;
                }
                else if (arg.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(arg.Substring(7), out var portVal))
                        options.Port = portVal;
                }
                else if (arg.Equals("--explorer", StringComparison.OrdinalIgnoreCase) || arg.Equals("-e", StringComparison.OrdinalIgnoreCase))
                {
                    options.EnableExplorer = true;
                }
                else if (arg.Equals("--no-explorer", StringComparison.OrdinalIgnoreCase))
                {
                    options.EnableExplorer = false;
                }
                else if (arg.Equals("--backup-root", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                        options.BackupRoot = args[++i];
                }
                else if (arg.StartsWith("--backup-root=", StringComparison.OrdinalIgnoreCase))
                {
                    options.BackupRoot = arg.Substring(14);
                }
                else if (arg.Equals("--allow-cloud-sync", StringComparison.OrdinalIgnoreCase))
                {
                    options.AllowCloudSync = true;
                }
                else if (arg.Equals("--allow-network-path", StringComparison.OrdinalIgnoreCase))
                {
                    options.AllowNetworkPath = true;
                }
                else if (arg.Equals("--host", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("--host=", StringComparison.OrdinalIgnoreCase))
                {
                    // R3.1, R3.4, E6: Non-loopback is refused by name, pointing to installed server
                    throw new DataDirectoryException(
                        "Binding a custom network interface is not supported in StowDB.Local (R3.1, R3.4). " +
                        "StowDB.Local is designed for local development on loopback only. " +
                        "For production non-loopback deployment with TLS and user management, install the StowDB server (stowdbs).");
                }
            }
        }

        return options;
    }

    public static string GetHelpText()
    {
        return """
            StowDB.Local — Development Server (v2). For production, install the StowDB server (stowdbs).
            Usage: stowdb-local [options]

            Options:
              -d, --dir <path>          Data directory path (default: ~/.stowdb/data)
              -p, --port <port>         API listener port (default: 5500)
              -e, --explorer            Enable Explorer web UI on port+1 (default: true)
                  --no-explorer         Disable Explorer web UI
                  --backup-root <path>  Backup root, so the backup endpoints and stowdb backup work (default: none)
                  --allow-cloud-sync    Allow data directory inside OneDrive/Dropbox/iCloud/GDrive
                  --allow-network-path  Allow data directory on network/UNC paths
              -h, --help                Show this help and exit

            Environment Variables:
              STOWDB_DATA_DIR           Data directory path
              STOWDB_PORT               Port number
              STOWDB_EXPLORER           Enable or disable Explorer (true/false)
              STOWDB_ALLOW_CLOUD_SYNC   Allow cloud-synced path (true/false)
              STOWDB_ALLOW_NETWORK_PATH Allow network/UNC path (true/false)
            """;
    }
}

using System;
using System.Threading;
using System.Threading.Tasks;
using Stow.Hosting;
using Stow.Server.Hosting;

namespace Stow.Server.Local.LocalConsole;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        CommandLineOptions options;
        try
        {
            options = CommandLine.Parse(args);
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine($"[ERROR] Configuration error: {ex.Message}");
            Console.ResetColor();
            return 1;
        }

        if (options.ShowHelp)
        {
            Console.WriteLine(CommandLine.GetHelpText());
            return 0;
        }

        var localOptions = new StowLocalOptions
        {
            DataDir = options.DataDir,
            Port = options.Port,
            EnableExplorer = options.EnableExplorer,
            AllowCloudSync = options.AllowCloudSync,
            AllowNetworkPath = options.AllowNetworkPath,
            Backup = string.IsNullOrWhiteSpace(options.BackupRoot) ? null : new BackupOptions { Root = System.IO.Path.GetFullPath(options.BackupRoot) }
        };

        StowLocal server = null;
        var cts = new CancellationTokenSource();

        Console.CancelKeyPress += (sender, eventArgs) =>
        {
            eventArgs.Cancel = true;
            Console.WriteLine("\n[INFO] Graceful shutdown initiated...");
            cts.Cancel();
        };

        try
        {
            server = await StowLocal.StartAsync(localOptions);
        }
        catch (DataDirectoryLockedException ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine($"[ERROR] {ex.Message}");
            Console.ResetColor();
            return 2;
        }
        catch (DataDirectoryException ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine($"[ERROR] {ex.Message}");
            Console.ResetColor();
            return 3;
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine($"[ERROR] Failed to start StowDB.Local: {ex.Message}");
            Console.ResetColor();
            return 1;
        }

        var explorerUri = options.EnableExplorer
            ? new Uri($"http://127.0.0.1:{server.ServerOptions.Explorer.Port}")
            : null;

        Banner.Print(server.ServerOptions.DataDir, server.ApiUri, explorerUri, server.AdminToken);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected on Ctrl+C
        }

        try
        {
            Console.WriteLine("[INFO] Closing engine and releasing directory lock...");
            await server.DisposeAsync();
            Console.WriteLine("[INFO] StowDB.Local stopped successfully.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Error.WriteLine($"[ERROR] Error during shutdown: {ex.Message}");
            Console.ResetColor();
            return 4;
        }
    }
}

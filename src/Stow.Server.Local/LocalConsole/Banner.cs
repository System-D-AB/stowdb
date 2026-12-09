using System;

namespace Stow.Server.Local.LocalConsole;

/// <summary>
/// Formats the startup banner for the console host (R2.2, R3.5, E2).
/// Displays resolved data directory, bound URL, admin token, and development warning.
/// </summary>
public static class Banner
{
    public static void Print(string resolvedDataDir, Uri apiUri, Uri explorerUri, string adminToken)
    {
        var line = new string('=', 64);
        Console.WriteLine(line);
        Console.WriteLine("  StowDB.Local — Development Host (v2)");
        Console.WriteLine("  [WARNING: Development use only. Not for production deployment]");
        Console.WriteLine("  For production, install the StowDB server: stowdbs.");
        Console.WriteLine(line);
        Console.WriteLine($"  Data Directory : {resolvedDataDir}");
        Console.WriteLine($"  API URL        : {apiUri}");
        if (explorerUri != null)
        {
            Console.WriteLine($"  Explorer URL   : {explorerUri}");
        }
        Console.WriteLine($"  Admin Token    : {adminToken}");
        Console.WriteLine(line);
        Console.WriteLine("  Press Ctrl+C to shut down cleanly.");
        Console.WriteLine();
    }
}

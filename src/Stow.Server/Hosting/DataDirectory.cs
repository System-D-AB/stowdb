using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Stow.Server.Hosting;

/// <summary>
/// Exception thrown when data directory validation fails or is refused (R4).
/// </summary>
public class DataDirectoryException : Exception
{
    public DataDirectoryException(string message) : base(message) { }
}

/// <summary>
/// Exception thrown when another process holds the directory lock (R5.2, C25).
/// </summary>
public sealed class DataDirectoryLockedException : DataDirectoryException
{
    public string Path { get; }

    public DataDirectoryLockedException(string path, string message) : base(message)
    {
        Path = path;
    }
}

/// <summary>
/// Validates, resolves, and manages the StowDB data directory (R4, R5). Both hosts use it: the server executable
/// and the development host (spec 002 A3).
/// </summary>
public static class DataDirectory
{
    /// <summary>
    /// Resolves path to an absolute path (R4.1, C1).
    /// </summary>
    public static string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path cannot be null or empty.", nameof(path));

        return Path.GetFullPath(path);
    }

    /// <summary>
    /// Validates data directory path against cloud-synced and UNC network paths (R4.3, R4.4, C2, C3).
    /// </summary>
    public static void ValidatePath(string resolvedPath, bool allowCloudSync = false, bool allowNetworkPath = false)
    {
        ArgumentNullException.ThrowIfNull(resolvedPath);

        // R4.4, C3: Refuse UNC / network path
        if (!allowNetworkPath)
        {
            if (resolvedPath.StartsWith(@"\\") || (Uri.TryCreate(resolvedPath, UriKind.Absolute, out var uri) && uri.IsUnc))
            {
                throw new DataDirectoryException(
                    $"Network or UNC path refused (R4.4): '{resolvedPath}'. " +
                    "Unreliable network file locking risks database corruption. Use --allow-network-path to override.");
            }
        }

        // R4.3, C2: Refuse cloud-synced path (OneDrive, Dropbox, iCloud, Google Drive)
        if (!allowCloudSync)
        {
            if (IsCloudSyncedPath(resolvedPath, out var providerName))
            {
                throw new DataDirectoryException(
                    $"Cloud-synced path refused (R4.3): '{resolvedPath}' appears to be synced with {providerName}. " +
                    "File-level sync of a live LSM tree corrupts the database. Use --allow-cloud-sync to override.");
            }
        }
    }

    /// <summary>
    /// Checks if a path is located inside a known cloud-synced directory.
    /// </summary>
    public static bool IsCloudSyncedPath(string path, out string providerName)
    {
        providerName = null;

        var normalized = path.Replace('/', '\\');

        // Check path components
        if (normalized.Contains(@"\OneDrive\", StringComparison.OrdinalIgnoreCase) || normalized.EndsWith(@"\OneDrive", StringComparison.OrdinalIgnoreCase))
        {
            providerName = "OneDrive";
            return true;
        }

        if (normalized.Contains(@"\Dropbox\", StringComparison.OrdinalIgnoreCase) || normalized.EndsWith(@"\Dropbox", StringComparison.OrdinalIgnoreCase))
        {
            providerName = "Dropbox";
            return true;
        }

        if (normalized.Contains(@"\Google Drive\", StringComparison.OrdinalIgnoreCase) || normalized.Contains(@"\GoogleDrive\", StringComparison.OrdinalIgnoreCase))
        {
            providerName = "Google Drive";
            return true;
        }

        if (normalized.Contains(@"\iCloudDrive\", StringComparison.OrdinalIgnoreCase) || normalized.Contains(@"\iCloud~\", StringComparison.OrdinalIgnoreCase))
        {
            providerName = "iCloud";
            return true;
        }

        // Check environment variable sync roots on Windows
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive) && normalized.StartsWith(oneDrive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            providerName = "OneDrive";
            return true;
        }

        var oneDriveConsumer = Environment.GetEnvironmentVariable("OneDriveConsumer");
        if (!string.IsNullOrEmpty(oneDriveConsumer) && normalized.StartsWith(oneDriveConsumer.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            providerName = "OneDrive";
            return true;
        }

        var oneDriveCommercial = Environment.GetEnvironmentVariable("OneDriveCommercial");
        if (!string.IsNullOrEmpty(oneDriveCommercial) && normalized.StartsWith(oneDriveCommercial.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            providerName = "OneDrive";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Ensures the data directory exists, creating the leaf without recursive parent creation if parent absent (R4.2, C1).
    /// </summary>
    public static void EnsureDirectoryExists(string resolvedPath)
    {
        if (Directory.Exists(resolvedPath))
            return;

        var parent = Directory.GetParent(resolvedPath);
        if (parent != null && !parent.Exists)
        {
            throw new DataDirectoryException(
                $"Parent directory does not exist: '{parent.FullName}'. " +
                "Refusing recursive directory creation without explicit configuration (R4.2).");
        }

        Directory.CreateDirectory(resolvedPath);
    }

    /// <summary>
    /// Translates the store's refusal of a directory another process holds into a named data-directory error (C25).
    /// </summary>
    public static bool TryTranslateLockException(Exception ex, string dataDir, out DataDirectoryLockedException lockedException)
    {
        lockedException = null;

        if (ex is Stow.Engine.StorageLockedException storageLocked)
        {
            lockedException = new DataDirectoryLockedException(dataDir, storageLocked.Message);
            return true;
        }

        var message = ex.Message;
        if (message.Contains("LOCK: Resource temporarily unavailable", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("LOCK", StringComparison.OrdinalIgnoreCase) && message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("No locks available", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("lock", StringComparison.OrdinalIgnoreCase) && message.Contains("held", StringComparison.OrdinalIgnoreCase))
        {
            lockedException = new DataDirectoryLockedException(
                dataDir,
                $"Data directory locked (R5.2, C25): The directory '{dataDir}' is locked by another running StowDB process. " +
                "Only one process may open a database at a time. Stop the other process or specify a different data directory.");
            return true;
        }

        return false;
    }
}

// Origin: Highway, src/Highway.Server.Host/HostLogging.cs (spec 002 design § 2). Changed: the file name.
using System;
using System.IO;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Stow.Server.Host;

/// <summary>
/// File logging for the packaged server (spec 002 R8.1). A server installed as a Windows service has no console (its
/// standard output is discarded by the Service Control Manager), so without a file the operator has no readable log.
/// This writes rolling daily files, and the console as well, so an interactive run still streams.
///
/// <para>By convention there is <b>no setting</b> for the directory (R2.4): the distribution lays out
/// <c>bin/stowdbs</c> with a sibling <c>logs/</c>, and the executable's base directory is <c>bin/</c>, so
/// <c>{base}/../logs</c> is that folder whatever the process's working directory is (for a service, <c>System32</c>).</para>
/// </summary>
internal static class HostLogging
{
    public const string FilePattern = "stowdb-.log";

    private const string OutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// The directory the server writes its log files to: the distribution's <c>logs/</c>, a sibling of the
    /// <c>bin/</c> the executable runs from. Resolved from the executable, never the working directory.
    /// </summary>
    public static string ResolveLogDirectory(string? baseDirectory = null) =>
        Path.GetFullPath(Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "..", "logs"));

    /// <summary>
    /// The Serilog logger behind the host's <c>ILogger&lt;T&gt;</c>: the console, and daily-rolling files in
    /// <paramref name="logDirectory"/>, also rolled at 1 GB, 31 kept, so the folder never grows without bound.
    /// Microsoft's categories are at Warning, except the host's lifetime.
    /// </summary>
    public static Logger CreateLogger(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);
        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console(outputTemplate: OutputTemplate)
            .WriteTo.File(
                path: Path.Combine(logDirectory, FilePattern),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 31,
                fileSizeLimitBytes: 1L * 1024 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                shared: true,
                outputTemplate: OutputTemplate)
            .CreateLogger();
    }
}

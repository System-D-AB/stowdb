using System.Reflection;

namespace Stow.Server.Hosting;

/// <summary>
/// The server's own version, read from the assembly rather than written down.
///
/// A hard-coded version string is a version string that goes stale, and this one is published
/// on an endpoint clients use to decide compatibility — the worst place for a number nobody
/// remembers to bump.
/// </summary>
public static class ServerVersion
{
    public static string Value { get; } =
        typeof(ServerVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(ServerVersion).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";
}

// Origin: Highway, src/Highway.Client.Hosting/ServiceIdentity.cs and src/Highway.Server.Host/WindowsServiceManager.cs
// (spec 002 design § 2). Changed: StowDB's defaults; the name comes from the verb's option or the default, with no
// third source, since this is one executable and not a library for any application.
using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Stow.Hosting;

namespace Stow.Server.Host.Service;

/// <summary>
/// The service a verb acts on: its name in the Service Control Manager, and what the manager shows for it.
/// Validated before any system call.
/// </summary>
internal sealed partial class ServiceIdentity
{
    public const string DefaultName = "StowDB";
    public const string DefaultDisplayName = "StowDB Server";
    public const string DefaultDescription = "StowDB document database server.";

    private ServiceIdentity(string name, string displayName, string description)
    {
        Name = name;
        DisplayName = displayName;
        Description = description;
    }

    public string Name { get; }
    public string DisplayName { get; }
    public string Description { get; }

    /// <summary>
    /// The identity for <c>--service-name</c> and <c>--service-display</c>, each defaulting to StowDB's own. A second
    /// server on one host is given its own name (R4.6); its display name then defaults to that name.
    /// </summary>
    public static ServiceIdentity Resolve(string? name, string? displayName)
    {
        var resolved = name ?? DefaultName;
        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw new CommandLineException("--service-name cannot be empty.");
        }

        if (resolved.Length > 256)
        {
            throw new CommandLineException($"--service-name '{resolved}' is longer than 256 characters.");
        }

        if (!ValidServiceName().IsMatch(resolved))
        {
            throw new CommandLineException(
                $"--service-name '{resolved}' has a character a service name cannot hold. Use letters, digits, hyphens, underscores and dots.");
        }

        return new ServiceIdentity(resolved, displayName ?? (name is null ? DefaultDisplayName : resolved), DefaultDescription);
    }

    /// <summary>
    /// Letters, digits, hyphens, underscores and dots: what both the Service Control Manager and a systemd unit name
    /// accept. No spaces, no slashes, no control characters.
    /// </summary>
    [GeneratedRegex(@"^[a-zA-Z0-9._\-]+$")]
    private static partial Regex ValidServiceName();
}

/// <summary>Turns a parsed service verb into the Service Control Manager call (spec 002 R1.6).</summary>
internal static class ServiceVerbs
{
    public static int Dispatch(HostArguments args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine(
                $"{args.Verb} drives the Windows Service Control Manager, and this is not Windows. " +
                "On Linux, install the systemd unit with: sudo bash scripts/install-service.sh");
            return ExitCodes.PlatformUnsupported;
        }

        return DispatchWindows(args);
    }

    [SupportedOSPlatform("windows")]
    private static int DispatchWindows(HostArguments args)
    {
        ServiceIdentity identity;
        try
        {
            identity = ServiceIdentity.Resolve(args.ServiceName, args.ServiceDisplayName);
        }
        catch (CommandLineException e)
        {
            Console.Error.WriteLine(e.Message);
            return ExitCodes.Unexpected;
        }

        // The service is started as: stowdbs --config <path>. The path is absolute already (HostArguments).
        var passthrough = new List<string>();
        if (args.ConfigPath is not null)
        {
            passthrough.Add("--config");
            passthrough.Add(args.ConfigPath);
        }

        return WindowsServiceManager.Dispatch(args.Verb![2..], identity, [.. passthrough], args.StartAfterInstall);
    }
}

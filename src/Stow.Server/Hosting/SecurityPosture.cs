using Stow.Hosting;
using System;
using System.Text;
using Stow.Engine;

namespace Stow.Server.Hosting;

/// <summary>
/// Exception thrown when server configuration violates security requirements.
/// </summary>
public sealed class SecurityPostureException : Exception
{
    public SecurityPostureException(string message) : base(message) { }
}

/// <summary>
/// Security posture guard and status reporting.
/// Enforces binding rules (R2.2, R2.4) before any socket is bound.
/// </summary>
public static class SecurityPosture
{
    /// <summary>
    /// Validates the server options against the security posture rules.
    /// Throws <see cref="SecurityPostureException"/> if an unsafe combination is requested.
    /// </summary>
    public static void Validate(StowServerOptions options, bool hasAdminCredential)
    {
        ArgumentNullException.ThrowIfNull(options);

        // R2.2: Refuse to bind API on non-loopback without admin credential
        if (!options.Api.IsLoopback && !hasAdminCredential)
        {
            throw new SecurityPostureException(
                "Security Posture Violation (R2.2): The server cannot bind to a non-loopback interface without an admin credential configured. " +
                "Bootstrap the server on loopback first to create an admin credential.");
        }

        // R2.4: TLS required for non-loopback API connections
        if (!options.Api.IsLoopback && (options.Api.Tls == null || !options.Api.Tls.Enabled))
        {
            throw new SecurityPostureException(
                "Security Posture Violation (R2.4): TLS is required for non-loopback API listener connections. Plaintext non-loopback traffic is refused.");
        }

        // R2.4 & R2.5: If explorer is enabled and bound to non-loopback, it requires TLS
        if (options.Explorer != null && options.Explorer.Enabled && !options.Explorer.IsLoopback)
        {
            if (options.Explorer.Tls == null || !options.Explorer.Tls.Enabled)
            {
                throw new SecurityPostureException(
                    "Security Posture Violation (R2.4): TLS is required for non-loopback Explorer connections. Plaintext non-loopback explorer traffic is refused.");
            }
        }
    }

    /// <summary>
    /// Generates human-readable startup log describing the security posture (R2.6).
    /// </summary>
    public static string FormatStartupLog(StowServerOptions options, bool hasAdminCredential)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== StowDB Server Host Posture ===");
        sb.AppendLine($"API Endpoint:       {options.Api.Host}:{options.Api.Port} (Loopback: {options.Api.IsLoopback})");
        sb.AppendLine($"API TLS:            {(options.Api.Tls?.Enabled == true ? "Enabled" : "Disabled (Plaintext)")}");
        
        if (options.Explorer?.Enabled == true)
        {
            sb.AppendLine($"Explorer Endpoint:  {options.Explorer.Host}:{options.Explorer.Port} (Loopback: {options.Explorer.IsLoopback})");
            sb.AppendLine($"Explorer TLS:       {(options.Explorer.Tls?.Enabled == true ? "Enabled" : "Disabled (Plaintext)")}");
        }
        else
        {
            sb.AppendLine("Explorer:           Disabled");
        }

        sb.AppendLine($"Admin Credential:   {(hasAdminCredential ? "Configured" : "None (Bootstrap Mode - Loopback Only)")}");
        sb.AppendLine($"Durability:         {options.DurabilityMode.ToString().ToLowerInvariant()}{(options.DurabilityMode == DurabilityMode.Interval ? $" ({options.SyncIntervalMs}ms)" : "")}");

        if (!hasAdminCredential)
        {
            sb.AppendLine("NOTICE: First run detected. Only loopback connections accepted until an admin credential is created.");
        }

        sb.AppendLine("==================================");
        return sb.ToString();
    }
}

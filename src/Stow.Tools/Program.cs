using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client;
using Stow.Engine;
using Stow.Hosting;

namespace Stow.Tools;

/// <summary>
/// Spec 002 R7, 006: <c>stowdb &lt;verb&gt; [options]</c>. The dispatcher reads the verb, runs it, and turns every
/// refusal into its exit code and a message that names the cause and the way forward (R6.3).
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cancel = new CancellationTokenSource();

        // R2.5: Ctrl+C cancels the verb; a second Ctrl+C ends the process as usual.
        Console.CancelKeyPress += (_, e) =>
        {
            if (!cancel.IsCancellationRequested)
            {
                e.Cancel = true;
                cancel.Cancel();
            }
        };

        return await RunAsync(args, Console.Out, Console.Error, cancel.Token).ConfigureAwait(false);
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var json = args.Contains("--json", StringComparer.Ordinal);
        var printer = new Printer(output, error, json);
        try
        {
            if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
            {
                Help(output);
                return args.Length == 0 ? ExitCodes.ConfigurationInvalid : ExitCodes.Success;
            }

            if (args[0] == "--version")
            {
                // Spec 002 R7.5: the storage line is the one stowdbs --version prints, so the two can be compared.
                output.WriteLine($"stowdb {Version(typeof(Program).Assembly)}");
                output.WriteLine($"  storage format : {Stow.Storage.Crystal.CrystalEngine.StorageFormat}");
                output.WriteLine($"  runtime        : {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}");
                return ExitCodes.Success;
            }

            // Options may come before the verb, as in stowdb --config <path> backup (spec 002 R12.3): they are the
            // verb's all the same.
            var leading = 0;
            while (leading < args.Length && args[leading].StartsWith("--", StringComparison.Ordinal) && args[leading].Length > 2)
            {
                var name = args[leading][2..];
                leading += name.Contains('=') || Arguments.IsFlag(name) ? 1 : 2;
            }

            if (leading >= args.Length)
            {
                throw new UsageException("Give a verb. See --help.");
            }

            var verb = args[leading];
            var rest = args.Skip(leading + 1).Concat(args.Take(leading)).ToList();
            if (verb == "backup" && rest.Count > 0 && rest[0] is "list" or "show" or "verify" or "purge")
            {
                verb = "backup " + rest[0];
                rest.RemoveAt(0);
            }

            if (rest.Contains("--help", StringComparer.Ordinal))
            {
                Help(output);
                return ExitCodes.Success;
            }

            var parsed = new Arguments(rest);
            parsed.Flag("json");
            return verb switch
            {
                "backup" => await Verbs.BackupAsync(parsed, printer, ct).ConfigureAwait(false),
                "backup list" => await Verbs.ListAsync(parsed, printer, ct).ConfigureAwait(false),
                "backup show" => await Verbs.ShowAsync(parsed, printer, ct).ConfigureAwait(false),
                "backup verify" => await Verbs.VerifyAsync(parsed, printer, ct).ConfigureAwait(false),
                "backup purge" => await Verbs.PurgeAsync(parsed, printer, ct).ConfigureAwait(false),
                "restore" => await Verbs.RestoreAsync(parsed, printer, ct).ConfigureAwait(false),
                "swap" => await Verbs.SwapAsync(parsed, printer, ct).ConfigureAwait(false),
                "drop" => await Verbs.DropAsync(parsed, printer, ct).ConfigureAwait(false),
                _ => Unknown(verb, printer),
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            var (exit, message) = Map(e);
            printer.Refusal(exit, message);
            return exit;
        }
    }

    /// <summary>R6.2, R6.3: every refusal by name, with its exit code.</summary>
    internal static (int Exit, string Message) Map(Exception e) => e switch
    {
        UsageException u => (ExitCodes.ConfigurationInvalid, u.Message),
        ConfigurationException c => (ExitCodes.ConfigurationInvalid, c.Message),
        ServerRefusal r => (r.Exit, r.Message),
        BusyException b => (ExitCodes.Busy, b.Message),
        DataDirectoryException d => (ExitCodes.DataDirectoryUnusable, d.Message),
        BackupInProgressException b => (ExitCodes.Busy, b.Message),
        StorageLockedException s => (ExitCodes.Busy, s.Message),
        BackupDamagedException d => (ExitCodes.DamageFound, d.Message),
        BackupSetNotFoundException n => (ExitCodes.ConfigurationInvalid, $"{n.Message} List the sets with: stowdb backup list"),
        BackupFormatException f => (ExitCodes.DataDirectoryUnusable, f.Message),
        InvalidDataException i => (ExitCodes.DataDirectoryUnusable, i.Message),
        InvalidParameterException p => (ExitCodes.ConfigurationInvalid, p.Message + (string.IsNullOrWhiteSpace(p.Remedy) ? "" : " " + p.Remedy)),
        InvalidNameException or SystemDatabaseProtectedException or DatabaseAlreadyExistsException or DatabaseNotFoundException
            => (ExitCodes.ConfigurationInvalid, e.Message),
        StowUnauthenticatedException => (ExitCodes.PrivilegeInsufficient, "The server refused the token. Give an admin token with --token or STOWDB_TOKEN, or name the server's stowdb.json with --config so its admin.token is read."),
        StowForbiddenException => (ExitCodes.PrivilegeInsufficient, "The token is not an admin's. Backup and restore need admin on '*'."),
        StowConnectionException c => (ExitCodes.Unexpected, $"Could not reach the server: {c.Message} Is it running? Give its address with --url."),
        StowTimeoutException t => (ExitCodes.Unexpected, t.Message),
        StowServerException s => (new ServerRefusal(s.Error).Exit, new ServerRefusal(s.Error).Message),
        OperationCanceledException => (ExitCodes.Unexpected, "Cancelled."),
        ArgumentException a => (ExitCodes.ConfigurationInvalid, a.Message),
        _ => (ExitCodes.Unexpected, $"Unexpected: {e.GetType().Name}: {e.Message}"),
    };

    private static int Unknown(string verb, Printer printer)
    {
        printer.Refusal(ExitCodes.Unexpected, $"'{verb}' is not a verb. The verbs are: backup, backup list, backup show, backup verify, backup purge, restore, swap, drop.");
        return ExitCodes.Unexpected;
    }

    private static void Help(TextWriter output)
    {
        output.WriteLine("stowdb: StowDB's operator tools.");
        output.WriteLine();
        output.WriteLine("Usage: stowdb <verb> [options]");
        output.WriteLine();
        foreach (var (verb, summary) in Verbs.Summaries)
        {
            output.WriteLine($"  {verb,-52} {summary}");
        }

        output.WriteLine();
        output.WriteLine("Common options:");
        output.WriteLine("  --config <path>   the server's stowdb.json (or STOWDB_CONFIG). It gives the defaults of --dir, --root and --url,");
        output.WriteLine("                    and the admin token is then also read from admin.token beside it.");
        output.WriteLine("  --dir <path>      the data directory. Free, the verb opens it itself (offline); held, it goes through the server (online).");
        output.WriteLine("  --root <path>     the backup root, for offline work and verbs on the root alone.");
        output.WriteLine($"  --url <url>       the server, online (default {ToolContext.DefaultUrl}).");
        output.WriteLine("  --token <token>   an admin token, online (or STOWDB_TOKEN, or admin.token beside --config).");
        output.WriteLine("  --online | --offline   force the choice.");
        output.WriteLine("  --json            one JSON document on standard output; progress stays on standard error.");
        output.WriteLine();
        output.WriteLine("Exit codes: 0 done, 1 unexpected, 2 command line or name refused, 3 data directory unusable,");
        output.WriteLine("            4 token refused, 7 damage found, 8 busy.");
    }

    private static string Version(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? assembly.GetName().Version?.ToString() ?? "unknown";
}

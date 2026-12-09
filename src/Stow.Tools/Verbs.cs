using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client;
using Stow.Client.Admin;
using Stow.Engine;
using Stow.Storage.Crystal;

namespace Stow.Tools;

/// <summary>A refusal a running server sent, with the exit code its code means.</summary>
public sealed class ServerRefusal(StowErrorDetails error) : Exception(Describe(error))
{
    public StowErrorDetails Error { get; } = error;

    public int Exit => Error.Code switch
    {
        "backup_in_progress" => ExitCodes.Busy,
        "backup_damaged" => ExitCodes.DamageFound,
        "unauthenticated" or "forbidden" => ExitCodes.PrivilegeInsufficient,
        "format_version" => ExitCodes.DataDirectoryUnusable,
        "not_found" or "invalid_parameter" or "already_exists" or "name_reserved" or "backup_not_configured" or "conflict"
            => ExitCodes.ConfigurationInvalid,
        _ => ExitCodes.Unexpected,
    };

    private static string Describe(StowErrorDetails e) =>
        $"The server refused ({e.Code}): {e.Message}" + (string.IsNullOrWhiteSpace(e.Remedy) ? "" : $" {e.Remedy}");
}

/// <summary>Spec 006 design § 1: the verbs. Each reads its own options and refuses any it does not take.</summary>
public static class Verbs
{
    private static T Value<T>(StowResult<T> result) =>
        result.IsSuccess ? result.Value! : throw new ServerRefusal(result.Error!);

    // ---- stowdb backup ----

    public static async Task<int> BackupAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        var label = args.Option("label");
        var rate = args.Number("rate-limit");
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(0);

        if (context.OpenStoreOrServer())
        {
            // R2.3: offline, the tool holds the store and calls Crystal itself.
            var root = context.RequireRoot("to back up offline");
            if (CrystalBackups.CheckRoot(root) is { } problem)
            {
                throw new UsageException($"--root: {problem}. Give an empty folder, or one a backup was written to.");
            }

            var backups = new CrystalBackups(context.Engine, new CrystalBackupSettings(
                root, rate is { } mb ? (long)(mb * 1024 * 1024) : null));
            var running = backups.BackupAsync(label, ct);
            while (!running.IsCompleted)
            {
                await Task.WhenAny(running, Task.Delay(1000, CancellationToken.None)).ConfigureAwait(false);
                if (!running.IsCompleted && backups.Running is { } p)
                {
                    printer.Progress(p.DatabasesDone, p.DatabasesTotal, p.BytesCopied);
                }
            }

            try
            {
                printer.Set(SetView.Of(await running.ConfigureAwait(false)), taken: true);
            }
            catch (OperationCanceledException)
            {
                // R2.5
                printer.Note("Cancelled. No set was written; earlier sets are untouched.");
                return ExitCodes.Unexpected;
            }

            return ExitCodes.Success;
        }

        // R2.2: online, the server's own root and limits apply. The request waits for the set; a second asks for progress.
        if (rate is not null)
        {
            printer.Note("--rate-limit is ignored online: the server's backup.rateLimitBytesPerSecond applies.");
        }

        var waiting = context.Admin(waiting: true);
        var admin = context.Admin();
        var started = waiting.StartBackupAsync(label, wait: true, CancellationToken.None);
        var cancelSent = false;
        while (!started.IsCompleted)
        {
            await Task.WhenAny(started, Task.Delay(1000, cancelSent ? CancellationToken.None : ct)).ConfigureAwait(false);
            if (ct.IsCancellationRequested && !cancelSent)
            {
                // R2.5: the server keeps a backup running when a waiting client goes away, so the cancel is explicit.
                cancelSent = true;
                printer.Note("Cancelling the server's backup...");
                await admin.CancelBackupAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else if (!started.IsCompleted && !cancelSent && (await admin.GetRunningBackupAsync(CancellationToken.None).ConfigureAwait(false)).Value is { } p)
            {
                printer.Progress(p.DatabasesDone, p.DatabasesTotal, p.BytesCopied);
            }
        }

        var result = await started.ConfigureAwait(false);
        if (cancelSent && !result.IsSuccess)
        {
            printer.Note("Cancelled. No set was written; earlier sets are untouched.");
            return ExitCodes.Unexpected;
        }

        printer.Set(SetView.Of(Value(result)!), taken: true);
        return ExitCodes.Success;
    }

    // ---- stowdb backup list | show | verify | purge: the root alone, or the server ----

    public static async Task<int> ListAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(0);
        printer.List(await OnRootOrServerAsync(
            context,
            root => ViewOf(CrystalBackups.List(root)),
            async admin => ViewOf(Value(await admin.ListBackupsAsync(ct).ConfigureAwait(false))),
            fallBackToServer: true).ConfigureAwait(false));
        return ExitCodes.Success;
    }

    public static async Task<int> ShowAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        var set = args.Word(0, "the set to show: its id, or latest");
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(1);
        printer.Set(await OnRootOrServerAsync(
            context,
            root => SetView.Of(CrystalBackups.Show(root, CrystalBackups.Resolve(root, set))),
            async admin => SetView.Of(Value(await admin.GetBackupAsync(await ResolveOnlineAsync(admin, set, ct).ConfigureAwait(false), ct).ConfigureAwait(false)))).ConfigureAwait(false));
        return ExitCodes.Success;
    }

    public static async Task<int> VerifyAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        var set = args.Word(0, "the set to verify: its id, or latest");
        var deep = args.Flag("deep");
        var scratch = args.Option("scratch");
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(1);

        if (deep)
        {
            // R3.3
            printer.Note("Deep verify restores each database to scratch (it needs the largest database's size free) and reads every byte.");
        }

        var result = await OnRootOrServerAsync(
            context,
            async root => VerifyView.Of(await CrystalBackups.VerifyAsync(root, CrystalBackups.Resolve(root, set), deep, scratch, ct).ConfigureAwait(false)),
            async admin =>
            {
                if (scratch is not null)
                {
                    throw new UsageException("--scratch is for an offline verify; online, the server verifies under its own root.");
                }

                return VerifyView.Of(Value(await admin.VerifyBackupAsync(await ResolveOnlineAsync(admin, set, ct).ConfigureAwait(false), deep, ct).ConfigureAwait(false)));
            }).ConfigureAwait(false);
        printer.Verify(result);
        return result.Ok ? ExitCodes.Success : ExitCodes.DamageFound;
    }

    public static async Task<int> PurgeAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        var keep = args.Int("keep") ?? throw new UsageException("--keep is required: the number of newest sets to keep.");
        var dryRun = args.Flag("dry-run");
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(0);
        if (keep < 1)
        {
            throw new UsageException($"--keep is {keep}; a purge keeps at least one set.");
        }

        printer.Purge(await OnRootOrServerAsync(
            context,
            root =>
            {
                var plan = CrystalBackups.Purge(root, keep, dryRun);
                return new PurgeView(plan.Kept, plan.Deleted, plan.EnginesDeleted, plan.DryRun);
            },
            async admin =>
            {
                if (dryRun)
                {
                    // The server has no dry run: the plan is read from its listing, newest first.
                    var sets = Value(await admin.ListBackupsAsync(ct).ConfigureAwait(false)).Sets;
                    return new PurgeView(sets.Take(keep).Select(s => s.Id).ToList(), sets.Skip(keep).Select(s => s.Id).ToList(), 0, true);
                }

                var done = Value(await admin.PurgeBackupsAsync(keep, ct).ConfigureAwait(false));
                return new PurgeView(done.Kept, done.Deleted, done.EnginesDeleted, false);
            }).ConfigureAwait(false));
        return ExitCodes.Success;
    }

    // ---- stowdb restore ----

    public static async Task<int> RestoreAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        var set = args.Word(0, "the set to restore: its id, or latest");
        var to = args.Option("to");
        var asName = args.Option("as");
        var databases = args.Options("database");
        var deep = args.Flag("deep");
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(1);

        if (to is not null && asName is not null)
        {
            throw new UsageException("Give --to (a whole server, into a new directory) or --as (one database, as a copy), not both.");
        }

        if (to is not null)
        {
            // R4: a whole server, always offline, never into a directory that holds anything.
            if (context.ForceOnline)
            {
                throw new UsageException("A whole-server restore runs offline: no server runs on a directory being restored.");
            }

            var root = context.RequireRoot("to restore a whole server");
            var target = System.IO.Path.GetFullPath(to);
            var id = CrystalBackups.Resolve(root, set);
            var restored = await CrystalBackups.RestoreServerAsync(root, id, target, databases.Count > 0 ? databases : null, deep, ct).ConfigureAwait(false);
            printer.ServerRestore(
                new ServerRestoreView(restored.SetId, restored.DataDirectory, restored.NodeId, restored.Databases, restored.UsersWithoutGrants, restored.DefaultCreated),
                " (or swap the folders' names)");
            return ExitCodes.Success;
        }

        if (asName is null)
        {
            throw new UsageException("Give --to <new directory> to restore a whole server, or --database <name> --as <new name> to restore one database as a copy.");
        }

        if (databases.Count != 1)
        {
            throw new UsageException("Restoring as a copy takes exactly one --database.");
        }

        var database = databases[0];
        if (context.OpenStoreOrServer())
        {
            var root = context.RequireRoot("to restore offline");
            var id = CrystalBackups.Resolve(root, set);
            await CrystalBackups.RestoreCopyAsync(context.Engine, root, id, database, asName, ct).ConfigureAwait(false);
            printer.RestoreCopy(new RestoreCopyView(id, database, asName));
            return ExitCodes.Success;
        }

        var admin = context.Admin();
        var online = await ResolveOnlineAsync(admin, set, ct).ConfigureAwait(false);
        Value(await admin.RestoreBackupCopyAsync(online, database, asName, ct).ConfigureAwait(false));
        printer.RestoreCopy(new RestoreCopyView(online, database, asName));
        return ExitCodes.Success;
    }

    // ---- stowdb swap, stowdb drop ----

    public static async Task<int> SwapAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        var database = args.Word(0, "the database to swap");
        var with = args.Required("with", "the database to exchange names with");
        var yes = args.Flag("yes");
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(1);

        // R5.2: asks, naming both, unless --yes.
        Confirm(printer, yes, $"Swap the names of '{database}' and '{with}'?", database);
        if (context.OpenStoreOrServer())
        {
            await CrystalBackups.SwapAsync(context.Engine, database, with, ct).ConfigureAwait(false);
        }
        else
        {
            Value(await context.Admin().SwapDatabasesAsync(database, with, ct).ConfigureAwait(false));
        }

        printer.Swap(new SwapView(database, with));
        return ExitCodes.Success;
    }

    public static async Task<int> DropAsync(Arguments args, Printer printer, CancellationToken ct)
    {
        var database = args.Word(0, "the database to drop");
        var yes = args.Flag("yes");
        await using var context = ToolContext.Read(args, printer);
        args.EnsureAllRead(1);

        // R5.3: asks unless --yes. The grants on a dropped database go with it (V52).
        Confirm(printer, yes, $"Drop '{database}' and every document in it? This cannot be undone.", database);
        if (context.OpenStoreOrServer())
        {
            await context.Engine.DropDatabaseAsync(database, ct).ConfigureAwait(false);
        }
        else
        {
            Value(await context.Admin().DropDatabaseAsync(database, ct).ConfigureAwait(false));
        }

        printer.Drop(new DropView(database));
        return ExitCodes.Success;
    }

    // ---- helpers ----

    /// <summary>
    /// A verb on the backup root: offline on <c>--root</c> when given, else through the server. R3.1: when another
    /// process holds the root, a listing asks the server instead, when one can be asked.
    /// </summary>
    private static async Task<T> OnRootOrServerAsync<T>(
        ToolContext context,
        Func<string, Task<T>> offline,
        Func<IStowAdminClient, Task<T>> online,
        bool fallBackToServer = false)
    {
        if (context.ForceOnline || context.Root is null)
        {
            if (context.ForceOffline)
            {
                throw new UsageException("--offline needs --root, the backup root to open.");
            }

            return await online(context.Admin()).ConfigureAwait(false);
        }

        try
        {
            return await offline(context.Root).ConfigureAwait(false);
        }
        catch (BackupInProgressException e) when (fallBackToServer && context.CanGoOnline)
        {
            _ = e;
            return await online(context.Admin()).ConfigureAwait(false);
        }
    }

    private static Task<T> OnRootOrServerAsync<T>(ToolContext context, Func<string, T> offline, Func<IStowAdminClient, Task<T>> online, bool fallBackToServer = false) =>
        OnRootOrServerAsync(context, root => Task.FromResult(offline(root)), online, fallBackToServer);

    private static async Task<string> ResolveOnlineAsync(IStowAdminClient admin, string set, CancellationToken ct)
    {
        if (!string.Equals(set, "latest", StringComparison.OrdinalIgnoreCase))
        {
            return set;
        }

        return Value(await admin.ListBackupsAsync(ct).ConfigureAwait(false)).Sets.FirstOrDefault()?.Id
            ?? throw new UsageException("There is no backup set yet, so 'latest' names none.");
    }

    private static ListView ViewOf(BackupListing l) => new(l.Sets.Select(SetView.Of).ToList(), l.Damaged, l.Stale);

    private static ListView ViewOf(BackupListInfo l) => new(l.Sets.Select(SetView.Of).ToList(), l.Damaged, l.Stale);

    private static void Confirm(Printer printer, bool yes, string question, string expected)
    {
        if (yes)
        {
            return;
        }

        if (Console.IsInputRedirected)
        {
            throw new UsageException($"{question} Not at a terminal, so it cannot ask: pass --yes to confirm.");
        }

        printer.Error.Write($"{question} Type '{expected}' to confirm: ");
        if (!string.Equals(Console.ReadLine()?.Trim(), expected, StringComparison.Ordinal))
        {
            throw new UsageException("Not confirmed; nothing was changed.");
        }
    }

    internal static IReadOnlyList<(string Verb, string Summary)> Summaries { get; } =
    [
        ("backup", "take a set of every database [--label <text>] [--rate-limit <MB/s>]"),
        ("backup list", "the sets, newest first"),
        ("backup show <set|latest>", "one set in full"),
        ("backup verify <set|latest>", "quick, or --deep [--scratch <dir>]; exit 7 on damage"),
        ("backup purge --keep <n>", "keep the newest n sets [--dry-run]"),
        ("restore <set|latest> --to <dir>", "a whole server into a new directory, offline [--database <name>...] [--deep]"),
        ("restore <set|latest> --database <name> --as <new>", "one database as a copy beside the live one"),
        ("swap <database> --with <other>", "exchange two databases' names [--yes]"),
        ("drop <database>", "drop a database [--yes]"),
    ];
}

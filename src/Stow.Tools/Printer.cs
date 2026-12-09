using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Stow.Tools;

/// <summary>
/// Spec 006 R6.1, design § 6: human text by default, one JSON document with <c>--json</c>. Results go to standard
/// output; progress and notes to standard error, so <c>--json</c> output stays clean.
/// </summary>
public sealed class Printer(TextWriter output, TextWriter error, bool json)
{
    public bool Json { get; } = json;

    public TextWriter Error { get; } = error;

    /// <summary>The R2.4 guarantee, in words, printed once with every set a backup took.</summary>
    public const string Guarantee =
        "Every write acknowledged before a database's copy began is in the set; each database is captured at its own moment.";

    public void Note(string line) => Error.WriteLine(line);

    public void Progress(int done, int total, long bytes) =>
        Error.WriteLine($"  {done} of {total} databases, {Size(bytes)} copied");

    public void Set(SetView set, bool taken = false)
    {
        if (Write(set, ToolJson.Default.SetView))
        {
            return;
        }

        output.WriteLine($"Set {set.Id}{(set.Label is null ? "" : $" ({set.Label})")}");
        output.WriteLine($"  node      {set.Node}");
        output.WriteLine($"  started   {Time(set.Started)}");
        output.WriteLine($"  completed {Time(set.Completed)}");
        output.WriteLine($"  size      {Size(set.Bytes)}");
        foreach (var d in set.Databases)
        {
            output.WriteLine($"  {d.Name,-24} {Size(d.Bytes),10}  {d.Files,4} files  sequence {d.Sequence}");
        }

        foreach (var o in set.Omitted)
        {
            output.WriteLine($"  omitted {o.Name}: {o.Reason}");
        }

        if (taken)
        {
            output.WriteLine(Guarantee);
        }
    }

    public void List(ListView list)
    {
        if (Write(list, ToolJson.Default.ListView))
        {
            return;
        }

        if (list.Stale)
        {
            output.WriteLine("A backup holds the root: this is the server's last listing.");
        }

        if (list.Sets.Count == 0)
        {
            output.WriteLine("No backup sets.");
        }

        foreach (var s in list.Sets)
        {
            output.WriteLine($"{s.Id}  {Time(s.Completed)}  {s.Databases.Count,2} databases  {Size(s.Bytes),10}  {s.Label}");
        }

        foreach (var damaged in list.Damaged)
        {
            output.WriteLine($"DAMAGED manifest, never used: {damaged}");
        }
    }

    public void Verify(VerifyView verify)
    {
        if (Write(verify, ToolJson.Default.VerifyView))
        {
            return;
        }

        output.WriteLine($"{(verify.Deep ? "Deep" : "Quick")} verify of {verify.SetId}: {(verify.Ok ? "ok" : "DAMAGED")}");
        foreach (var d in verify.Databases)
        {
            output.WriteLine($"  {d.Name,-24} {(d.Ok ? "ok" : d.Problem)}");
        }
    }

    public void Purge(PurgeView purge)
    {
        if (Write(purge, ToolJson.Default.PurgeView))
        {
            return;
        }

        var verb = purge.DryRun ? "would delete" : "deleted";
        output.WriteLine($"Kept {purge.Kept.Count}: {string.Join(", ", purge.Kept)}");
        output.WriteLine(purge.Deleted.Count == 0 ? $"Nothing {verb}." : $"{(purge.DryRun ? "Would delete" : "Deleted")} {purge.Deleted.Count}: {string.Join(", ", purge.Deleted)}");
        if (purge.DryRun)
        {
            output.WriteLine("Dry run: nothing was deleted.");
        }
    }

    public void ServerRestore(ServerRestoreView r, string dataDirectoryNote)
    {
        if (Write(r, ToolJson.Default.ServerRestoreView))
        {
            return;
        }

        output.WriteLine($"Restored set {r.SetId} into {r.DataDirectory}:");
        foreach (var d in r.Databases)
        {
            output.WriteLine($"  {d}");
        }

        if (r.DefaultCreated)
        {
            output.WriteLine("'default' was not restored; the server will start with an empty 'default'.");
        }

        if (r.UsersWithoutGrants.Count > 0)
        {
            output.WriteLine($"Users left with no grant here (their databases were not restored): {string.Join(", ", r.UsersWithoutGrants)}");
        }

        // R4.5
        output.WriteLine($"The restored directory is its own node ({r.NodeId}). Replicated databases start a fresh history: standbys must rejoin from it.");

        // R4.2: replacing the live data is the operator's step.
        output.WriteLine("Next:");
        output.WriteLine("  1. Stop the server.");
        output.WriteLine($"  2. Point its data directory at {r.DataDirectory}{dataDirectoryNote}.");
        output.WriteLine("  3. Start the server.");
    }

    public void RestoreCopy(RestoreCopyView r)
    {
        if (Write(r, ToolJson.Default.RestoreCopyView))
        {
            return;
        }

        // R5.3: the rollback of one database is three commands.
        output.WriteLine($"Restored '{r.Database}' of set {r.SetId} as '{r.As}', beside the live database.");
        output.WriteLine("To roll back to it:");
        output.WriteLine($"  stowdb swap {r.Database} --with {r.As}");
        output.WriteLine($"  check '{r.Database}', then: stowdb drop {r.As}");
    }

    public void Swap(SwapView s)
    {
        if (!Write(s, ToolJson.Default.SwapView))
        {
            output.WriteLine($"Swapped '{s.Database}' and '{s.With}'.");
        }
    }

    public void Drop(DropView d)
    {
        if (!Write(d, ToolJson.Default.DropView))
        {
            output.WriteLine($"Dropped '{d.Dropped}'.");
        }
    }

    public void Refusal(int exit, string message)
    {
        if (Json)
        {
            output.WriteLine(JsonSerializer.Serialize(new ErrorView(exit, message), ToolJson.Default.ErrorView));
        }

        Error.WriteLine(message);
    }

    /// <summary>Binary units (design § 6): 1.6 GiB.</summary>
    public static string Size(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>Local time, with its offset (design § 6).</summary>
    public static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private bool Write<T>(T value, JsonTypeInfo<T> type)
    {
        if (!Json)
        {
            return false;
        }

        output.WriteLine(JsonSerializer.Serialize(value, type));
        return true;
    }
}

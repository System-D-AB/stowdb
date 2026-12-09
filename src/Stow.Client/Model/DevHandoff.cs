using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Stow.Client;

/// <summary>
/// A note one development process leaves for another: *there is a StowDB at this address, and
/// here is a credential for it*.
///
/// **Why this exists.** A developer pressing F5 gets the sample seeder and the explorer started
/// together, but the seeder mints a fresh random admin token each run — so without a handoff the
/// developer copies a token from one console window into another, every single launch.
///
/// **What it does not do.** It signs nobody in by itself. A reader decides what to do with the
/// note; the explorer uses it only in its Development environment.
///
/// It lives in the client because any application may want to find a local development server,
/// and an application references only <c>Stow.Client</c> (spec 008, R5). The writer (a
/// development host) and the reader (the explorer, or any application) both go through it.
///
/// It lives outside the repository — under the user profile — so it cannot be committed, and it
/// is written only by a **self-hosting development** process.
/// </summary>
public static class DevHandoff
{
    /// <summary>
    /// `%LOCALAPPDATA%/StowDB/dev-handoff.json` on Windows, `~/.local/share/StowDB/...` elsewhere.
    /// Deliberately outside the working tree: a token in a repo is a token in a commit.
    /// </summary>
    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StowDB",
        "dev-handoff.json");

    public sealed record Handoff(string ServerUrl, string Token, string WrittenAtUtc, int ProcessId);

    /// <summary>
    /// Records a running development server. Failure is swallowed on purpose — a handoff is a
    /// convenience, and a seeder that refuses to run because it could not write one would be
    /// trading a real capability for a nicety.
    /// </summary>
    public static void Write(string serverUrl, string token)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(
                new Handoff(serverUrl, token, DateTime.UtcNow.ToString("O"),
                    Environment.ProcessId),
                DevHandoffJson.Default.Handoff));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Reads the note, or null when there is none, it is unreadable, or **the process that wrote
    /// it is gone** — a stale handoff pointing at a dead server is worse than none, because it
    /// sends the developer to debug a connection instead of starting a server.
    /// </summary>
    public static Handoff? Read()
    {
        try
        {
            if (!File.Exists(Path)) return null;

            var handoff = JsonSerializer.Deserialize(File.ReadAllText(Path), DevHandoffJson.Default.Handoff);
            if (handoff is null) return null;

            try
            {
                using var _ = System.Diagnostics.Process.GetProcessById(handoff.ProcessId);
            }
            catch (ArgumentException)
            {
                return null;   // writer is gone
            }

            return handoff;
        }
        catch (IOException) { return null; }
        catch (JsonException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Removes the note. Called when a self-hosting process shuts down.</summary>
    public static void Clear()
    {
        try { if (File.Exists(Path)) File.Delete(Path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Source-generated JSON for the handoff note (playbook § 9).</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DevHandoff.Handoff))]
internal sealed partial class DevHandoffJson : JsonSerializerContext
{
}

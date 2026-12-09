using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Stow.Tools.Tests;

/// <summary>What one run of <c>stowdb</c> did: its exit code, standard output and standard error.</summary>
public sealed record ToolRun(int Exit, string Output, string Error)
{
    public JsonElement Json => JsonDocument.Parse(Output).RootElement.Clone();

    public override string ToString() => $"exit {Exit}\n--- stdout\n{Output}\n--- stderr\n{Error}";
}

/// <summary>
/// Runs the built <c>stowdb</c> (spec 006 R8.1) as its own process, as an operator or a scheduler would, with standard
/// input redirected, so it is never at a terminal. <c>STOWDB_TOKEN</c> is removed from its environment unless a test
/// gives it.
/// </summary>
public static class Tool
{
    private static readonly Lazy<string> Dll = new(() =>
    {
        // The tests' own output folder is …/tests/Stow.Tools.Tests/bin/{configuration}/net10.0/.
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = here.Name;
        var configuration = here.Parent!.Name;
        var repo = here;
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Stow.slnx")))
        {
            repo = repo.Parent;
        }

        var dll = Path.Combine(repo!.FullName, "src", "Stow.Tools", "bin", configuration, framework, "stowdb.dll");
        return File.Exists(dll) ? dll : throw new FileNotFoundException("Build src/Stow.Tools first.", dll);
    });

    public static async Task<ToolRun> RunAsync(IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Dll.Value);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // The machine's own STOWDB_* settings (the token, the configuration, any override) must not reach the tool.
        foreach (var key in new List<string>(start.Environment.Keys))
        {
            if (key.StartsWith("STOWDB_", StringComparison.OrdinalIgnoreCase))
            {
                start.Environment.Remove(key);
            }
        }
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
        return new ToolRun(process.ExitCode, await output, await error);
    }

    public static Task<ToolRun> RunAsync(params string[] args) => RunAsync((IReadOnlyList<string>)args);
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Stow.Server.Local;
using Xunit;

// The examples share one server and set its address in the process's environment, as an application reads it.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Stow.Examples.Tests;

/// <summary>Where the repository and its examples are.</summary>
internal static class Repo
{
    public static string Root { get; } = Find();

    public static string Node => Path.Combine(Root, "examples", "node");

    public static string Guide => Path.Combine(Root, "docs", "guide");

    /// <summary>The StowDB.Client package's readme (spec 020 R3.2), checked as a guide page is.</summary>
    public static string PackageReadme => Path.Combine(Root, "src", "Stow.Client", "README.md");

    public static string DotNet => Path.Combine(Root, "examples", "dotnet", "Stow.Examples");

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Stow.slnx not found above the test output.");
    }

    /// <summary>
    /// The TypeScript examples: every <c>.ts</c> file under <c>examples/node</c> in a folder, by name
    /// (<c>queries/in</c>). The shared files at the top (<c>scene.ts</c>, <c>types.ts</c>) are not examples.
    /// </summary>
    public static List<string> TypeScriptExamples() =>
        Directory.EnumerateFiles(Node, "*.ts", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(Node, path).Replace('\\', '/'))
            .Where(name => name.Contains('/') && !name.EndsWith(".d.ts", StringComparison.Ordinal))
            .Select(name => name[..^3])
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
}

/// <summary>A process's exit code and what it wrote.</summary>
internal sealed record Ran(int Exit, string Output, string Error)
{
    public override string ToString() => $"exit {Exit}\n--- stdout\n{Output}\n--- stderr\n{Error}";

    public static async Task<Ran> RunAsync(string file, IEnumerable<string> args, string workingDirectory, IDictionary<string, string>? environment = null, TimeSpan? timeout = null)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(timeout ?? TimeSpan.FromMinutes(2));
        return new Ran(process.ExitCode, await output, await error);
    }
}

/// <summary>
/// The server every example runs against, started once: the development host on an ephemeral port, with its
/// well-known token. Its address is put in <c>STOWDB_URL</c> and <c>STOWDB_TOKEN</c>, where the examples read it.
/// </summary>
public sealed class ExampleServer : IAsyncLifetime
{
    private StowLocal _server = null!;

    public string Url { get; private set; } = "";

    public string Token { get; private set; } = "";

    public Dictionary<string, string> Environment => new() { ["STOWDB_URL"] = Url, ["STOWDB_TOKEN"] = Token };

    public async Task InitializeAsync()
    {
        // A server as it ships: the example about a page cut short by bytes writes documents large enough to meet the
        // default bound, so it runs against any server.
        _server = await StowLocal.StartAsync();
        Url = _server.ApiUri.ToString().TrimEnd('/');
        Token = StowLocal.WellKnownDevToken;
        System.Environment.SetEnvironmentVariable("STOWDB_URL", Url);
        System.Environment.SetEnvironmentVariable("STOWDB_TOKEN", Token);
    }

    public async Task DisposeAsync() => await _server.DisposeAsync();
}

[CollectionDefinition("examples")]
public sealed class ExamplesCollection : ICollectionFixture<ExampleServer>;

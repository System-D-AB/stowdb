using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;

namespace Stow.Server.Host.Tests;

/// <summary>What one process did: its exit code, standard output and standard error.</summary>
internal sealed record Ran(int Exit, string Output, string Error)
{
    public override string ToString() => $"exit {Exit}\n--- stdout\n{Output}\n--- stderr\n{Error}";
}

/// <summary>
/// One run of <c>scripts/package.ps1</c> for the tests of this class: both archives of a release, written to a
/// temporary folder and unpacked there, as an operator unpacks them. It takes two self-contained publishes.
/// Windows only: the archive checked is the Windows one, and its scripts are run (spec 002 R12.2).
/// </summary>
public sealed class PackagedRelease : IAsyncLifetime
{
    public const string Rid = "win-x64";

    public string Version { get; } = Program.ProductVersion();
    public string Line => Version.Split('.', '-')[0];
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "stowdb-pkg-" + Guid.NewGuid().ToString("N")[..10]);
    public string ServerArchive => Path.Combine(Root, "dist", $"stowdb-server-{Version}-{Rid}.zip");
    public string ToolsArchive => Path.Combine(Root, "dist", $"stowdb-tools-{Version}-{Rid}.zip");

    /// <summary>The unpacked server line: <c>{root}\stowdb\server\{line}</c>.</summary>
    public string ServerLine => Path.Combine(Root, "stowdb", "server", Line);

    /// <summary>The unpacked tools: wherever the operator chose; here beside the server tree.</summary>
    public string Tools => Path.Combine(Root, "stowdb", "tools");

    public bool Built { get; private set; }

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Stow.slnx not found above the test output.");
    }

    public async Task InitializeAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(Root);
        var package = await RunAsync(
            "powershell.exe",
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(RepoRoot(), "scripts", "package.ps1"),
             "-Version", Version, "-Rid", Rid, "-OutputDir", Path.Combine(Root, "dist")],
            timeout: TimeSpan.FromMinutes(10));
        package.Exit.Should().Be(0, package.ToString());

        // As an operator: the server archive into the StowDB root, the tools archive into a folder of their own.
        ZipFile.ExtractToDirectory(ServerArchive, Path.Combine(Root, "stowdb"));
        ZipFile.ExtractToDirectory(ToolsArchive, Tools);
        Built = true;
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Task.CompletedTask;
    }

    internal static async Task<Ran> RunAsync(
        string file, IReadOnlyList<string> args, string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null, TimeSpan? timeout = null)
    {
        using var process = Start(file, args, workingDirectory, environment);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(timeout ?? TimeSpan.FromMinutes(2));
        return new Ran(process.ExitCode, await output, await error);
    }

    internal static Process Start(
        string file, IReadOnlyList<string> args, string? workingDirectory = null, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Path.GetTempPath(),
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // The machine's own STOWDB_* settings must not reach the packaged executables.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("STOWDB_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(key);
        }

        foreach (var (key, value) in environment ?? new Dictionary<string, string?>())
        {
            start.Environment[key] = value;
        }

        return Process.Start(start)!;
    }
}

/// <summary>
/// Spec 002 R12.2 and R12.3 as amended: both archives' layouts, the executables run from them, and the end-to-end run
/// across the two unpacked archives.
/// </summary>
public sealed class PackageLayoutTests(PackagedRelease release) : IClassFixture<PackagedRelease>
{
    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static List<string> Entries(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    [Fact]
    public void TheServerArchive_HoldsTheLineAsTheLayoutPromises()
    {
        if (!release.Built) return;
        var entries = Entries(release.ServerArchive);
        var line = $"server/{release.Line}/";

        entries.Should().OnlyContain(e => e.StartsWith(line, StringComparison.Ordinal), "the archive holds server/{line}/ and nothing beside it (R2.1)");
        entries.Should().NotContain(e => e.Contains('\\'), "zip entries use forward slashes, or the archive does not unpack on Linux and macOS (R10.2)");
        entries.Should().Contain(
        [
            line + "bin/stowdbs.exe", line + "config/stowdb.json", line + "LINE", line + "README.md", line + "LICENSE",
            line + "THIRD-PARTY-NOTICES.md",
            // R10.3: the Windows archive carries the Windows scripts.
            line + "scripts/run.bat", line + "scripts/run.ps1", line + "scripts/install-service.bat",
            line + "scripts/install-service.ps1", line + "scripts/uninstall-service.ps1",
            // Empty directories have entries of their own, or unpacking would drop them (R10.2).
            line + "backups/", line + "data/", line + "logs/",
        ]);
        entries.Where(e => e.StartsWith(line + "scripts/", StringComparison.Ordinal)).Should().HaveCount(5, "only the operator's scripts for this platform (R10.3)");
        entries.Should().NotContain(e => e.EndsWith(".sh", StringComparison.Ordinal) || e.EndsWith(".service", StringComparison.Ordinal));
        entries.Should().NotContain(e => e.Contains("admin.token", StringComparison.OrdinalIgnoreCase), "the token is made on the first start, never shipped");
        entries.Should().NotContain(e => e.Contains("/tools/", StringComparison.Ordinal), "the tools are their own archive (V69 as amended)");
    }

    [Fact]
    public void TheToolsArchive_HoldsTheToolAndItsGuide()
    {
        if (!release.Built) return;
        var entries = Entries(release.ToolsArchive);

        entries.Should().NotContain(e => e.Contains('\\'));
        entries.Should().Contain(["bin/stowdb.exe", "README.md", "LICENSE", "THIRD-PARTY-NOTICES.md"]);
        entries.Should().NotContain(e => e.Contains("Microsoft.AspNetCore", StringComparison.Ordinal), "the tool reads the server's configuration without carrying a web host (A1)");
        entries.Where(e => !e.StartsWith("bin/", StringComparison.Ordinal)).Should().BeEquivalentTo(
            ["README.md", "LICENSE", "THIRD-PARTY-NOTICES.md"], "bin, the guide and the licences, and no LINE file: the line is in --version");
    }

    [Fact]
    public void TheUnpackedLine_IsReadyToRun()
    {
        if (!release.Built) return;

        File.ReadAllText(Path.Combine(release.ServerLine, "LINE")).Should().Be(release.Line, "the service scripts read the line's name from it");
        var shipped = Entries(release.ServerArchive);
        foreach (var empty in new[] { "backups", "data", "logs" })
        {
            Directory.Exists(Path.Combine(release.ServerLine, empty)).Should().BeTrue($"{empty}\\ is present after unpacking");
            shipped.Where(e => e.StartsWith($"server/{release.Line}/{empty}/", StringComparison.Ordinal))
                .Should().Equal([$"server/{release.Line}/{empty}/"], $"{empty}\\ ships empty (R10.1)");
        }

        var guide = File.ReadAllText(Path.Combine(release.ServerLine, "README.md"));
        guide.Should().Contain($"StowDB {release.Version}").And.Contain($@"server\{release.Line}\");
        guide.Should().NotContain("{version}").And.NotContain("{line}", "the placeholders are substituted at packaging (R8.2)");
        File.ReadAllText(Path.Combine(release.Tools, "README.md")).Should().NotContain("{version}").And.NotContain("{line}").And.NotContain("Built ahead");

        File.ReadAllText(Path.Combine(release.ServerLine, "LICENSE")).Should().Contain("Apache License");
        File.ReadAllText(Path.Combine(release.Tools, "THIRD-PARTY-NOTICES.md")).Should().Contain("SystemD.Crystal");
    }

    [Fact]
    public async Task TheExecutables_SayWhatTheyAre_AndAgreeOnTheStorageFormat()
    {
        if (!release.Built) return;
        var stowdbs = Path.Combine(release.ServerLine, "bin", "stowdbs.exe");
        var stowdb = Path.Combine(release.Tools, "bin", "stowdb.exe");

        var server = await PackagedRelease.RunAsync(stowdbs, ["--version"]);
        server.Exit.Should().Be(0, server.ToString());
        server.Output.Should().StartWith($"stowdbs {release.Version}").And.Contain($"runtime        : {PackagedRelease.Rid}");

        var tool = await PackagedRelease.RunAsync(stowdb, ["--version"]);
        tool.Exit.Should().Be(0, tool.ToString());
        tool.Output.Should().StartWith($"stowdb {release.Version}");

        static string StorageLine(string output) => output.Split('\n').Single(l => l.Contains("storage format", StringComparison.Ordinal)).Trim();
        StorageLine(tool.Output).Should().Be(StorageLine(server.Output), "an operator compares the two before touching data (R7.5)");

        var validate = await PackagedRelease.RunAsync(stowdbs, ["--validate", "--config", Path.Combine(release.ServerLine, "config", "stowdb.json")]);
        validate.Exit.Should().Be(0, validate.ToString());
        // The ports themselves are the end-to-end test's to change; the lines are what the service scripts read.
        validate.Output.Should().MatchRegex(@"(?m)^\s+api\.port\s+: \d+").And.MatchRegex(@"(?m)^\s+explorer\.port\s+: \d+");
        validate.Output.Should().Contain(Path.Combine(release.ServerLine, "data")).And.Contain(Path.Combine(release.ServerLine, "backups"));

        var help = await PackagedRelease.RunAsync(stowdb, ["--help"]);
        help.Exit.Should().Be(0, help.ToString());
        help.Output.Should().Contain("backup verify").And.Contain("restore").And.Contain("swap").And.Contain("drop")
            .And.Contain("--config").And.Contain("STOWDB_CONFIG");
    }

    /// <summary>
    /// R12.3 as amended: the server from its archive by <c>run.ps1</c>, the first token read from
    /// <c>config\admin.token</c>, data written and read back over HTTP; the tool from its own archive, given only the
    /// server's configuration file, takes a backup into the line's <c>backups\</c>, restores a copy and swaps it in; a
    /// second start reads the same data.
    /// </summary>
    [Fact]
    public async Task EndToEnd_AcrossTheTwoUnpackedArchives()
    {
        if (!release.Built) return;
        var config = Path.Combine(release.ServerLine, "config", "stowdb.json");
        var tokenFile = Path.Combine(release.ServerLine, "config", "admin.token");
        var stowdb = Path.Combine(release.Tools, "bin", "stowdb.exe");

        // An operator's first edit: ports of their own. Nothing else in the shipped file changes.
        var port = FreePort.Find();
        var shipped = File.ReadAllText(config);
        File.WriteAllText(config, shipped
            .Replace("\"port\": 5000", $"\"port\": {port}", StringComparison.Ordinal)
            .Replace("\"port\": 5001", $"\"port\": {FreePort.Find()}", StringComparison.Ordinal));
        var url = $"http://127.0.0.1:{port}";

        string token;
        var server = StartServer();
        try
        {
            await WaitReadyAsync(url, server);
            File.Exists(tokenFile).Should().BeTrue("the first start writes the admin token beside the configuration (R6.1)");
            token = File.ReadAllText(tokenFile).Trim();

            using var client = Client(url, token);
            (await client.PostAsync("/v2/dbs", Json("""{"name":"shop"}"""))).EnsureSuccessStatusCode();
            (await client.PostAsync("/v2/dbs/shop/boxes", Json("""{"name":"items"}"""))).EnsureSuccessStatusCode();
            (await client.PostAsync("/v2/dbs/shop/boxes/items/documents", Json("""{"name":"first"}"""))).EnsureSuccessStatusCode();
            (await CountAsync(client, "shop")).Should().Be(1, "what was written is read back over HTTP");

            // The tool, from its own archive, is told one thing: where the server's configuration is.
            var backup = await PackagedRelease.RunAsync(stowdb, ["--config", config, "backup", "--label", "end-to-end"]);
            backup.Exit.Should().Be(0, backup.ToString());
            backup.Error.Should().Contain("working through", "a server holds the directory, so the tool went online, with the token from admin.token");
            Directory.EnumerateFileSystemEntries(Path.Combine(release.ServerLine, "backups")).Should().NotBeEmpty("the set is in the line's backups\\");

            // A document written after the backup, so the restored copy can be told from the live database.
            (await client.PostAsync("/v2/dbs/shop/boxes/items/documents", Json("""{"name":"second"}"""))).EnsureSuccessStatusCode();

            var restore = await PackagedRelease.RunAsync(stowdb, ["--config", config, "restore", "latest", "--database", "shop", "--as", "shop-restored"]);
            restore.Exit.Should().Be(0, restore.ToString());
            (await CountAsync(client, "shop-restored")).Should().Be(1, "the copy holds what the set held");
            (await CountAsync(client, "shop")).Should().Be(2);

            var swap = await PackagedRelease.RunAsync(stowdb, ["--config", config, "swap", "shop", "--with", "shop-restored", "--yes"]);
            swap.Exit.Should().Be(0, swap.ToString());
            (await CountAsync(client, "shop")).Should().Be(1, "read through the name: 'shop' is now the restored data");
            (await CountAsync(client, "shop-restored")).Should().Be(2, "and what was live is under the other name");
        }
        finally
        {
            Stop(server);
        }

        // A second start reads the same data, with the same token, and writes no second token.
        var written = File.GetLastWriteTimeUtc(tokenFile);
        var second = StartServer();
        try
        {
            await WaitReadyAsync(url, second);
            using var client = Client(url, token);
            (await CountAsync(client, "shop")).Should().Be(1);
            (await CountAsync(client, "shop-restored")).Should().Be(2);
            File.GetLastWriteTimeUtc(tokenFile).Should().Be(written, "the token file is written once (R6.1)");
        }
        finally
        {
            Stop(second);
        }

        Directory.GetFiles(Path.Combine(release.ServerLine, "logs"), "stowdb-*.log").Should().NotBeEmpty("the line's logs\\ holds the server's log (R8.1)");

        Process StartServer() => PackagedRelease.Start(
            "powershell.exe",
            ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(release.ServerLine, "scripts", "run.ps1")],
            workingDirectory: release.ServerLine);
    }

    private static HttpClient Client(string url, string token)
    {
        var client = new HttpClient { BaseAddress = new Uri(url) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<int> CountAsync(HttpClient client, string database)
    {
        using var response = await client.GetAsync($"/v2/dbs/{database}/boxes/items/documents?take=100");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return page.RootElement.GetProperty("items").GetArrayLength();
    }

    private static async Task WaitReadyAsync(string url, Process server)
    {
        using var client = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            if (server.HasExited)
            {
                throw new InvalidOperationException(
                    $"The server exited with {server.ExitCode} before it was ready.\n{await server.StandardOutput.ReadToEndAsync()}\n{await server.StandardError.ReadToEndAsync()}");
            }

            try
            {
                using var response = await client.GetAsync("/health/ready");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                // not listening yet
            }

            await Task.Delay(250);
        }

        throw new TimeoutException($"The server at {url} was not ready within 60 seconds.");
    }

    /// <summary>
    /// Ends the server's process tree. The graceful stop (requests drained, the store closed, the lock released) is
    /// proven in-process by <see cref="HostLifecycleTests"/>; a test host has no console to send Ctrl+C from.
    /// </summary>
    private static void Stop(Process server)
    {
        try
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
                server.WaitForExit(15_000);
            }
        }
        finally
        {
            server.Dispose();
        }
    }
}

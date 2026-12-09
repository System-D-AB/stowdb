// Origin: Highway, tests/Highway.Server.Host.Tests/HostLifecycleTests.cs and HostLoggingTests.cs (spec 002 design § 9).
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Hosting;
using Xunit;

namespace Stow.Server.Host.Tests;

/// <summary>
/// Spec 002 R1.2, R6, R8.1, R12.1: the exact host the executable builds (<see cref="HostFactory"/>), started and
/// stopped in this process against a temporary directory and a free port. A break in the service-lifetime wiring,
/// the first token or the shutdown fails here, not only on a deployed machine.
/// </summary>
public sealed class HostLifecycleTests : IDisposable
{
    private static readonly Hashtable NoEnvironment = [];
    private readonly Scratch _scratch = new("host");
    private readonly int _port = FreePort.Find();

    public void Dispose() => _scratch.Dispose();

    private string ConfigDirectory => Path.Combine(_scratch.Root, "config");
    private string TokenFile => Path.Combine(ConfigDirectory, FirstAdminToken.FileName);
    private string Logs => Path.Combine(_scratch.Root, "logs");
    private string Url => $"http://127.0.0.1:{_port}";

    /// <summary>The archive's own layout: <c>config\stowdb.json</c> with <c>../data</c> and <c>../backups</c>.</summary>
    private LoadedConfiguration Load(IDictionary? environment = null)
    {
        _scratch.Sub("data");
        _scratch.Sub("backups");
        var path = _scratch.File(Path.Combine("config", "stowdb.json"), $$"""
            {
              "dataDir": "../data",
              "api": { "port": {{_port}} },
              "explorer": { "enabled": false },
              "backup": { "root": "../backups" }
            }
            """);
        return ConfigurationLoader.Load(path, environment ?? NoEnvironment);
    }

    private ServerHost Create(IDictionary? environment = null)
    {
        var loaded = Load(environment);
        var host = HostFactory.Create(loaded.Options, Path.GetDirectoryName(loaded.SourcePath!)!, Logs, environment ?? NoEnvironment);
        host.Announce(loaded.SourcePath);   // as Program does, before it runs the host
        return host;
    }

    private HttpClient Client(string? token = null)
    {
        var client = new HttpClient { BaseAddress = new Uri(Url) };
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task TheHost_ServesFromItsConfiguration_AndStopsCleanly_ReleasingTheDirectory()
    {
        string token;
        await using (var host = Create())
        {
            await host.App.StartAsync();
            token = File.ReadAllText(TokenFile).Trim();
            using var client = Client(token);

            (await client.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.OK, "the packaged server must answer its readiness route");
            (await client.PostAsync("/v2/dbs", Json("""{"name":"shop"}"""))).EnsureSuccessStatusCode();
            (await client.PostAsync("/v2/dbs/shop/boxes", Json("""{"name":"items"}"""))).EnsureSuccessStatusCode();
            (await client.PostAsync("/v2/dbs/shop/boxes/items/documents", Json("""{"n":1}"""))).EnsureSuccessStatusCode();

            // R1.2: the graceful stop. Kestrel drains, the engine closes, the directory lock is released.
            await host.App.StopAsync();
        }

        // The lock is released: the same directory opens again, and holds what was written.
        await using var second = Create();
        await second.App.StartAsync();
        using var again = Client(token);
        using var list = JsonDocument.Parse(await again.GetStringAsync("/v2/dbs/shop/boxes/items/documents"));
        list.RootElement.GetProperty("items").GetArrayLength().Should().Be(1, "a second start reads the same data");
        await second.App.StopAsync();
    }

    [Fact]
    public async Task WhileTheHostRuns_TheDirectoryIsHeld_AndASecondServerExitsThree()
    {
        await using var host = Create();
        await host.App.StartAsync();

        // The same data directory from a second configuration on another port: refused by the store's lock (R1.7).
        var other = _scratch.File(Path.Combine("other", "stowdb.json"),
            $$"""{ "dataDir": "../data", "api": { "port": {{FreePort.Find()}} }, "explorer": { "enabled": false } }""");
        var (exit, _, error) = await Stowdbs.RunAsync("--config", other);

        exit.Should().Be(ExitCodes.DataDirectoryUnusable, error);
        error.Should().Contain(Path.Combine(_scratch.Root, "data"));
        await host.App.StopAsync();
    }

    [Fact]
    public async Task TheFirstAdminToken_IsWrittenOnce_AndIsAnAdmins()
    {
        await using (var host = Create())
        {
            host.AdminTokenFile.Should().Be(TokenFile, "the token is written beside the configuration file (R6.1)");
            await host.App.StartAsync();
            var token = File.ReadAllText(TokenFile).Trim();
            token.Should().StartWith("stow_");

            using var admin = Client(token);
            using var who = JsonDocument.Parse(await admin.GetStringAsync("/v2/_whoami"));
            who.RootElement.GetProperty("grants").GetProperty("*").GetString().Should().Be("admin");

            using var anonymous = Client();
            (await anonymous.GetAsync("/v2/_whoami")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "there is no unauthenticated mode (V17)");
            await host.App.StopAsync();
        }

        // R6.2: afterwards the file is only read by people. Deleting it does not revoke the token, and the server does
        // not write it again.
        var kept = File.ReadAllText(TokenFile).Trim();
        File.Delete(TokenFile);
        await using var second = Create(new Hashtable { [FirstAdminToken.Variable] = "stow_other_secret" });
        second.AdminTokenFile.Should().BeNull("an admin credential exists; the variable is ignored and nothing is written");
        await second.App.StartAsync();
        File.Exists(TokenFile).Should().BeFalse();
        using var still = Client(kept);
        (await still.GetAsync("/v2/_whoami")).StatusCode.Should().Be(HttpStatusCode.OK);
        using var ignored = Client("stow_other_secret");
        (await ignored.GetAsync("/v2/_whoami")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await second.App.StopAsync();
    }

    [Fact]
    public async Task TheTokenFile_IsReadableOnlyByTheServersAccountAndAdministrators()
    {
        await using var host = Create();

        if (OperatingSystem.IsWindows())
        {
            AssertWindowsAcl(TokenFile);
        }
        else
        {
            File.GetUnixFileMode(TokenFile).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite, "mode 0600 (R6.1)");
        }

        await Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private static void AssertWindowsAcl(string path)
    {
        var security = new FileInfo(path).GetAccessControl();
        security.AreAccessRulesProtected.Should().BeTrue("inheritance is removed, or the folder's readers would read the token");
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();
        using var identity = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        rules.Select(r => r.IdentityReference).Should().BeEquivalentTo(
            new IdentityReference[] { identity.User!, administrators },
            "exactly the running identity and BUILTIN\\Administrators (R6.1)");
        rules.Should().OnlyContain(r => r.AccessControlType == AccessControlType.Allow);
    }

    [Fact]
    public async Task ATokenSuppliedBeforeTheFirstStart_IsTheAdminToken()
    {
        const string supplied = "stow_installer_0123456789abcdef0123456789abcdef";
        await using var host = Create(new Hashtable { [FirstAdminToken.Variable] = supplied });
        await host.App.StartAsync();

        File.ReadAllText(TokenFile).Trim().Should().Be(supplied, "the supplied token is the one written down (design § 5)");
        using var client = Client(supplied);
        (await client.GetAsync("/v2/_whoami")).StatusCode.Should().Be(HttpStatusCode.OK);
        await host.App.StopAsync();
    }

    [Fact]
    public void ASuppliedTokenThatIsNotAToken_IsRefused_AndNothingIsLeftBehind()
    {
        var act = () => Create(new Hashtable { [FirstAdminToken.Variable] = "not a token" });

        act.Should().Throw<ConfigurationException>().WithMessage($"*{FirstAdminToken.Variable}*");
        File.Exists(TokenFile).Should().BeFalse();

    }

    [Fact]
    public async Task AStartThatFails_ClosesTheStore_SoTheDirectoryOpensAgain()
    {
        var act = () => Create(new Hashtable { [FirstAdminToken.Variable] = "not a token" });
        act.Should().Throw<ConfigurationException>();

        await using var host = Create();
        await host.App.StartAsync();
        await host.App.StopAsync();
    }

    [Fact]
    public async Task TheServer_WritesNothingOfItsOwn_AtTheRootOfTheStore()
    {
        await using var host = Create();
        await host.App.StartAsync();
        await host.App.StopAsync();

        // R6.3: the development host's .stow_admin_token is not the server executable's.
        Directory.EnumerateFiles(Path.Combine(_scratch.Root, "data")).Select(Path.GetFileName)
            .Should().NotContain(name => name!.Contains("token", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TheLog_IsWrittenToTheLogsFolder_NamesTheTokenFile_AndNeverTheToken()
    {
        string token;
        await using (var host = Create())
        {
            await host.App.StartAsync();
            token = File.ReadAllText(TokenFile).Trim();
            await host.App.StopAsync();
        }

        var files = Directory.GetFiles(Logs, "stowdb-*.log");
        files.Should().ContainSingle("one rolling file a day (R8.1)");
        Path.GetFileName(files[0]).Should().MatchRegex(@"^stowdb-\d{8}\.log$");
        string log;
        using (var stream = new FileStream(files[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream))
        {
            log = await reader.ReadToEndAsync();
        }

        log.Should().Contain(TokenFile).And.NotContain(token, "the log names the file, never the token (R6.1)");
        log.Should().MatchRegex(@"(?m)^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2} \[INF\] ", "the format of R8.1");
        log.Should().Contain("Now listening on", "the host's lifetime is logged at Information");
    }

    [Fact]
    public void TheLogDirectory_IsResolvedFromTheExecutable_NeverTheWorkingDirectory()
    {
        var bin = Path.Combine(_scratch.Root, "server", "2", "bin");

        HostLogging.ResolveLogDirectory(bin).Should().Be(Path.Combine(_scratch.Root, "server", "2", "logs"));
        HostLogging.ResolveLogDirectory().Should().Be(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "logs")));
        HostFactory.ShutdownTimeout.Should().Be(TimeSpan.FromSeconds(30), "the graceful stop's window (R1.2)");
    }

    [Fact]
    public async Task ABackupRootFromTheConfiguration_TurnsBackupOn()
    {
        await using var host = Create();
        await host.App.StartAsync();
        using var client = Client(File.ReadAllText(TokenFile).Trim());

        using var response = await client.GetAsync("/v2/_backups");

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the shipped layout's backups\\ is the root, so a default install can take a backup");
        await host.App.StopAsync();
    }
}


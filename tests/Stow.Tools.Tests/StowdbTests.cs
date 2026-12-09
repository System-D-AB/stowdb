using Stow.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Stow.Storage.Crystal;
using Xunit;

namespace Stow.Tools.Tests;

/// <summary>
/// Spec 006 R8.1: <c>stowdb</c> run as a process against real stores and a real running server, asserting exit codes,
/// <c>--json</c> output and the data read back over HTTP. A location comes from the command line, or from the server's configuration file (spec 002 R7.2).
/// Each test makes its own scene: a data directory, seeded by a real server, and a backup root beside it.
/// </summary>
public sealed class StowdbTests : IAsyncLifetime
{
    private readonly string _parent = Path.Combine(Path.GetTempPath(), "stow-tools-" + Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(_parent, "data");
    private string Root => Path.Combine(_parent, "backups");

/// <summary>Spec 006 R6.2, as the operator's scripts see it: stated here, not borrowed from the tool.</summary>
    private static class ExitCodes
    {
        public const int Unexpected = 1, ConfigurationInvalid = 2, DataDirectoryUnusable = 3, PrivilegeInsufficient = 4, DamageFound = 7, Busy = 8;
    }

    /// <summary>R2.4's guarantee, in the words the tool must print.</summary>
    private const string Guarantee = "Every write acknowledged before a database's copy began is in the set; each database is captured at its own moment.";

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>shop (3 documents, the clerk a reader of it) and other (1 document). The server is stopped after.</summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_parent);
        await using var stow = await StartAsync();
        using var client = stow.CreateClient();
        foreach (var (path, body) in new[]
        {
            ("/v2/dbs", "{\"name\":\"shop\"}"), ("/v2/dbs", "{\"name\":\"other\"}"),
            ("/v2/dbs/shop/boxes", "{\"name\":\"items\"}"), ("/v2/dbs/other/boxes", "{\"name\":\"items\"}"),
            ("/v2/dbs/shop/boxes/items/documents", "{\"n\":1}"), ("/v2/dbs/shop/boxes/items/documents", "{\"n\":2}"),
            ("/v2/dbs/shop/boxes/items/documents", "{\"n\":3}"), ("/v2/dbs/other/boxes/items/documents", "{\"n\":1}"),
            ("/v2/_users", "{\"name\":\"clerk\",\"secret\":\"clerk-secret\"}"),
            ("/v2/_grants", "{\"id\":\"clerk\",\"database\":\"shop\",\"role\":\"reader\"}"),
        })
        {
            using var response = await client.PostAsync(path, Json(body));
            response.IsSuccessStatusCode.Should().BeTrue($"{path}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_parent, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Task.CompletedTask;
    }

    private Task<StowLocal> StartAsync(string? dataDir = null) =>
        StowLocal.StartAsync(new StowLocalOptions { DataDir = dataDir ?? Data, Port = 0, Backup = new BackupOptions { Root = Root } });

    private static async Task<int> CountAsync(HttpClient client, string database)
    {
        using var response = await client.GetAsync($"/v2/dbs/{database}/boxes/items/documents?take=500");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("items").GetArrayLength();
    }

    private async Task<string> OfflineBackupAsync(string label)
    {
        var run = await Tool.RunAsync("backup", "--dir", Data, "--root", Root, "--label", label, "--json");
        run.Exit.Should().Be(0, run.ToString());
        return run.Json.GetProperty("id").GetString()!;
    }

    // ---- the dispatcher ----

    [Fact]
    public async Task The_dispatcher_answers_version_help_and_refuses_what_it_does_not_know_by_name()
    {
        var version = await Tool.RunAsync("--version");
        version.Exit.Should().Be(0);
        version.Output.Should().Contain("stowdb ").And.Contain("SystemD.Crystal");

        var help = await Tool.RunAsync("--help");
        help.Exit.Should().Be(0);
        help.Output.Should().Contain("backup verify").And.Contain("restore").And.Contain("swap").And.Contain("drop");

        (await Tool.RunAsync()).Exit.Should().Be(ExitCodes.ConfigurationInvalid, "no verb");

        var unknown = await Tool.RunAsync("frobnicate");
        unknown.Exit.Should().Be(ExitCodes.Unexpected);
        unknown.Error.Should().Contain("not a verb").And.Contain("backup");

        var option = await Tool.RunAsync("backup", "list", "--root", Root, "--colour");
        option.Exit.Should().Be(ExitCodes.ConfigurationInvalid);
        option.Error.Should().Contain("--colour");
    }

    // ---- offline: R2.3, R3 ----

    [Fact]
    public async Task Offline_the_tool_backs_up_lists_shows_verifies_and_purges_with_a_dry_run()
    {
        var first = await OfflineBackupAsync("first");
        var backup = await Tool.RunAsync("backup", "--dir", Data, "--root", Root, "--label", "second");
        backup.Exit.Should().Be(0, backup.ToString());
        backup.Output.Should().Contain("-sys-").And.Contain("shop").And.Contain(Guarantee, "R2.4 prints the guarantee");
        backup.Error.Should().NotContain("working through", "the directory was free, so the verb ran offline");

        var listed = await Tool.RunAsync("backup", "list", "--root", Root, "--json");
        listed.Exit.Should().Be(0, listed.ToString());
        var ids = listed.Json.GetProperty("sets").EnumerateArray().Select(s => s.GetProperty("id").GetString()).ToList();
        ids.Should().HaveCount(2);
        ids[1].Should().Be(first, "newest first");

        var shown = await Tool.RunAsync("backup", "show", "latest", "--root", Root, "--json");
        shown.Exit.Should().Be(0, shown.ToString());
        shown.Json.GetProperty("label").GetString().Should().Be("second");

        var verified = await Tool.RunAsync("backup", "verify", "latest", "--root", Root, "--deep");
        verified.Exit.Should().Be(0, verified.ToString());
        verified.Output.Should().Contain("Deep verify").And.Contain("ok");

        var plan = await Tool.RunAsync("backup", "purge", "--keep", "1", "--dry-run", "--root", Root, "--json");
        plan.Exit.Should().Be(0, plan.ToString());
        plan.Json.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        plan.Json.GetProperty("deleted").EnumerateArray().Select(e => e.GetString()).Should().Equal(first);
        CrystalBackups.List(Root).Sets.Should().HaveCount(2, "a dry run deletes nothing");

        (await Tool.RunAsync("backup", "purge", "--keep", "0", "--root", Root)).Exit.Should().Be(ExitCodes.ConfigurationInvalid);

        var purged = await Tool.RunAsync("backup", "purge", "--keep", "1", "--root", Root);
        purged.Exit.Should().Be(0, purged.ToString());
        CrystalBackups.List(Root).Sets.Should().HaveCount(1);

        var missing = await Tool.RunAsync("backup", "show", "20260101T000000000Z-aaaaaaaa", "--root", Root);
        missing.Exit.Should().Be(ExitCodes.ConfigurationInvalid);
        missing.Error.Should().Contain("stowdb backup list");
    }

    // ---- R4: a whole server, offline, into a new directory ----

    [Fact]
    public async Task A_whole_server_is_restored_into_a_new_directory_and_a_server_started_there_serves_it()
    {
        await OfflineBackupAsync("for-restore");
        var target = Path.Combine(_parent, "restored");

        var run = await Tool.RunAsync("restore", "latest", "--root", Root, "--to", target);
        run.Exit.Should().Be(0, run.ToString());
        run.Output.Should().Contain("Stop the server").And.Contain(target).And.Contain("its own node");

        await using (var stow = await StartAsync(target))
        {
            using var admin = stow.CreateClient();
            (await CountAsync(admin, "shop")).Should().Be(3);
            (await CountAsync(admin, "other")).Should().Be(1);

            using var clerk = stow.CreateUnauthenticatedClient();
            clerk.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "stow_clerk_clerk-secret");
            (await CountAsync(clerk, "shop")).Should().Be(3, "the clerk's grant came with the set");
        }

        // R4.1, R4.2: never into a directory that holds anything.
        var again = await Tool.RunAsync("restore", "latest", "--root", Root, "--to", target);
        again.Exit.Should().Be(ExitCodes.ConfigurationInvalid);
        again.Error.Should().Contain("not empty");

        // R4.6: shop alone names the users left with no grant; the clerk keeps its grant.
        var partial = await Tool.RunAsync("restore", "latest", "--root", Root, "--to", Path.Combine(_parent, "partial"), "--database", "other");
        partial.Exit.Should().Be(0, partial.ToString());
        partial.Output.Should().Contain("Users left with no grant").And.Contain("clerk");

        (await Tool.RunAsync("restore", "latest", "--root", Root)).Exit.Should().Be(ExitCodes.ConfigurationInvalid, "neither --to nor --as");
    }

    // ---- R5 offline: restore as a copy, swap, drop ----

    [Fact]
    public async Task Offline_one_database_is_rolled_back_by_restore_as_a_copy_swap_and_drop()
    {
        await OfflineBackupAsync("before");

        // A fourth document after the set: the rollback must lose it.
        await using (var stow = await StartAsync())
        {
            using var admin = stow.CreateClient();
            (await admin.PostAsync("/v2/dbs/shop/boxes/items/documents", Json("{\"n\":4}"))).EnsureSuccessStatusCode();
        }

        var copy = await Tool.RunAsync("restore", "latest", "--database", "shop", "--as", "shop-restored", "--dir", Data, "--root", Root);
        copy.Exit.Should().Be(0, copy.ToString());
        copy.Output.Should().Contain("stowdb swap shop --with shop-restored").And.Contain("stowdb drop shop-restored");

        // R5.2: not at a terminal and no --yes: it refuses, and nothing changes.
        var unconfirmed = await Tool.RunAsync("swap", "shop", "--with", "shop-restored", "--dir", Data);
        unconfirmed.Exit.Should().Be(ExitCodes.ConfigurationInvalid);
        unconfirmed.Error.Should().Contain("--yes");

        (await Tool.RunAsync("swap", "shop", "--with", "shop-restored", "--dir", Data, "--yes")).Exit.Should().Be(0);
        (await Tool.RunAsync("drop", "shop-restored", "--dir", Data, "--yes")).Exit.Should().Be(0);

        await using (var stow = await StartAsync())
        {
            using var admin = stow.CreateClient();
            (await CountAsync(admin, "shop")).Should().Be(3, "shop is the set's copy; the fourth document went with the dropped database");
            (await admin.GetAsync("/v2/dbs/shop-restored/boxes")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var sys = await Tool.RunAsync("restore", "latest", "--database", "-sys-", "--as", "sys-copy", "--dir", Data, "--root", Root);
        sys.Exit.Should().Be(ExitCodes.ConfigurationInvalid);
    }

    // ---- online: R1.3, R1.4, R2.2, R5 ----

    [Fact]
    public async Task With_a_server_on_the_directory_the_tool_goes_through_it_and_refuses_offline_by_name()
    {
        await using var stow = await StartAsync();
        var url = stow.ApiUri.ToString();
        var token = stow.AdminToken;

        var backup = await Tool.RunAsync("backup", "--dir", Data, "--url", url, "--token", token, "--label", "online", "--json");
        backup.Exit.Should().Be(0, backup.ToString());
        backup.Error.Should().Contain("A server holds").And.Contain(url, "the verb says it went online, and where");
        backup.Json.GetProperty("label").GetString().Should().Be("online");

        // The token from the environment works as --token does; a listing with no --root asks the server.
        var listed = await Tool.RunAsync(["backup", "list", "--url", url, "--json"], new Dictionary<string, string> { ["STOWDB_TOKEN"] = token });
        listed.Exit.Should().Be(0, listed.ToString());
        listed.Json.GetProperty("sets").GetArrayLength().Should().Be(1);

        var verified = await Tool.RunAsync("backup", "verify", "latest", "--url", url, "--token", token);
        verified.Exit.Should().Be(0, verified.ToString());

        var copy = await Tool.RunAsync("restore", "latest", "--database", "shop", "--as", "shop-copy", "--dir", Data, "--url", url, "--token", token);
        copy.Exit.Should().Be(0, copy.ToString());
        (await Tool.RunAsync("swap", "shop", "--with", "shop-copy", "--dir", Data, "--url", url, "--token", token, "--yes")).Exit.Should().Be(0);
        (await Tool.RunAsync("drop", "shop-copy", "--dir", Data, "--url", url, "--token", token, "--yes")).Exit.Should().Be(0);

        using (var admin = stow.CreateClient())
        {
            (await CountAsync(admin, "shop")).Should().Be(3);
            (await admin.GetAsync("/v2/dbs/shop-copy/boxes")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // R1.3: --offline on a held directory is refused, busy.
        var offline = await Tool.RunAsync("backup", "--dir", Data, "--root", Root, "--offline");
        offline.Exit.Should().Be(ExitCodes.Busy, offline.ToString());

        // R1.4: no token anywhere; a refused token.
        var noToken = await Tool.RunAsync("backup", "--dir", Data, "--url", url);
        noToken.Exit.Should().Be(ExitCodes.ConfigurationInvalid);
        noToken.Error.Should().Contain("--token").And.Contain("STOWDB_TOKEN");

        var badToken = await Tool.RunAsync("backup", "list", "--url", url, "--token", "stow_nobody_wrong");
        badToken.Exit.Should().Be(ExitCodes.PrivilegeInsufficient, badToken.ToString());
    }

    // ---- exit codes 3, 7 and 8 ----

    [Fact]
    public async Task A_directory_with_no_store_is_unusable_and_the_tool_never_creates_one()
    {
        var empty = Path.Combine(_parent, "empty");
        Directory.CreateDirectory(empty);
        var run = await Tool.RunAsync("backup", "--dir", empty, "--root", Root);
        run.Exit.Should().Be(ExitCodes.DataDirectoryUnusable, run.ToString());
        Directory.EnumerateFileSystemEntries(empty).Should().BeEmpty("the probe opened nothing");

        (await Tool.RunAsync("drop", "shop", "--dir", Path.Combine(_parent, "missing"), "--yes")).Exit.Should().Be(ExitCodes.DataDirectoryUnusable);
    }

    [Fact]
    public async Task A_set_with_a_file_missing_fails_its_verify_with_exit_7_and_a_restore_refuses_it()
    {
        var set = await OfflineBackupAsync("to-damage");

        // Take away one data file of the set (never a manifest): the quick verify checks every file's presence and size.
        var victim = Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).Contains("manifest", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(f).Contains("lock", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(f).Contains("root", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => new FileInfo(f).Length)
            .First();
        File.Delete(victim);

        var verified = await Tool.RunAsync("backup", "verify", set, "--root", Root, "--json");
        verified.Exit.Should().Be(ExitCodes.DamageFound, $"{victim} was deleted\n{verified}");
        verified.Json.GetProperty("ok").GetBoolean().Should().BeFalse();

        var restored = await Tool.RunAsync("restore", set, "--root", Root, "--to", Path.Combine(_parent, "from-damaged"));
        restored.Exit.Should().Be(ExitCodes.DamageFound, restored.ToString());
    }

    [Fact]
    public async Task While_another_process_holds_the_root_the_root_verbs_answer_busy()
    {
        await OfflineBackupAsync("held");
        var engine = CrystalEngine.Open(Path.Combine(_parent, "scratch-store"));
        try
        {
            var backups = new CrystalBackups(engine, new CrystalBackupSettings(Root));
            using (backups.HoldRoot())
            {
                var listed = await Tool.RunAsync("backup", "list", "--root", Root);
                listed.Exit.Should().Be(ExitCodes.Busy, listed.ToString());
                listed.Error.Should().Contain("held by");

                (await Tool.RunAsync("backup", "verify", "latest", "--root", Root)).Exit.Should().Be(ExitCodes.Busy);
                (await Tool.RunAsync("backup", "--dir", Data, "--root", Root)).Exit.Should().Be(ExitCodes.Busy);
            }

            (await Tool.RunAsync("backup", "list", "--root", Root)).Exit.Should().Be(0, "released, the root answers");
        }
        finally
        {
            await engine.DisposeAsync();
        }
    }

    // ---- the server's configuration: spec 002 R7.2, R7.3 ----

    /// <summary>The server's own file, laid out as the server archive lays it: <c>config\stowdb.json</c> with relative paths.</summary>
    private string WriteServerConfiguration(int port = 5000)
    {
        var config = Path.Combine(_parent, "config", "stowdb.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, $$"""
            {
              // the server's, read by the tool as the server reads it
              "dataDir": "../data",
              "api": { "port": {{port}} },
              "backup": { "root": "../backups" }
            }
            """);
        return config;
    }

    [Fact]
    public async Task The_servers_configuration_gives_the_data_directory_and_the_backup_root()
    {
        var config = WriteServerConfiguration();

        // Offline, with nothing but the file: the data directory and the root both come from it.
        var backup = await Tool.RunAsync("--config", config, "backup", "--label", "by-config", "--json");
        backup.Exit.Should().Be(0, backup.ToString());
        backup.Error.Should().NotContain("working through", "the directory was free, so the verb ran offline");
        Directory.EnumerateFileSystemEntries(Root).Should().NotBeEmpty("backup.root is ../backups beside config\\, which is the scene's root");

        // The task's own done criterion: `stowdb --config <path> backup list` needs no other option.
        var listed = await Tool.RunAsync("--config", config, "backup", "list", "--json");
        listed.Exit.Should().Be(0, listed.ToString());
        listed.Json.GetProperty("sets").EnumerateArray().Select(s => s.GetProperty("label").GetString()).Should().Contain("by-config");

        // The option may follow the verb, and STOWDB_CONFIG names the file when --config does not.
        (await Tool.RunAsync("backup", "list", "--config", config)).Exit.Should().Be(0);
        var byVariable = await Tool.RunAsync(["backup", "list", "--json"], new Dictionary<string, string> { ["STOWDB_CONFIG"] = config });
        byVariable.Exit.Should().Be(0, byVariable.ToString());
        byVariable.Json.GetProperty("sets").GetArrayLength().Should().Be(1);

        // An option still overrides what the file gave.
        var elsewhere = Path.Combine(_parent, "other-root");
        var overridden = await Tool.RunAsync("--config", config, "backup", "list", "--root", elsewhere, "--json");
        overridden.Exit.Should().Be(0, overridden.ToString());
        overridden.Json.GetProperty("sets").GetArrayLength().Should().Be(0, "--root beats backup.root");
    }

    [Fact]
    public async Task The_STOWDB_overrides_apply_to_the_tool_as_they_do_to_the_server()
    {
        var config = WriteServerConfiguration();
        var elsewhere = Path.Combine(_parent, "env-root");

        var backup = await Tool.RunAsync(["--config", config, "backup", "--json"], new Dictionary<string, string> { ["STOWDB_BACKUP_ROOT"] = elsewhere });

        backup.Exit.Should().Be(0, backup.ToString());
        Directory.EnumerateFileSystemEntries(elsewhere).Should().NotBeEmpty("STOWDB_BACKUP_ROOT overrides backup.root for the tool too (R7.2)");
        Directory.Exists(Root).Should().BeFalse();
    }

    [Fact]
    public async Task A_configuration_that_cannot_be_used_is_refused_by_name()
    {
        var missing = await Tool.RunAsync("--config", Path.Combine(_parent, "absent.json"), "backup", "list");
        missing.Exit.Should().Be(ExitCodes.ConfigurationInvalid, missing.ToString());
        missing.Error.Should().Contain("absent.json");

        var config = Path.Combine(_parent, "typo.json");
        File.WriteAllText(config, """{ "dataDirr": "../data" }""");
        var typo = await Tool.RunAsync("--config", config, "backup", "list");
        typo.Exit.Should().Be(ExitCodes.ConfigurationInvalid, typo.ToString());
        typo.Error.Should().Contain("dataDirr");
    }

    [Fact]
    public async Task Online_the_token_is_read_from_admin_token_beside_the_configuration()
    {
        await using var stow = await StartAsync();
        var config = WriteServerConfiguration(stow.ApiUri.Port);
        var tokenFile = Path.Combine(Path.GetDirectoryName(config)!, "admin.token");

        // No token anywhere: the refusal names the three places tried, the third by its path (R7.3).
        var none = await Tool.RunAsync("--config", config, "backup");
        none.Exit.Should().Be(ExitCodes.ConfigurationInvalid, none.ToString());
        none.Error.Should().Contain("--token").And.Contain("STOWDB_TOKEN").And.Contain(tokenFile);

        // With no configuration there is no third place to look in, and the refusal says how to give one.
        var bare = await Tool.RunAsync("backup", "--online");
        bare.Exit.Should().Be(ExitCodes.ConfigurationInvalid, bare.ToString());
        bare.Error.Should().Contain("--token").And.Contain("STOWDB_TOKEN").And.Contain("admin.token").And.Contain("--config").And.Contain("STOWDB_CONFIG");

        // The file the server wrote its first admin token to (spec 002 R6): the third place.
        File.WriteAllText(tokenFile, stow.AdminToken + Environment.NewLine);
        var backup = await Tool.RunAsync("--config", config, "backup", "--label", "by-token-file", "--json");
        backup.Exit.Should().Be(0, backup.ToString());
        backup.Error.Should().Contain("working through", "the server holds the directory, so the tool went online at the address the file gave");

        // --token and STOWDB_TOKEN come first: a wrong one is used, and refused, though the file holds a right one.
        var wrongOption = await Tool.RunAsync("--config", config, "backup", "list", "--online", "--token", "stow_nobody_wrong");
        wrongOption.Exit.Should().Be(ExitCodes.PrivilegeInsufficient, wrongOption.ToString());
        var wrongVariable = await Tool.RunAsync(["--config", config, "backup", "list", "--online"], new Dictionary<string, string> { ["STOWDB_TOKEN"] = "stow_nobody_wrong" });
        wrongVariable.Exit.Should().Be(ExitCodes.PrivilegeInsufficient, wrongVariable.ToString());
    }

    [Fact]
    public async Task With_no_configuration_the_default_address_is_the_servers_default_endpoint()
    {
        var help = await Tool.RunAsync("--help");

        help.Output.Should().Contain("http://127.0.0.1:5000", "stowdbs serves 5000 by default; the development host keeps 5500 (open question 1)");
        help.Output.Should().Contain("--config").And.Contain("STOWDB_CONFIG").And.Contain("admin.token");
    }
}

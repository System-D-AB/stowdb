#nullable enable

using Stow.Hosting;
using System;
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

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 006 group A: the operations the tool runs with no server: on a backup root alone (list, show, verify, purge),
/// and a whole server restored into a new directory and checked by StowDB's own open path. The set is taken by a real
/// server, which is then stopped; a server is started on the restored directory to read everything back.
/// </summary>
public sealed class BackupOfflineTests : IAsyncLifetime
{
    private readonly string _parent = Path.Combine(Path.GetTempPath(), "stow-offline-" + Guid.NewGuid().ToString("N"));
    private string Data => Path.Combine(_parent, "data");
    private string Root => Path.Combine(_parent, "backups");
    private string _first = "";
    private string _second = "";

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task Ok(Task<HttpResponseMessage> call)
    {
        using var response = await call;
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// shop (3 documents) and other (1), a clerk with reader on shop and an auditor with reader on other; two sets, the
    /// second after one more document in shop.
    /// </summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_parent);
        await using var stow = await StowLocal.StartAsync(new StowLocalOptions { DataDir = Data, Port = 0, Backup = new BackupOptions { Root = Root } });
        using var client = stow.CreateClient();
        await Ok(client.PostAsync("/v2/dbs", Json("{\"name\":\"shop\"}")));
        await Ok(client.PostAsync("/v2/dbs", Json("{\"name\":\"other\"}")));
        await Ok(client.PostAsync("/v2/dbs/shop/boxes", Json("{\"name\":\"items\"}")));
        await Ok(client.PostAsync("/v2/dbs/other/boxes", Json("{\"name\":\"items\"}")));
        for (var i = 1; i <= 3; i++)
        {
            await Ok(client.PostAsync("/v2/dbs/shop/boxes/items/documents", Json($"{{\"n\":{i}}}")));
        }

        await Ok(client.PostAsync("/v2/dbs/other/boxes/items/documents", Json("{\"n\":1}")));
        await Ok(client.PostAsync("/v2/_users", Json("{\"name\":\"clerk\",\"secret\":\"clerk-secret\"}")));
        await Ok(client.PostAsync("/v2/_users", Json("{\"name\":\"auditor\",\"secret\":\"auditor-secret\"}")));
        await Ok(client.PostAsync("/v2/_grants", Json("{\"id\":\"clerk\",\"database\":\"shop\",\"role\":\"reader\"}")));
        await Ok(client.PostAsync("/v2/_grants", Json("{\"id\":\"auditor\",\"database\":\"other\",\"role\":\"reader\"}")));

        using (var first = await client.PostAsync("/v2/_backups?wait=true", Json("{\"label\":\"first\"}")))
        {
            _first = JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        }

        await Ok(client.PostAsync("/v2/dbs/shop/boxes/items/documents", Json("{\"n\":4}")));
        using (var second = await client.PostAsync("/v2/_backups?wait=true", Json("{\"label\":\"second\"}")))
        {
            _second = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        }
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_parent, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task On_the_root_alone_list_show_latest_verify_and_purge_with_a_dry_run()
    {
        // R3.1: newest first, with no server and no store.
        var listing = CrystalBackups.List(Root);
        listing.Sets.Select(s => s.Id).Should().Equal(_second, _first);
        listing.Damaged.Should().BeEmpty();
        CrystalBackups.List(Path.Combine(_parent, "nothing-here")).Sets.Should().BeEmpty();

        // R3.2, R3.5
        CrystalBackups.Show(Root, _first).Label.Should().Be("first");
        CrystalBackups.Resolve(Root, "latest").Should().Be(_second);
        CrystalBackups.Resolve(Root, _first).Should().Be(_first);
        var act = () => CrystalBackups.Show(Root, "20260101T000000000Z-aaaaaaaa");
        act.Should().Throw<BackupSetNotFoundException>();

        // R3.3
        foreach (var deep in new[] { false, true })
        {
            var verified = await CrystalBackups.VerifyAsync(Root, _second, deep, scratch: null);
            verified.Ok.Should().BeTrue();
            verified.Deep.Should().Be(deep);
            verified.Databases.Select(d => d.Name).Should().Contain(["-sys-", "shop", "other"]);
        }

        // R3.4: a dry run names what would go and deletes nothing; --keep 0 is refused.
        var refuse = () => CrystalBackups.Purge(Root, 0, dryRun: true);
        refuse.Should().Throw<InvalidParameterException>().Which.Message.Should().Contain("--keep");

        var plan = CrystalBackups.Purge(Root, 1, dryRun: true);
        plan.DryRun.Should().BeTrue();
        plan.Kept.Should().Equal(_second);
        plan.Deleted.Should().Equal(_first);
        CrystalBackups.List(Root).Sets.Should().HaveCount(2, "a dry run deletes nothing");

        var purged = CrystalBackups.Purge(Root, 1, dryRun: false);
        purged.DryRun.Should().BeFalse();
        purged.Deleted.Should().Equal(_first);
        CrystalBackups.List(Root).Sets.Select(s => s.Id).Should().Equal(_second);
    }

    [Fact]
    public async Task A_whole_server_restored_into_a_new_directory_is_served_with_its_documents_users_and_grants()
    {
        var target = Path.Combine(_parent, "restored");

        // R4.1, R4.4
        var restore = await CrystalBackups.RestoreServerAsync(Root, _first, target, databases: null, deep: true);
        restore.Databases.Should().Contain(["default", "shop", "other"]);
        restore.UsersWithoutGrants.Should().BeEmpty();
        restore.DefaultCreated.Should().BeFalse();
        restore.NodeId.Should().NotBeNullOrEmpty();

        // R4.5: a new store, its own node.
        restore.NodeId.Should().NotBe(CrystalBackups.Show(Root, _first).Node);

        // A server starts on it and serves the set as it was: shop had 3 documents in the first set.
        await using var stow = await StowLocal.StartAsync(new StowLocalOptions { DataDir = target, Port = 0 });
        using var admin = stow.CreateClient();
        (await CountAsync(admin, "shop")).Should().Be(3);
        (await CountAsync(admin, "other")).Should().Be(1);

        // The users and grants came with it: the clerk reads shop and nothing else.
        using var clerk = stow.CreateUnauthenticatedClient();
        clerk.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "stow_clerk_clerk-secret");
        (await CountAsync(clerk, "shop")).Should().Be(3);
        (await clerk.GetAsync("/v2/dbs/other/boxes/items/documents")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_restore_of_some_databases_always_brings_the_users_and_names_those_left_without_a_grant()
    {
        var target = Path.Combine(_parent, "partial");

        // R4.6: shop only, and -sys- with it. The auditor's only grant was on other.
        var restore = await CrystalBackups.RestoreServerAsync(Root, _second, target, databases: ["shop"], deep: false);
        restore.Databases.Should().Contain("shop").And.NotContain("other");
        restore.UsersWithoutGrants.Should().Equal("auditor");

        await using var stow = await StowLocal.StartAsync(new StowLocalOptions { DataDir = target, Port = 0 });
        using var admin = stow.CreateClient();
        (await CountAsync(admin, "shop")).Should().Be(4, "the second set holds the fourth document");
        (await admin.GetAsync("/v2/dbs/other/boxes")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_whole_server_restore_never_writes_into_a_directory_that_holds_anything_and_names_a_missing_database()
    {
        // R4.2: the live data directory holds a store; nothing is written there.
        var intoLive = async () => await CrystalBackups.RestoreServerAsync(Root, _first, Data, null, deep: false);
        (await intoLive.Should().ThrowAsync<InvalidParameterException>()).Which.Message.Should().Contain("not empty");

        var occupied = Path.Combine(_parent, "occupied");
        Directory.CreateDirectory(occupied);
        File.WriteAllText(Path.Combine(occupied, "keep.txt"), "mine");
        var intoOccupied = async () => await CrystalBackups.RestoreServerAsync(Root, _first, occupied, null, deep: false);
        await intoOccupied.Should().ThrowAsync<InvalidParameterException>();
        File.ReadAllText(Path.Combine(occupied, "keep.txt")).Should().Be("mine");

        var ghost = async () => await CrystalBackups.RestoreServerAsync(Root, _first, Path.Combine(_parent, "ghost"), ["ghost"], deep: false);
        (await ghost.Should().ThrowAsync<InvalidParameterException>()).Which.Message.Should().Contain("ghost");

        var noSet = async () => await CrystalBackups.RestoreServerAsync(Root, "20260101T000000000Z-aaaaaaaa", Path.Combine(_parent, "none"), null, deep: false);
        await noSet.Should().ThrowAsync<BackupSetNotFoundException>();
    }

    private static async Task<int> CountAsync(HttpClient client, string database)
    {
        using var response = await client.GetAsync($"/v2/dbs/{database}/boxes/items/documents?take=500");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("items").GetArrayLength();
    }
}

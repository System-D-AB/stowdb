#nullable enable

using Stow.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Storage.Crystal;
using System.Net.Http.Headers;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 005 R9.1: each backup endpoint over HTTP against a real server and a real backup root, with no external
/// infrastructure. The server's data directory and its backup root are separate temporary folders.
/// </summary>
public sealed class BackupEndpointsTests
{
    private sealed class Rig : IAsyncDisposable
    {
        public required StowLocal Local { get; init; }
        public required HttpClient Client { get; init; }
        public required string Root { get; init; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Local.DisposeAsync();
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<Rig> StartAsync(long? rateLimitBytesPerSecond = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "stow-backup-root-" + Guid.NewGuid().ToString("N"));
        var local = await StowLocal.StartAsync(new StowLocalOptions
        {
            Backup = new BackupOptions { Root = root, RateLimitBytesPerSecond = rateLimitBytesPerSecond },
        });
        return new Rig { Local = local, Client = local.CreateClient(), Root = root };
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static async Task Created(HttpResponseMessage response) =>
        new[] { HttpStatusCode.Created, HttpStatusCode.OK }.Should().Contain(response.StatusCode, await response.Content.ReadAsStringAsync());

    private static async Task MakeBoxWithDocumentsAsync(Rig rig, string database, int documents)
    {
        await Created(await rig.Client.PostAsync("/v2/dbs", Json($"{{\"name\":\"{database}\"}}")));
        await Created(await rig.Client.PostAsync($"/v2/dbs/{database}/boxes", Json("{\"name\":\"items\"}")));
        for (var i = 1; i <= documents; i++)
        {
            await Created(await rig.Client.PostAsync($"/v2/dbs/{database}/boxes/items/documents", Json($"{{\"n\":{i}}}")));
        }
    }

    private static async Task<int> CountDocumentsAsync(Rig rig, string database)
    {
        using var response = await rig.Client.GetAsync($"/v2/dbs/{database}/boxes/items/documents?take=500");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync(response)).GetProperty("items").GetArrayLength();
    }

    private static async Task<string> BackupAsync(Rig rig, string label)
    {
        using var response = await rig.Client.PostAsync("/v2/_backups?wait=true", Json($"{{\"label\":\"{label}\"}}"));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await ReadAsync(response)).GetProperty("id").GetString()!;
    }

    // ---- R1.2: no root ----

    [Fact]
    public async Task With_no_backup_root_every_backup_route_answers_backup_not_configured_and_names_the_setting()
    {
        await using var stow = await StowLocal.StartAsync();
        using var client = stow.CreateClient();

        var routes = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Post, "/v2/_backups"),
            (HttpMethod.Get, "/v2/_backups/_running"),
            (HttpMethod.Delete, "/v2/_backups/_running"),
            (HttpMethod.Get, "/v2/_backups"),
            (HttpMethod.Get, "/v2/_backups/20260101T000000000Z-aaaaaaaa"),
            (HttpMethod.Post, "/v2/_backups/20260101T000000000Z-aaaaaaaa/_verify"),
            (HttpMethod.Post, "/v2/_backups/_purge"),
            (HttpMethod.Post, "/v2/_backups/20260101T000000000Z-aaaaaaaa/_restore"),
            (HttpMethod.Post, "/v2/dbs/default/_swap"),
        };

        foreach (var (method, path) in routes)
        {
            using var request = new HttpRequestMessage(method, path);
            if (method == HttpMethod.Post)
            {
                request.Content = Json("{}");
            }

            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, $"{method} {path}: {body}");
            body.Should().Contain("backup_not_configured", $"{method} {path}");
            body.Should().Contain("backup.root", $"{method} {path} names the setting in its remedy");
        }
    }

    // ---- R1.1: the root is checked at start ----

    [Fact]
    public async Task A_backup_root_that_breaks_the_rules_is_refused_at_start_by_name()
    {
        var parent = Path.Combine(Path.GetTempPath(), "stow-backup-rules-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(parent, "data");
        var notARoot = Path.Combine(parent, "not-a-root");
        Directory.CreateDirectory(notARoot);
        File.WriteAllText(Path.Combine(notARoot, "notes.txt"), "not a backup");
        try
        {
            var cases = new (string Root, string Because)[]
            {
                ("relative-backups", "is not an absolute path"),
                (Path.Combine(data, "backups"), "is inside the data directory"),
                (data, "is inside the data directory"),
                (parent, "contains the data directory"),
                (notARoot, "is not a SystemD.Crystal backup root"),
            };

            foreach (var (root, because) in cases)
            {
                var act = async () => await StowLocal.StartAsync(new StowLocalOptions
                {
                    DataDir = data,
                    Port = 0,
                    Backup = new BackupOptions { Root = root },
                });

                (await act.Should().ThrowAsync<ConfigurationValidationException>(because))
                    .Which.Message.Should().Contain("backup.root").And.Contain(because);
            }
        }
        finally
        {
            try { Directory.Delete(parent, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task A_new_folder_or_an_empty_one_is_a_backup_root_to_be()
    {
        await using var rig = await StartAsync();
        Directory.Exists(rig.Root).Should().BeFalse("the root is made by the first backup, not by start");

        using var listed = await rig.Client.GetAsync("/v2/_backups");
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(listed)).GetProperty("sets").GetArrayLength().Should().Be(0);
    }

    // ---- R2, R3, R4: a backup while writes run, list, get, verify, restore as a copy, swap, purge ----

    [Fact]
    public async Task A_backup_taken_while_writes_run_lists_verifies_restores_as_a_copy_and_swaps()
    {
        await using var rig = await StartAsync();
        await MakeBoxWithDocumentsAsync(rig, "shop", documents: 20);

        // R2.4: the server keeps serving. One explicit writer thread writes through the backup (no Task.WhenAll over storage).
        using var stop = new CancellationTokenSource();
        var written = 0;
        var failures = new List<string>();
        var writer = new Thread(() =>
        {
            using var own = rig.Local.CreateClient();
            while (!stop.IsCancellationRequested && written < 200)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/v2/dbs/shop/boxes/items/documents") { Content = Json("{\"n\":0}") };
                using var response = own.Send(request);
                if (response.StatusCode == HttpStatusCode.Created) { Interlocked.Increment(ref written); }
                else { lock (failures) { failures.Add(((int)response.StatusCode).ToString()); } }
            }
        }) { IsBackground = true };

        writer.Start();
        string set;
        try
        {
            using var response = await rig.Client.PostAsync("/v2/_backups?wait=true", Json("{\"label\":\"nightly\"}"));
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var body = await ReadAsync(response);
            set = body.GetProperty("id").GetString()!;
            body.GetProperty("label").GetString().Should().Be("nightly");
            body.GetProperty("completed").GetDateTimeOffset().Offset.Should().Be(TimeSpan.Zero, "times are UTC on the wire, whether the set was just written or read back");
            body.GetProperty("started").GetDateTimeOffset().Offset.Should().Be(TimeSpan.Zero);

            var names = body.GetProperty("databases").EnumerateArray().Select(d => d.GetProperty("name").GetString()).ToList();
            names.Should().Contain(["-sys-", "default", "shop"], "a set holds every live database, -sys- included (R2.1)");
            body.GetProperty("databases").EnumerateArray().Should().OnlyContain(d => d.GetProperty("bytes").GetInt64() > 0 && d.GetProperty("files").GetInt32() > 0);
        }
        finally
        {
            stop.Cancel();
            writer.Join();
        }

        failures.Should().BeEmpty("writes are served throughout a backup (R2.4)");
        written.Should().BeGreaterThan(0, "the writer ran while the backup did");

        // R3.1, R3.2: list and get.
        using (var listed = await rig.Client.GetAsync("/v2/_backups"))
        {
            var sets = (await ReadAsync(listed)).GetProperty("sets");
            sets.GetArrayLength().Should().Be(1);
            sets[0].GetProperty("id").GetString().Should().Be(set);
        }

        using (var got = await rig.Client.GetAsync($"/v2/_backups/{set}"))
        {
            got.StatusCode.Should().Be(HttpStatusCode.OK);
            (await ReadAsync(got)).GetProperty("id").GetString().Should().Be(set);
        }

        using (var missing = await rig.Client.GetAsync("/v2/_backups/20260101T000000000Z-aaaaaaaa"))
        {
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await missing.Content.ReadAsStringAsync()).Should().Contain("not_found");
        }

        // R3.3: quick and deep verify, a result per database.
        foreach (var deep in new[] { "{}", "{\"deep\":true}" })
        {
            using var verified = await rig.Client.PostAsync($"/v2/_backups/{set}/_verify", Json(deep));
            verified.StatusCode.Should().Be(HttpStatusCode.OK, await verified.Content.ReadAsStringAsync());
            var result = await ReadAsync(verified);
            result.GetProperty("ok").GetBoolean().Should().BeTrue();
            result.GetProperty("deep").GetBoolean().Should().Be(deep != "{}");
            result.GetProperty("databases").EnumerateArray().Should().OnlyContain(d => d.GetProperty("ok").GetBoolean());
        }

        // R2.5: every write acknowledged before the database's copy began is in the set. The 20 seeded documents were.
        // R4.1: restored as a copy, beside the live one.
        using (var restored = await rig.Client.PostAsync($"/v2/_backups/{set}/_restore", Json("{\"database\":\"shop\",\"as\":\"shop-restored\"}")))
        {
            restored.StatusCode.Should().Be(HttpStatusCode.Created, await restored.Content.ReadAsStringAsync());
            (await ReadAsync(restored)).GetProperty("name").GetString().Should().Be("shop-restored");
        }

        var copy = await CountDocumentsAsync(rig, "shop-restored");
        copy.Should().BeInRange(20, 20 + written, "the copy holds the seeded documents and none that were not written");
        var live = await CountDocumentsAsync(rig, "shop");
        live.Should().Be(20 + written);

        // R4.3: a complete database, opened like any: its box, and a write of its own.
        await Created(await rig.Client.PostAsync("/v2/dbs/shop-restored/boxes/items/documents", Json("{\"n\":-1}")));
        (await CountDocumentsAsync(rig, "shop-restored")).Should().Be(copy + 1);

        // R4.4, R4.5: swap, and read through the swapped names.
        using (var swapped = await rig.Client.PostAsync("/v2/dbs/shop/_swap", Json("{\"with\":\"shop-restored\"}")))
        {
            swapped.StatusCode.Should().Be(HttpStatusCode.OK, await swapped.Content.ReadAsStringAsync());
        }

        (await CountDocumentsAsync(rig, "shop")).Should().Be(copy + 1, "'shop' is now the restored copy");
        (await CountDocumentsAsync(rig, "shop-restored")).Should().Be(live, "'shop-restored' is now the database that was live");

        // The old one can be dropped: the documented online rollback.
        using var dropped = await rig.Client.DeleteAsync("/v2/dbs/shop-restored");
        dropped.StatusCode.Should().Be(HttpStatusCode.OK);
        (await CountDocumentsAsync(rig, "shop")).Should().Be(copy + 1);
    }

    [Fact]
    public async Task A_backup_without_wait_answers_202_with_a_location_and_ends_as_a_listed_set()
    {
        await using var rig = await StartAsync();
        using var accepted = await rig.Client.PostAsync("/v2/_backups", null);
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        accepted.Headers.Location!.OriginalString.Should().Be("/v2/_backups/_running");

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            using var running = await rig.Client.GetAsync("/v2/_backups/_running");
            if (running.StatusCode == HttpStatusCode.NotFound)
            {
                break;
            }

            running.StatusCode.Should().Be(HttpStatusCode.OK);
            await Task.Delay(25);
        }

        using var listed = await rig.Client.GetAsync("/v2/_backups");
        (await ReadAsync(listed)).GetProperty("sets").GetArrayLength().Should().Be(1);

        // /stats says how it ended (design § 5).
        using var stats = await rig.Client.GetAsync("/stats");
        var last = (await ReadAsync(stats)).GetProperty("backup").GetProperty("last");
        last.GetProperty("succeeded").GetBoolean().Should().BeTrue();
    }

    // ---- R3.4: purge ----

    [Fact]
    public async Task Purge_keeps_the_newest_n_sets_and_names_what_it_kept_and_deleted()
    {
        await using var rig = await StartAsync();
        await MakeBoxWithDocumentsAsync(rig, "shop", documents: 3);
        var first = await BackupAsync(rig, "a");
        var second = await BackupAsync(rig, "b");
        var third = await BackupAsync(rig, "c");

        using (var refused = await rig.Client.PostAsync("/v2/_backups/_purge", Json("{\"keepLast\":0}")))
        {
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await refused.Content.ReadAsStringAsync()).Should().Contain("invalid_parameter").And.Contain("keepLast");
        }

        using (var missing = await rig.Client.PostAsync("/v2/_backups/_purge", Json("{}")))
        {
            missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        using var purged = await rig.Client.PostAsync("/v2/_backups/_purge", Json("{\"keepLast\":2}"));
        purged.StatusCode.Should().Be(HttpStatusCode.OK, await purged.Content.ReadAsStringAsync());
        var result = await ReadAsync(purged);
        result.GetProperty("kept").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo([second, third]);
        result.GetProperty("deleted").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo([first]);

        using var listed = await rig.Client.GetAsync("/v2/_backups");
        var ids = (await ReadAsync(listed)).GetProperty("sets").EnumerateArray().Select(s => s.GetProperty("id").GetString()).ToList();
        ids.Should().Equal(third, second);   // newest first
    }

    // ---- the refusals of R4.2 and the closed bodies ----

    [Fact]
    public async Task Restore_and_swap_refuse_by_name()
    {
        await using var rig = await StartAsync();
        await MakeBoxWithDocumentsAsync(rig, "shop", documents: 1);
        var set = await BackupAsync(rig, "x");

        // -sys- is never restored online.
        using (var sys = await rig.Client.PostAsync($"/v2/_backups/{set}/_restore", Json("{\"database\":\"-sys-\",\"as\":\"sys-copy\"}")))
        {
            sys.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await sys.Content.ReadAsStringAsync()).Should().Contain("name_reserved");
        }

        // A taken name is already_exists, as creating an existing database answers.
        using (var taken = await rig.Client.PostAsync($"/v2/_backups/{set}/_restore", Json("{\"database\":\"shop\",\"as\":\"default\"}")))
        {
            taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await taken.Content.ReadAsStringAsync()).Should().Contain("already_exists");
        }

        // A name that breaks the name rules.
        using (var reserved = await rig.Client.PostAsync($"/v2/_backups/{set}/_restore", Json("{\"database\":\"shop\",\"as\":\"_nope\"}")))
        {
            reserved.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        }

        // A set that does not exist, and a database the set does not hold.
        using (var noSet = await rig.Client.PostAsync("/v2/_backups/20260101T000000000Z-aaaaaaaa/_restore", Json("{\"database\":\"shop\",\"as\":\"x\"}")))
        {
            noSet.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using (var noDb = await rig.Client.PostAsync($"/v2/_backups/{set}/_restore", Json("{\"database\":\"ghost\",\"as\":\"x\"}")))
        {
            noDb.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await noDb.Content.ReadAsStringAsync()).Should().Contain("ghost");
        }

        // A body is closed to its own keys.
        using (var extra = await rig.Client.PostAsync($"/v2/_backups/{set}/_restore", Json("{\"database\":\"shop\",\"as\":\"x\",\"overwrite\":true}")))
        {
            extra.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await extra.Content.ReadAsStringAsync()).Should().Contain("overwrite");
        }

        // Swap: never -sys-, never a missing database, never a database with itself.
        using (var swapSys = await rig.Client.PostAsync("/v2/dbs/shop/_swap", Json("{\"with\":\"-sys-\"}")))
        {
            swapSys.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        }

        using (var swapMissing = await rig.Client.PostAsync("/v2/dbs/shop/_swap", Json("{\"with\":\"ghost\"}")))
        {
            swapMissing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using (var swapSelf = await rig.Client.PostAsync("/v2/dbs/shop/_swap", Json("{\"with\":\"shop\"}")))
        {
            swapSelf.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        // None of the refusals changed anything.
        (await CountDocumentsAsync(rig, "shop")).Should().Be(1);
    }

    // ---- R2.3, R2.6, R2.7, R2.8: one at a time, cancel, shutdown, at the exact interleaving ----

    /// <summary>
    /// The real <see cref="CrystalBackups"/>, with a hook in front of its backup: a backup enters, signals
    /// <see cref="Entered"/>, and waits for <see cref="Release"/> or its cancellation. The test reaches "a backup is
    /// running" at an exact point instead of hoping a slow copy is still running (playbook § 5).
    /// </summary>
    private sealed class GatedBackup(IStowBackup inner) : IStowBackup
    {
        public TaskCompletionSource Entered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Gated { get; set; } = true;
        private volatile bool _inside;

        public void Arm()
        {
            Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Gated = true;
        }

        public async Task<BackupSet> BackupAsync(string? label, CancellationToken cancellationToken = default)
        {
            if (Gated)
            {
                _inside = true;
                try
                {
                    Entered.TrySetResult();
                    await Release.Task.WaitAsync(cancellationToken);
                }
                finally
                {
                    _inside = false;
                }
            }

            return await inner.BackupAsync(label, cancellationToken);
        }

        public BackupProgress? Running => _inside ? new BackupProgress(0, 3, 0) : inner.Running;
        public Task<BackupListing> ListAsync(CancellationToken c = default) => inner.ListAsync(c);
        public Task<BackupSet?> GetAsync(string s, CancellationToken c = default) => inner.GetAsync(s, c);
        public Task<BackupVerification> VerifyAsync(string s, bool d, CancellationToken c = default) => inner.VerifyAsync(s, d, c);
        public Task<BackupPurge> PurgeAsync(int k, CancellationToken c = default) => inner.PurgeAsync(k, c);
        public Task<Stow.Engine.DatabaseInfo> RestoreCopyAsync(string s, string d, string a, CancellationToken c = default) => inner.RestoreCopyAsync(s, d, a, c);
        public Task SwapDatabasesAsync(string a, string b, CancellationToken c = default) => inner.SwapDatabasesAsync(a, b, c);
    }

    [Fact]
    public async Task One_backup_at_a_time_cancel_ends_a_waiting_request_and_shutdown_cancels_a_running_backup()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "stow-gated-data-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(Path.GetTempPath(), "stow-gated-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        var engine = CrystalEngine.Open(dataDir);
        var gated = new GatedBackup(new CrystalBackups(engine, new CrystalBackupSettings(root)));
        var options = new StowServerOptions
        {
            DataDir = dataDir,
            Api = new EndpointOptions { Host = "127.0.0.1", Port = 0 },
            Explorer = new ExplorerOptions { Enabled = false, Host = "127.0.0.1", Port = 0 },
            Backup = new BackupOptions { Root = root },
        };

        var (app, catalog, _) = StowServerApp.Build(options, engine, backup: gated);
        var salt = TokenHasher.GenerateSalt();
        catalog.SaveCredential(new CredentialRecord
        {
            Id = "root",
            Salt = salt,
            Hash = TokenHasher.HashSecret("pw", salt),
            Grants = new() { ["*"] = StowRole.Admin },
        });

        await app.StartAsync();
        var stopped = false;
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "stow_root_pw");

            // A backup that waits for its end (R2.2), held running at the hook.
            var waiting = client.PostAsync("/v2/_backups?wait=true", Json("{\"label\":\"held\"}"));
            await gated.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

            // R2.6: its progress, and when it started.
            using (var running = await client.GetAsync("/v2/_backups/_running"))
            {
                running.StatusCode.Should().Be(HttpStatusCode.OK);
                var progress = await ReadAsync(running);
                progress.GetProperty("databasesTotal").GetInt32().Should().Be(3);
                progress.TryGetProperty("started", out _).Should().BeTrue();
            }

            // R2.3: a second backup is refused, naming when the running one started.
            using (var second = await client.PostAsync("/v2/_backups", null))
            {
                second.StatusCode.Should().Be(HttpStatusCode.Conflict);
                (await second.Content.ReadAsStringAsync()).Should().Contain("backup_in_progress").And.Contain("started at");
            }

            // /stats shows it running (design § 5).
            using (var stats = await client.GetAsync("/stats"))
            {
                (await ReadAsync(stats)).GetProperty("backup").GetProperty("running").ValueKind.Should().Be(JsonValueKind.Object);
            }

            // R2.8: cancel. The waiting request hears of it; no set was written (R2.7).
            using (var cancelled = await client.DeleteAsync("/v2/_backups/_running"))
            {
                cancelled.StatusCode.Should().Be(HttpStatusCode.NoContent);
            }

            using (var ended = await waiting.WaitAsync(TimeSpan.FromSeconds(30)))
            {
                ended.StatusCode.Should().Be(HttpStatusCode.Conflict);
                (await ended.Content.ReadAsStringAsync()).Should().Contain("cancelled");
            }

            (await client.GetAsync("/v2/_backups/_running")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await client.DeleteAsync("/v2/_backups/_running")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            using (var listed = await client.GetAsync("/v2/_backups"))
            {
                (await ReadAsync(listed)).GetProperty("sets").GetArrayLength().Should().Be(0, "a cancelled backup leaves no set");
            }

            using (var stats = await client.GetAsync("/stats"))
            {
                var last = (await ReadAsync(stats)).GetProperty("backup").GetProperty("last");
                last.GetProperty("succeeded").GetBoolean().Should().BeFalse();
                last.GetProperty("message").GetString().Should().Contain("cancelled");
            }

            // The next backup is accepted at once, and is a real set.
            gated.Gated = false;
            using (var next = await client.PostAsync("/v2/_backups?wait=true", null))
            {
                next.StatusCode.Should().Be(HttpStatusCode.OK, await next.Content.ReadAsStringAsync());
            }

            // R2.7: the server's shutdown cancels a running backup, and waits for it to end; no set is added.
            gated.Arm();
            using (var accepted = await client.PostAsync("/v2/_backups", null))
            {
                accepted.StatusCode.Should().Be(HttpStatusCode.Accepted);
            }

            await gated.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await app.StopAsync().WaitAsync(TimeSpan.FromSeconds(30));
            stopped = true;
            gated.Release.Task.IsCompleted.Should().BeFalse("the backup ended by its cancellation, not by being let through");
        }
        finally
        {
            if (!stopped)
            {
                await app.StopAsync();
            }

            await app.DisposeAsync();
            await engine.DisposeAsync();
        }

        // After the shutdown: one set, the one let through.
        var after = CrystalEngine.Open(dataDir);
        try
        {
            var listing = await new CrystalBackups(after, new CrystalBackupSettings(root)).ListAsync();
            listing.Sets.Should().HaveCount(1, "the backup the shutdown cancelled left no set");
        }
        finally
        {
            await after.DisposeAsync();
            try { Directory.Delete(dataDir, recursive: true); } catch (IOException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    // ---- R3.5: SystemD.Crystal's own root lock, held at an exact point ----

    [Fact]
    public async Task While_another_operation_holds_the_root_lock_listing_answers_stale_and_the_rest_refuse_by_name()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "stow-held-data-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(Path.GetTempPath(), "stow-held-root-" + Guid.NewGuid().ToString("N"));
        try
        {
            string set;
            await using (var stow = await StowLocal.StartAsync(new StowLocalOptions { DataDir = dataDir, Port = 0, Backup = new BackupOptions { Root = root } }))
            {
                using var client = stow.CreateClient();
                await Created(await client.PostAsync("/v2/dbs", Json("{\"name\":\"shop\"}")));
                using (var taken = await client.PostAsync("/v2/_backups?wait=true", null))
                {
                    taken.StatusCode.Should().Be(HttpStatusCode.OK);
                    set = (await ReadAsync(taken)).GetProperty("id").GetString()!;
                }

                var backups = (CrystalBackups)stow.Services.GetRequiredService<IStowBackup>();
                using (backups.HoldRoot())
                {
                    // Listing never waits: the last listing, marked stale.
                    using (var listed = await client.GetAsync("/v2/_backups"))
                    {
                        listed.StatusCode.Should().Be(HttpStatusCode.OK);
                        var body = await ReadAsync(listed);
                        body.GetProperty("stale").GetBoolean().Should().BeTrue();
                        body.GetProperty("sets").GetArrayLength().Should().Be(1);
                    }

                    // Verify, purge, restore and a new backup need the lock: 409, and the message says another holds it.
                    var refused = new (string Path, string Body)[]
                    {
                        ($"/v2/_backups/{set}/_verify", "{}"),
                        ("/v2/_backups/_purge", "{\"keepLast\":1}"),
                        ($"/v2/_backups/{set}/_restore", "{\"database\":\"shop\",\"as\":\"shop-copy\"}"),
                        ("/v2/_backups?wait=true", "{}"),
                    };

                    foreach (var (path, body) in refused)
                    {
                        using var response = await client.PostAsync(path, Json(body));
                        var text = await response.Content.ReadAsStringAsync();
                        response.StatusCode.Should().Be(HttpStatusCode.Conflict, $"{path}: {text}");
                        text.Should().Contain("backup_in_progress", path).And.Contain("held by", path);
                    }
                }

                // Released: the listing is read afresh, and nothing was changed by the refusals.
                using (var listed = await client.GetAsync("/v2/_backups"))
                {
                    var body = await ReadAsync(listed);
                    body.TryGetProperty("stale", out _).Should().BeFalse();
                    body.GetProperty("sets").GetArrayLength().Should().Be(1);
                }

                (await client.GetAsync("/v2/dbs/shop-copy/boxes")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            }

            // A server started on a root a backup was written to accepts it (R1.1). With no listing yet to answer from,
            // a listing under another's lock is refused rather than answered empty.
            await using (var again = await StowLocal.StartAsync(new StowLocalOptions { DataDir = dataDir, Port = 0, Backup = new BackupOptions { Root = root } }))
            {
                using var client = again.CreateClient();
                var backups = (CrystalBackups)again.Services.GetRequiredService<IStowBackup>();
                using (backups.HoldRoot())
                {
                    using var listed = await client.GetAsync("/v2/_backups");
                    listed.StatusCode.Should().Be(HttpStatusCode.Conflict);
                    (await listed.Content.ReadAsStringAsync()).Should().Contain("backup_in_progress");
                }
            }
        }
        finally
        {
            try { Directory.Delete(dataDir, recursive: true); } catch (IOException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}

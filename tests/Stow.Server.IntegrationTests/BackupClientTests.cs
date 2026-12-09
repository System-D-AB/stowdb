#nullable enable

using Stow.Hosting;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Server.Hosting;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// Spec 006 C1 (R7.2): the .NET admin client's backup methods, the online path the tool uses, against a real server
/// with a real backup root. Every field the client reads is one the protocol's § 5.15 publishes.
/// </summary>
public sealed class BackupClientTests
{
    [Fact]
    public async Task The_admin_client_backs_up_lists_verifies_purges_restores_as_a_copy_and_swaps()
    {
        var root = Path.Combine(Path.GetTempPath(), "stow-client-root-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var stow = await StowLocal.StartAsync(new StowLocalOptions { Backup = new BackupOptions { Root = root } });
            using var http = stow.CreateClient();
            (await http.PostAsync("/v2/dbs", new StringContent("{\"name\":\"shop\"}", Encoding.UTF8, "application/json"))).EnsureSuccessStatusCode();

            using var sdk = new StowClient(new StowClientOptions { BaseUrl = stow.ApiUri.ToString(), AuthToken = stow.AdminToken });
            var admin = sdk.Admin;

            // Nothing runs, nothing is listed.
            (await admin.GetRunningBackupAsync()).Value.Should().BeNull();
            (await admin.CancelBackupAsync()).Value.Should().BeFalse();
            (await admin.ListBackupsAsync()).Value!.Sets.Should().BeEmpty();

            // A backup that waits returns the set; one that does not returns at once.
            var first = await admin.StartBackupAsync("one", wait: true);
            first.IsSuccess.Should().BeTrue(first.Error?.Message);
            first.Value!.Label.Should().Be("one");
            first.Value.Databases.Select(d => d.Name).Should().Contain(["-sys-", "default", "shop"]);
            first.Value.Completed.Offset.Should().Be(TimeSpan.Zero);

            var second = await admin.StartBackupAsync("two", wait: true);
            second.IsSuccess.Should().BeTrue(second.Error?.Message);

            var listed = (await admin.ListBackupsAsync()).Value!;
            listed.Sets.Select(s => s.Id).Should().Equal(second.Value!.Id, first.Value.Id);
            listed.Stale.Should().BeFalse();
            listed.Damaged.Should().BeEmpty();

            (await admin.GetBackupAsync(first.Value.Id)).Value!.Id.Should().Be(first.Value.Id);
            var missing = await admin.GetBackupAsync("20260101T000000000Z-aaaaaaaa");
            missing.IsSuccess.Should().BeFalse();
            missing.Error!.Code.Should().Be("not_found");

            var verified = (await admin.VerifyBackupAsync(first.Value.Id, deep: true)).Value!;
            verified.Ok.Should().BeTrue();
            verified.Deep.Should().BeTrue();
            verified.Databases.Should().OnlyContain(d => d.Ok);

            // Restore as a copy, swap, and the names follow.
            (await admin.RestoreBackupCopyAsync(second.Value.Id, "shop", "shop-restored")).Value.Should().Be("shop-restored");
            (await admin.SwapDatabasesAsync("shop", "shop-restored")).IsSuccess.Should().BeTrue();
            (await admin.ListDatabasesAsync()).Value!.Select(d => d.Name).Should().Contain(["shop", "shop-restored"]);

            // A refusal is the server's, by code.
            var refused = await admin.PurgeBackupsAsync(0);
            refused.IsSuccess.Should().BeFalse();
            refused.Error!.Code.Should().Be("invalid_parameter");

            var purged = (await admin.PurgeBackupsAsync(1)).Value!;
            purged.Kept.Should().Equal(second.Value.Id);
            purged.Deleted.Should().Equal(first.Value.Id);

            // Without wait the call returns once the server accepted the backup.
            var accepted = await admin.StartBackupAsync(wait: false);
            accepted.IsSuccess.Should().BeTrue(accepted.Error?.Message);
            accepted.Value.Should().BeNull();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task On_a_server_with_no_backup_root_the_client_hears_backup_not_configured()
    {
        await using var stow = await StowLocal.StartAsync();
        using var sdk = new StowClient(new StowClientOptions { BaseUrl = stow.ApiUri.ToString(), AuthToken = stow.AdminToken });

        var result = await sdk.Admin.StartBackupAsync(wait: true);
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("backup_not_configured");
        result.Error.Remedy.Should().Contain("backup.root");
    }
}

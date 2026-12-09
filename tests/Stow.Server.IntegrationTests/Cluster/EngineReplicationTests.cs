using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Storage.Crystal;
using Xunit;

namespace Stow.Server.IntegrationTests.Cluster;

/// <summary>
/// Spec 003 task A2: the engine's replication surface over SystemD.Crystal, without the cluster service. A primary and a
/// standby in one process: the standby receives a new database, a new stow_box and a document, and refuses a write.
/// </summary>
public sealed class EngineReplicationTests : IAsyncLifetime
{
    private const string Secret = "engine-replication-test-secret";
    private static readonly string O1 = Guid.CreateVersion7().ToString();
    private static readonly string O2 = Guid.CreateVersion7().ToString();

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stow-repl-" + Guid.NewGuid().ToString("N"));
    private CrystalEngine _primary = null!;
    private CrystalEngine _standby = null!;

    public Task InitializeAsync()
    {
        _primary = Open("a", startsStandby: false);
        _primary.Listen();
        _standby = Open("b", startsStandby: true);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _standby.DisposeAsync();
        await _primary.DisposeAsync();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void A_new_store_that_starts_as_a_standby_makes_nothing_of_its_own()
    {
        _standby.Role.Should().Be(ReplicaRole.Standby);
        _standby.HasSystemDatabase.Should().BeFalse("a standby's -sys- comes from its primary");
        _primary.Role.Should().Be(ReplicaRole.Primary);
        _primary.HasSystemDatabase.Should().BeTrue();
    }

    [Fact]
    public async Task A_standby_receives_databases_stow_boxes_and_documents_and_refuses_writes()
    {
        _standby.Follow(_primary.Status().ListenerEndpoint!);

        await _primary.CreateDatabaseAsync("shop");
        var shop = await _primary.OpenDatabaseAsync("shop");
        await shop.CreateBoxAsync("orders");
        await shop.SaveDocumentAsync("orders", new SaveDocumentRequest(O1, "{\"id\":\"" + O1 + "\",\"total\":12}"));

        // Databases are bootstrapped side by side, so shop may arrive before -sys-: wait for both.
        await Eventually(async () =>
        {
            await _standby.RefreshAsync();
            return _standby.HasSystemDatabase
                && (await _standby.ListDatabasesAsync()).Any(d => d.Name == "shop")
                && _standby.Status().Followed.All(f => f.Lag == 0);
        });
        var copy = await _standby.OpenDatabaseAsync("shop");
        (await copy.ListBoxesAsync()).Select(b => b.Name).Should().Contain("orders");
        var document = await copy.GetDocumentAsync("orders", O1);
        document.Body.Should().Contain("\"total\":12");

        var write = () => copy.SaveDocumentAsync("orders", new SaveDocumentRequest(O2, "{\"id\":\"" + O2 + "\"}"));
        await write.Should().ThrowAsync<NotPrimaryException>();
    }

    [Fact]
    public async Task A_promoted_standby_takes_writes_at_a_higher_epoch()
    {
        _standby.Follow(_primary.Status().ListenerEndpoint!);
        await _primary.CreateDatabaseAsync("shop");
        await Eventually(async () => (await _standby.ListDatabasesAsync()).Any(d => d.Name == "shop"));

        _primary.Fence("test: the primary is lost");
        _standby.StopFollowing();
        var epoch = _standby.Promote("test", _primary.Epoch + 1);
        await _standby.RefreshAsync();

        epoch.Should().BeGreaterThan(_primary.Epoch);
        var shop = await _standby.OpenDatabaseAsync("shop");
        await shop.CreateBoxAsync("orders");
        await shop.SaveDocumentAsync("orders", new SaveDocumentRequest(O1, "{\"id\":\"" + O1 + "\"}"));
        (await shop.GetDocumentAsync("orders", O1)).Should().NotBeNull();
    }

    private CrystalEngine Open(string name, bool startsStandby) => CrystalEngine.Open(
        Path.Combine(_root, name),
        options: new CrystalEngineOptions
        {
            Replication = new CrystalReplicationSettings
            {
                Secret = Secret,
                ListenEndpoint = "127.0.0.1:0",
                NewStoreStartsStandby = startsStandby,
            },
        });

    internal static async Task Eventually(Func<Task<bool>> condition, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The condition did not hold within {seconds} s.");
            }

            await Task.Delay(50);
        }
    }
}

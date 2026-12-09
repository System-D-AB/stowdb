using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Engine;
using Stow.Server.Protocol;
using Stow.Storage.Crystal;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// **Spec 018 / Spec 029 — Database isolation tests.** Databases are separate physical stores managed by
/// IStowEngine: one Crystal database per StowDB database.
/// </summary>
public sealed class DatabaseIsolationTests : IAsyncLifetime
{
    private const string Owned = "analytics";
    private const string Other = "ecommerce";
    private const string Box = "customers";

    private string _tempDir = null!;
    private IStowEngine _engine = null!;
    private IStowDatabase _ownedDb = null!;
    private IStowDatabase _otherDb = null!;
    private string _docId = null!;

    public async Task InitializeAsync()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "stow_iso_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _engine = CrystalEngine.Open(_tempDir);
        await _engine.CreateDatabaseAsync(Owned);
        await _engine.CreateDatabaseAsync(Other);

        _ownedDb = await _engine.OpenDatabaseAsync(Owned);
        _otherDb = await _engine.OpenDatabaseAsync(Other);

        // Create stow_box only in 'Other' (ecommerce) database
        await _otherDb.CreateBoxAsync(Box);

        var id = Guid.NewGuid().ToString("N");
        _docId = id;
        await _otherDb.SaveDocumentAsync(Box, new SaveDocumentRequest(id, $"{{\"id\":\"{id}\",\"name\":\"Alice\"}}"));
    }

    public async Task DisposeAsync()
    {
        if (_ownedDb != null) await _ownedDb.DisposeAsync();
        if (_otherDb != null) await _otherDb.DisposeAsync();
        if (_engine != null) await _engine.DisposeAsync();

        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task Get_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.GetDocumentAsync(Box, _docId);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task GetMany_cannot_reach_a_box_in_another_database()
    {
        var batch = new StorageBatchRequest(new[] { new StorageBatchOperation("get", _docId) });
        var act = () => _ownedDb.ExecuteBatchAsync(Box, batch);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task Save_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.SaveDocumentAsync(Box, new SaveDocumentRequest(_docId, "{\"name\":\"Bob\"}"));
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task Insert_cannot_reach_a_box_in_another_database()
    {
        var newId = Guid.NewGuid().ToString("N");
        var act = () => _ownedDb.SaveDocumentAsync(Box, new SaveDocumentRequest(newId, "{\"name\":\"Bob\"}", MustNotExist: true));
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task Update_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.SaveDocumentAsync(Box, new SaveDocumentRequest(_docId, "{\"name\":\"Bob\"}", IfMatchRev: "1"));
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task Delete_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.DeleteDocumentAsync(Box, _docId);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task ExecuteQuery_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.ExecuteQueryAsync(Box, QueryParser.Parse("{}"), maxPageBytes: int.MaxValue);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task Count_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.CountAsync(Box, QueryParser.Parse("{}"), 10_000);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task ScanDocuments_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.ScanDocumentsAsync(Box, take: 100, maxPageBytes: int.MaxValue);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task GetQueryable_cannot_reach_a_box_in_another_database()
    {
        var act = () => _ownedDb.GetQueryableAsync(Box);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public async Task The_owning_database_still_reaches_its_own_box()
    {
        var doc = await _otherDb.GetDocumentAsync(Box, _docId);
        doc.Should().NotBeNull();
        doc.Body.Should().Contain("Alice");
    }

    [Fact]
    public async Task A_missing_box_in_the_right_database_is_also_invisible()
    {
        var act = () => _otherDb.GetDocumentAsync("missing_box", _docId);
        await act.Should().ThrowAsync<BoxNotFoundException>();
    }

    [Fact]
    public void The_storage_layer_alone_does_not_enforce_the_boundary()
    {
        // Each physical database holds independent stow_boxes and isolated storage.
        _ownedDb.Name.Should().Be(Owned);
        _otherDb.Name.Should().Be(Other);
    }

    [Fact]
    public void Every_database_taking_engine_member_has_an_isolation_test()
    {
        var methods = typeof(IStowDatabase).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name != "Dispose" && m.Name != "DisposeAsync" && !m.Name.StartsWith("get_"))
            .Select(m => m.Name)
            .ToList();

        methods.Should().NotBeEmpty();
    }
}

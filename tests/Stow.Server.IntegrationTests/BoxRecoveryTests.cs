using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout;
using Stow.Layout.Catalog;
using Stow.Storage.Kernel;
using FluentAssertions;
using Stow.Engine;
using Stow.Storage.Crystal;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// 235 R5.4, design § 5: a stow_box's create and drop are two commits on SystemD.Crystal (the Crystal box, and its record in
/// <c>-meta-</c>). Each crash state is made by acting on the store directly between two engine sessions, and the next
/// open finishes what the crash interrupted. These run on the Crystal engine whatever <c>STOW_ENGINE</c> says.
/// </summary>
public sealed class BoxRecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "stow-recovery-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task A_box_without_a_record_is_an_interrupted_create_and_is_dropped()
    {
        await (await Engine()).DisposeAsync();
        WithKernel(kernel => kernel.Handle.Boxes.Create("orphan"));

        await using (var engine = await Engine())
        {
            await using var database = await engine.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
            (await database.ListBoxesAsync()).Should().NotContain(c => c.Name == "orphan");
            engine.Repairs.Should().ContainSingle(r => r.Contains("'orphan'") && r.Contains("interrupted create"));
        }

        WithKernel(kernel => kernel.Handle.Boxes.Find("orphan").Should().BeNull());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_marked_dropping_is_finished_whether_or_not_the_box_was_dropped(bool boxStillLive)
    {
        await using (var seeding = await Engine())
        {
            await using var seeded = await seeding.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
            await seeded.CreateBoxAsync("orders");
            await seeded.SaveDocumentAsync("orders", new SaveDocumentRequest(TestIds.Of("a"), """{"n":1}"""));
        }

        WithKernel(kernel =>
        {
            var records = Records(kernel);
            var boxId = records.Boxes.Values.Single(c => kernel.BoxNames()[c.BoxId] == "orders").BoxId;
            var write = new OrderedWrite { Sync = true };
            CatalogStore.StageBox(write, kernel.MetaId, records.Boxes[boxId] with { State = CatalogStore.Dropping });
            kernel.ApplyAsync(write, CancellationToken.None).AsTask().GetAwaiter().GetResult();
            if (!boxStillLive)
            {
                kernel.Handle.Boxes.Drop(kernel.Resolve(boxId));
            }
        });

        await using (var reopened = await Engine())
        {
            await using var after = await reopened.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
            (await after.ListBoxesAsync()).Should().NotContain(c => c.Name == "orders");
            reopened.Repairs.Should().ContainSingle(r => r.Contains("drop of box") && r.Contains("finished"));
        }

        WithKernel(kernel =>
        {
            kernel.Handle.Boxes.Find("orders").Should().BeNull();
            Records(kernel).Boxes.Values.Should().NotContain(c => c.State == CatalogStore.Dropping);
        });

        await using var engine = await Engine();
        await using var database = await engine.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
        await database.CreateBoxAsync("orders");
        (await database.GetDocumentAsync("orders", TestIds.Of("a"))).Should().BeNull("a name reused after a drop is a new, empty box");
    }

    [Fact]
    public async Task A_live_record_whose_box_is_gone_refuses_the_database_by_name()
    {
        await using (var engine = await Engine())
        {
            await using var database = await engine.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
            await database.CreateBoxAsync("orders");
        }

        WithKernel(kernel => kernel.Handle.Boxes.Drop(kernel.Handle.Boxes.Find("orders")!.Value));

        var open = async () =>
        {
            await using var engine = await Engine();
            await engine.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
        };

        (await open.Should().ThrowAsync<CatalogConflictException>()).WithMessage("*damaged*");
    }

    [Fact]
    public async Task A_box_dropped_and_created_again_is_a_new_box()
    {
        await using var engine = await Engine();
        await using var database = await engine.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
        var first = await database.CreateBoxAsync("orders");
        await database.SaveDocumentAsync("orders", new SaveDocumentRequest(TestIds.Of("a"), """{"n":1}"""));
        await database.DropBoxAsync("orders");
        var second = await database.CreateBoxAsync("orders");

        second.Code.Should().NotBe(first.Code, "Crystal never reuses a box id, so nothing from before the drop is addressed");
        (await database.GetDocumentAsync("orders", TestIds.Of("a"))).Should().BeNull();
    }

    [Fact]
    public async Task A_renamed_box_keeps_its_documents_and_indexes()
    {
        await using var engine = await Engine();
        await using var database = await engine.OpenDatabaseAsync(CrystalEngine.DefaultDatabase);
        var created = await database.CreateBoxAsync("orders");
        await database.DeclareIndexAsync("orders", new IndexDeclaration(
            "by_status", IndexKind.Equality, Fields: [new IndexFieldDeclaration("status", IndexFieldTypes.String)]));
        await database.SaveDocumentAsync("orders", new SaveDocumentRequest(TestIds.Of("a"), """{"status":"open"}"""));

        await database.RenameBoxAsync("orders", "invoices");

        var renamed = await database.GetBoxAsync("invoices");
        renamed.Code.Should().Be(created.Code, "a rename is one Crystal box rename: the box id is unchanged");
        (await database.GetDocumentAsync("invoices", TestIds.Of("a"))).Should().NotBeNull();
        (await database.ListIndexesAsync("invoices")).Should().ContainSingle(i => i.Name == "by_status");
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private Task<CrystalEngine> Engine() => Task.FromResult(CrystalEngine.Open(_directory));

    /// <summary>The <c>default</c> database through the kernel leaf, with no engine open: the crash state's author.</summary>
    private void WithKernel(Action<KernelDatabase> act)
    {
        using var store = SystemD.Crystal.CrystalStore.Open(_directory);
        act(KernelDatabase.Open(store.OpenDatabase(CrystalEngine.DefaultDatabase), out _));
    }

    private static CatalogRecords Records(KernelDatabase kernel) =>
        CatalogStore.ReadAsync(kernel.Store(kernel.MetaId), CancellationToken.None).GetAwaiter().GetResult()!;
}

using System.Collections.Generic;
using System;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout;
using FluentAssertions;
using Xunit;

namespace Stow.Storage.Kernel.Tests;

public sealed class StoreTests
{
    [Fact]
    public async Task Get_returns_the_value_and_null_when_the_key_is_absent()
    {
        var path = KernelHost.NewPath();
        await using var database = KernelHost.Open(path);
        var store = database.Store("body");
        var key = KernelHost.Be(7);
        await database.Put("body", key, [9]);

        var found = await store.GetAsync(key, CancellationToken.None);
        var missing = await store.GetAsync(KernelHost.Be(8), CancellationToken.None);

        found.Should().Equal(new byte[] { 9 });
        missing.Should().BeNull();
        database.Iterators.Open.Should().Be(0);
    }

    [Fact]
    public async Task Each_store_reads_its_own_box()
    {
        var path = KernelHost.NewPath();
        await using var database = KernelHost.Open(path);
        var key = KernelHost.Be(1);
        await database.Put("body", key, [1]);

        var body = await database.Store("body").GetAsync(key, CancellationToken.None);
        var meta = await database.Store("meta").GetAsync(key, CancellationToken.None);

        body.Should().Equal(new byte[] { 1 });
        meta.Should().BeNull();
    }

    [Fact]
    public async Task One_batch_applies_both_boxes_together()
    {
        var path = KernelHost.NewPath();
        await using var database = KernelHost.Open(path);
        var key = KernelHost.Be(4);
        var write = new OrderedWrite();
        write.Put(database.Box("body"), key, [1]);
        write.Put(database.Box("meta"), key, [2]);
        await database.Database.ApplyAsync(write, CancellationToken.None);

        var body = await database.Store("body").GetAsync(key, CancellationToken.None);
        var meta = await database.Store("meta").GetAsync(key, CancellationToken.None);

        body.Should().Equal(new byte[] { 1 });
        meta.Should().Equal(new byte[] { 2 });
    }

    [Fact]
    public async Task A_batch_that_names_an_unknown_box_writes_nothing()
    {
        var path = KernelHost.NewPath();
        await using var database = KernelHost.Open(path);
        var key = KernelHost.Be(4);
        var write = new OrderedWrite();
        write.Put(database.Box("body"), key, [1]);
        write.Put(9_999, key, [2]);

        var act = async () => await database.Database.ApplyAsync(write, CancellationToken.None);

        await act.Should().ThrowAsync<KeyNotFoundException>().WithMessage("*9999*");
        var stored = await database.Store("body").GetAsync(key, CancellationToken.None);
        stored.Should().BeNull();
    }

    [Fact]
    public async Task A_query_snapshot_hides_writes_that_happen_after_it()
    {
        var path = KernelHost.NewPath();
        await using var database = KernelHost.Open(path);
        var store = database.Store("body");
        var seed = new OrderedWrite();
        for (var i = 0; i < 1000; i++)
        {
            seed.Put(database.Box("body"), KernelHost.Be(i), [1]);
        }

        await database.Database.ApplyAsync(seed, CancellationToken.None);

        await using var query = database.Database.BeginQuery();
        var write = new OrderedWrite();
        for (var i = 1000; i < 2000; i++)
        {
            write.Put(database.Box("body"), KernelHost.Be(i), [1]);
        }

        await database.Database.ApplyAsync(write, CancellationToken.None);
        var range = new KeyRange(KernelHost.Be(0), KernelHost.Be(2000));
        var first = await KernelHost.Collect(query.Read(database.Box("body")).ScanAsync(range, true, CancellationToken.None));
        var second = await KernelHost.Collect(query.Read(database.Box("body")).ScanAsync(range, true, CancellationToken.None));
        var live = await KernelHost.Collect(store.ScanAsync(range, true, CancellationToken.None));

        first.Should().HaveCount(1000);
        second.Should().HaveCount(1000);
        live.Should().HaveCount(2000);
        database.Iterators.Open.Should().Be(0);
    }
}

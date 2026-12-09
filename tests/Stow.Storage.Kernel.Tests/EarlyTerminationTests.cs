using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout;
using FluentAssertions;
using Xunit;

namespace Stow.Storage.Kernel.Tests;

public sealed class EarlyTerminationTests : IClassFixture<MillionKeyStore>
{
    private readonly MillionKeyStore _store;

    public EarlyTerminationTests(MillionKeyStore store) => _store = store;

    /// <summary>
    /// Counts, not time. A list built before the first yield still finishes quickly
    /// on a warm cache and has still called Next once per key.
    /// C3, 2026-09-22: ScanAsync was pointed at the materialising path, this test
    /// failed, and the path was reverted (the count is now read from Crystal's crystal.scan.steps). Expected _store.Database.Iterators.Next
    /// to be less than 20, but found 1000000 (difference of 999980).
    /// </summary>
    [Fact]
    public async Task Take_ten_stops_the_native_iterator()
    {
        _store.Database.Iterators.ResetMotion();
        var seen = 0;
        await foreach (var _ in _store.Store.ScanAsync(_store.Range, true, CancellationToken.None))
        {
            seen++;
            if (seen == 10)
            {
                break;
            }
        }

        seen.Should().Be(10);
        _store.Database.Iterators.Seek.Should().Be(1);
        _store.Database.Iterators.Next.Should().BeLessThan(20);
        _store.Database.Iterators.Open.Should().Be(0);
    }

    [Fact]
    public async Task A_list_first_consumer_also_walks_every_key()
    {
        _store.Database.Iterators.ResetMotion();
        var all = new List<KeyValue>();
        await foreach (var row in _store.Store.ScanAsync(_store.Range, true, CancellationToken.None))
        {
            all.Add(row);
        }

        _ = all.GetRange(0, 10);
        _store.Database.Iterators.Next.Should().BeGreaterThanOrEqualTo(1_000_000);
        _store.Database.Iterators.Open.Should().Be(0);
    }
}

public sealed class AdjacentKeySpaceTests
{
    /// <summary>
    /// C4, 2026-09-22: with SetIterateUpperBound removed, this returned 20 rows
    /// and did not throw. The eleventh key was 0x02 0x00 0x00 0x00 0x00, the
    /// first key of the adjacent space. The bound was put back.
    /// </summary>
    [Fact]
    public async Task Scan_does_not_return_rows_from_an_adjacent_key_space()
    {
        var path = KernelHost.NewPath();
        await using var database = KernelHost.Open(path);
        var store = database.Store("entries");
        var write = new OrderedWrite();
        for (var i = 0; i < 10; i++)
        {
            write.Put(database.Box("entries"), Prefixed(0x01, i), [1]);
            write.Put(database.Box("entries"), Prefixed(0x02, i), [2]);
        }

        await database.Database.ApplyAsync(write, CancellationToken.None);
        var range = new KeyRange(new byte[] { 0x01 }, new byte[] { 0x02 });
        var rows = await KernelHost.Collect(store.ScanAsync(range, true, CancellationToken.None));

        rows.Should().HaveCount(10);
        rows.Should().OnlyContain(row => row.Key[0] == 0x01);
        database.Iterators.Open.Should().Be(0);
    }

    /// <summary>
    /// 235 design § 8: inside a stow_box's Crystal box an open side would cross the layout's tags (a document scan reaching
    /// index entries), so a Crystal box store refuses an open range rather than read past its tag.
    /// </summary>
    [Fact]
    public async Task An_open_range_is_refused()
    {
        await using var database = KernelHost.Open();
        var store = database.Store("entries");
        var range = new KeyRange(null, new byte[] { 0x02 });

        var act = async () => await KernelHost.Collect(store.ScanAsync(range, true, CancellationToken.None));

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*bounded*");
    }

    private static byte[] Prefixed(byte space, int value)
    {
        var key = new byte[5];
        key[0] = space;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(key.AsSpan(1), value);
        return key;
    }
}

public sealed class MillionKeyStore : IAsyncLifetime
{
    private string _path = "";

    public KernelHost Database { get; private set; } = null!;

    public BoxStore Store { get; private set; } = null!;

    public KeyRange Range { get; } = new(KernelHost.Be(0), KernelHost.Be(1_000_000));

    public async Task InitializeAsync()
    {
        _path = KernelHost.NewPath();
        Database = KernelHost.Open(_path);
        Store = Database.Store("entries");
        var entries = Database.Box("entries");
        const int batch = 10_000;
        for (var start = 0; start < 1_000_000; start += batch)
        {
            var write = new OrderedWrite();
            for (var i = start; i < start + batch; i++)
            {
                write.Put(entries, KernelHost.Be(i), [1]);
            }

            await Database.Database.ApplyAsync(write, CancellationToken.None);
        }
    }

    public async Task DisposeAsync() => await Database.DisposeAsync();
}

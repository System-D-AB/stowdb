using System;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout;
using FluentAssertions;
using Xunit;

namespace Stow.Storage.Kernel.Tests;

public sealed class ReverseScanTests
{
    [Fact]
    public async Task Forward_upper_bound_is_exclusive()
    {
        await using var harness = await Harness.Open();
        var range = new KeyRange(KernelHost.Be(20), KernelHost.Be(50));
        var rows = await KernelHost.Collect(harness.Store.ScanAsync(range, true, CancellationToken.None));

        KernelHost.Hex(rows).Should().Equal(Hex(20), Hex(30), Hex(40));
    }

    [Fact]
    public async Task Reverse_upper_bound_is_exclusive()
    {
        await using var harness = await Harness.Open();
        var range = new KeyRange(KernelHost.Be(20), KernelHost.Be(50));
        var rows = await KernelHost.Collect(harness.Store.ScanAsync(range, false, CancellationToken.None));

        KernelHost.Hex(rows).Should().Equal(Hex(40), Hex(30), Hex(20));
    }

    [Fact]
    public async Task Forward_lower_bound_is_inclusive()
    {
        await using var harness = await Harness.Open();
        var range = new KeyRange(KernelHost.Be(30), KernelHost.Be(50));
        var rows = await KernelHost.Collect(harness.Store.ScanAsync(range, true, CancellationToken.None));

        KernelHost.Hex(rows).Should().Equal(Hex(30), Hex(40));
    }

    /// <summary>
    /// The lower bound is native (<c>iterate_lower_bound</c>) since the 11.8.1 upgrade,
    /// not an in-loop comparison. Demonstrated red 2026-09-23 by deleting the
    /// <c>SetIterateLowerBound</c> call: this test failed with
    /// {"00000028", "0000001E", "00000014", "0000000A"} contains 2 item(s) too many,
    /// and <see cref="Reverse_upper_bound_is_exclusive"/> failed in the same run with
    /// 1 too many. The scan ran to the start of the column family both times.
    /// </summary>
    [Fact]
    public async Task Reverse_lower_bound_stops_before_the_key_below_it()
    {
        await using var harness = await Harness.Open();
        var range = new KeyRange(KernelHost.Be(30), KernelHost.Be(50));
        var rows = await KernelHost.Collect(harness.Store.ScanAsync(range, false, CancellationToken.None));

        KernelHost.Hex(rows).Should().Equal(Hex(40), Hex(30));
        harness.Database.Iterators.Open.Should().Be(0);
    }

    private static string Hex(int value) => Convert.ToHexString(KernelHost.Be(value));

    private sealed class Harness : IAsyncDisposable
    {
        public KernelHost Database { get; }
        public BoxStore Store { get; }

        private Harness(string path, KernelHost database)
        {
            Database = database;
            Store = database.Store("entries");
        }



        public static async Task<Harness> Open()
        {
            var path = KernelHost.NewPath();
            var database = KernelHost.Open(path);
            var write = new OrderedWrite();
            foreach (var value in new[] { 10, 20, 30, 40, 50 })
            {
                write.Put(database.Box("entries"), KernelHost.Be(value), [1]);
            }

            await database.Database.ApplyAsync(write, CancellationToken.None);
            return new Harness(path, database);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}

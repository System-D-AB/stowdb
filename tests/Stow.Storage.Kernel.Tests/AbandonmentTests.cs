using System;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout;
using FluentAssertions;
using Xunit;

namespace Stow.Storage.Kernel.Tests;

public sealed class AbandonmentTests
{
    [Fact]
    public async Task Abandon_before_the_first_move_opens_no_iterator()
    {
        await using var harness = await Harness.Open();
        var enumerator = harness.Store.ScanAsync(harness.Range, true, CancellationToken.None).GetAsyncEnumerator();
        await enumerator.DisposeAsync();

        harness.Database.Iterators.Opened.Should().Be(0);
        harness.Database.Iterators.Open.Should().Be(0);
    }

    [Fact]
    public async Task Break_in_the_middle_releases_the_iterator()
    {
        await using var harness = await Harness.Open();
        var seen = 0;
        await foreach (var _ in harness.Store.ScanAsync(harness.Range, true, CancellationToken.None))
        {
            seen++;
            if (seen == 2)
            {
                break;
            }
        }

        seen.Should().Be(2);
        harness.Database.Iterators.Opened.Should().Be(1);
        harness.Database.Iterators.Open.Should().Be(0);
        harness.Database.Iterators.Next.Should().BeLessThan(5);
    }

    [Fact]
    public async Task Reading_the_last_element_releases_the_iterator()
    {
        await using var harness = await Harness.Open();
        var rows = await KernelHost.Collect(harness.Store.ScanAsync(harness.Range, true, CancellationToken.None));

        rows.Should().HaveCount(5);
        harness.Database.Iterators.Opened.Should().Be(1);
        harness.Database.Iterators.Open.Should().Be(0);
    }

    [Fact]
    public async Task A_throw_in_the_consumer_releases_the_iterator()
    {
        await using var harness = await Harness.Open();
        var act = async () =>
        {
            await foreach (var _ in harness.Store.ScanAsync(harness.Range, true, CancellationToken.None))
            {
                throw new InvalidOperationException("consumer");
            }
        };

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("consumer");
        harness.Database.Iterators.Opened.Should().Be(1);
        harness.Database.Iterators.Open.Should().Be(0);
    }

    [Fact]
    public async Task A_cancelled_token_releases_the_iterator()
    {
        await using var harness = await Harness.Open();
        using var cts = new CancellationTokenSource();
        var seen = 0;
        var act = async () =>
        {
            await foreach (var _ in harness.Store.ScanAsync(harness.Range, true, cts.Token))
            {
                seen++;
                if (seen == 1)
                {
                    cts.Cancel();
                }
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        harness.Database.Iterators.Opened.Should().Be(1);
        harness.Database.Iterators.Open.Should().Be(0);
    }

    private sealed class Harness : IAsyncDisposable
    {
        public KernelHost Database { get; }
        public BoxStore Store { get; }
        public KeyRange Range { get; } = new(KernelHost.Be(0), KernelHost.Be(5));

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
            for (var i = 0; i < 5; i++)
            {
                write.Put(database.Box("entries"), KernelHost.Be(i), [1]);
            }

            await database.Database.ApplyAsync(write, CancellationToken.None);
            return new Harness(path, database);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}

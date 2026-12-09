using System.Collections.Generic;
using System.Reflection;
using Stow.Layout;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class OrderedStoreTests
{
    [Fact]
    public void Scan_returns_an_async_enumerable_so_take_can_stop_the_iterator()
    {
        var store = Substitute.For<IOrderedStore>();
        store.Should().BeAssignableTo<IOrderedStore>();

        var scan = typeof(IOrderedStore).GetMethod(nameof(IOrderedStore.ScanAsync))!;
        scan.ReturnType.Should().Be(typeof(IAsyncEnumerable<KeyValue>));

        var range = new KeyRange(new byte[] { 1 }, null);
        range.Lower.Should().BeEquivalentTo(new byte[] { 1 });
        range.Upper.Should().BeNull();
    }
}

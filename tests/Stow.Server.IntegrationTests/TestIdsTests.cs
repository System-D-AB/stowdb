using System;
using System.Linq;
using FluentAssertions;
using Stow.Tests.Shared;
using Xunit;

namespace Stow.Server.IntegrationTests;

/// <summary>
/// The test-key helper many suites rely on since spec 010: a readable key becomes a valid UUIDv7, the key reads back,
/// and keys keep their ordinal order as ids, so tests that expect id order keep meaning what they say.
/// </summary>
public sealed class TestIdsTests
{
    private static readonly string[] Keys = ["", "1", "10", "2", "999", "a", "b", "c_12", "d1", "item1", "sku_0025", "zzzzzzzzzzzzzzz"];

    [Fact]
    public void Every_key_becomes_a_UUIDv7_and_reads_back()
    {
        foreach (var key in Keys)
        {
            var id = TestIds.Of(key);
            var guid = Guid.Parse(id);
            guid.Version.Should().Be(7, $"key '{key}'");
            global::Stow.Engine.StowId.IsUuidV7(guid).Should().BeTrue($"key '{key}'");
            id.Should().Be(guid.ToString("N"));
            TestIds.KeyOf(id).Should().Be(key);
        }
    }

    [Fact]
    public void Ids_sort_as_their_keys_do()
    {
        var byKey = Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var byId = Keys.OrderBy(k => Guid.Parse(TestIds.Of(k))).ToArray();
        byId.Should().Equal(byKey);
    }

    [Fact]
    public void A_key_too_long_for_the_id_is_refused()
    {
        var act = () => TestIds.Of(new string('x', 16));
        act.Should().Throw<ArgumentException>();
    }
}

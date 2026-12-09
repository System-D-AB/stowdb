using System;
using System.Text;
using System.Threading;
using FluentAssertions;
using Stow.Server.Protocol;
using Xunit;

namespace Stow.Server.Tests;

public class IdempotencyStoreTests
{
    [Fact]
    public void StoreAndRetrieve_WorksCorrectly_Spec020_C1()
    {
        var store = new IdempotencyStore();
        var outcome = new IdempotentOutcome
        {
            StatusCode = 201,
            Body = Encoding.UTF8.GetBytes("{\"id\":\"doc1\"}"),
            ETag = "\"1\""
        };

        store.Store("alice", "db1", "key-123", outcome);

        store.TryGet("alice", "db1", "key-123", out var retrieved).Should().BeTrue();
        retrieved.Should().NotBeNull();
        retrieved.StatusCode.Should().Be(201);
        retrieved.ETag.Should().Be("\"1\"");
    }

    [Fact]
    public void Instances_DoNotShareState_Spec020_C2()
    {
        var store1 = new IdempotencyStore();
        var store2 = new IdempotencyStore();

        var outcome = new IdempotentOutcome
        {
            StatusCode = 200,
            Body = Encoding.UTF8.GetBytes("{\"result\":\"ok\"}")
        };

        store1.Store("alice", "db1", "shared-key", outcome);

        store1.TryGet("alice", "db1", "shared-key", out _).Should().BeTrue();
        store2.TryGet("alice", "db1", "shared-key", out _).Should().BeFalse();
    }

    [Fact]
    public void DifferentPrincipalsOrDatabases_DoNotCollide_Spec020_C1()
    {
        var store = new IdempotencyStore();
        var outcome1 = new IdempotentOutcome { StatusCode = 200, Body = Encoding.UTF8.GetBytes("1") };
        var outcome2 = new IdempotentOutcome { StatusCode = 201, Body = Encoding.UTF8.GetBytes("2") };

        store.Store("alice", "db1", "key1", outcome1);
        store.Store("bob", "db1", "key1", outcome2);

        store.TryGet("alice", "db1", "key1", out var r1).Should().BeTrue();
        r1.StatusCode.Should().Be(200);

        store.TryGet("bob", "db1", "key1", out var r2).Should().BeTrue();
        r2.StatusCode.Should().Be(201);

        store.TryGet("alice", "db2", "key1", out _).Should().BeFalse();
    }

    [Fact]
    public void BoundedLRU_EvictsOldestEntries_WithoutTotalCacheWipe_Spec020_C1()
    {
        // Max capacity = 10 entries
        var store = new IdempotencyStore(maxEntries: 10);

        for (int i = 0; i < 10; i++)
        {
            store.Store("alice", "db1", $"key-{i}", new IdempotentOutcome { StatusCode = 200 });
            Thread.Sleep(2);
        }

        store.Count.Should().Be(10);

        // Access key-0 and key-1 to make them recently used
        store.TryGet("alice", "db1", "key-0", out _);
        store.TryGet("alice", "db1", "key-1", out _);

        // Add 11th entry which triggers bounded LRU cull
        store.Store("alice", "db1", "key-10", new IdempotentOutcome { StatusCode = 200 });

        // Total count should not be 0 or 1 (it did NOT do Cache.Clear())
        store.Count.Should().BeGreaterThan(5);

        // key-10 must exist
        store.TryGet("alice", "db1", "key-10", out _).Should().BeTrue();

        // Recently accessed key-0 and key-1 should still exist
        store.TryGet("alice", "db1", "key-0", out _).Should().BeTrue();
        store.TryGet("alice", "db1", "key-1", out _).Should().BeTrue();
    }
}

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client.Mapping;
using Xunit;

namespace Stow.Client.Tests.Conventions;

/// <summary>
/// Spec 010 R2: only <c>Id</c> or <c>[StowId]</c> is the id, a Guid or a string holding a UUIDv7, always stored as
/// <c>id</c>; a type may have none. Before 010 the probe showed N2: an <c>OrderId</c> property was taken as the id,
/// stored as <c>orderId</c>, and the server made a different id, so <c>GetAsync(OrderId)</c> found nothing.
/// </summary>
[Collection(ConventionsCollection.Name)]
public sealed class IdMappingTests(ConventionsFixture fixture)
{
    public sealed class GuidDoc { public Guid Id { get; set; } public string Name { get; set; } = ""; }
    public sealed class StringDoc { public string? Id { get; set; } public string Name { get; set; } = ""; }
    public sealed class KeyedDoc { [StowId] public Guid Key { get; set; } public string Name { get; set; } = ""; }
    public sealed class Order { public Guid OrderId { get; set; } public decimal Total { get; set; } }
    public sealed class LongIdDoc { public long Id { get; set; } }
    public sealed class TwoIds { [StowId] public Guid A { get; set; } [StowId] public Guid B { get; set; } }
    public sealed class NamedId { [StowId, StowField("key")] public Guid Key { get; set; } }
    public sealed class Shadow { public Guid Id { get; set; } [StowField("ID")] public string Other { get; set; } = ""; }

    [Fact]
    public async Task An_empty_Guid_id_is_filled_with_a_UUIDv7_and_stored_as_id()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var doc = new GuidDoc { Name = "a" };
        var receipt = (await client.GetDatabase(ConventionsFixture.Database).Box<GuidDoc>(box).InsertAsync(doc)).ValueOrThrow();

        StowId.IsUuidV7(doc.Id).Should().BeTrue();
        receipt.Id.AsGuid().Should().Be(doc.Id);
        (await fixture.Stored(box, receipt.Id)).GetProperty("id").GetString().Should().Be(doc.Id.ToString("N"));
    }

    [Fact]
    public async Task A_string_id_is_canonicalised_and_written_back()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var guid = Guid.CreateVersion7();
        var doc = new StringDoc { Id = guid.ToString("B").ToUpperInvariant(), Name = "s" };
        (await client.GetDatabase(ConventionsFixture.Database).Box<StringDoc>(box).InsertAsync(doc)).ValueOrThrow();

        doc.Id.Should().Be(guid.ToString("N"), "the object holds what is stored");
        (await fixture.Stored(box, StowId.From(guid))).GetProperty("id").GetString().Should().Be(guid.ToString("N"));
        (await client.GetDatabase(ConventionsFixture.Database).Box<StringDoc>(box).GetAsync(guid)).ValueOrThrow().Id.Should().Be(guid.ToString("N"));
    }

    [Fact]
    public async Task A_supplied_id_that_is_not_a_UUIDv7_is_refused_before_sending()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var act = () => client.GetDatabase(ConventionsFixture.Database).Box<GuidDoc>(box).InsertAsync(new GuidDoc { Id = Guid.NewGuid(), Name = "v4" });

        await act.Should().ThrowAsync<StowMappingException>().WithMessage("*GuidDoc.Id*not a UUIDv7*Guid.CreateVersion7()*");
        (await fixture.All(box)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_StowId_property_is_stored_as_id_whatever_its_name()
    {
        await using var client = fixture.Client(o => o.Conventions.Naming = NamingConventions.AsDeclared);
        var box = await fixture.Box();
        var doc = new KeyedDoc { Name = "k" };
        (await client.GetDatabase(ConventionsFixture.Database).Box<KeyedDoc>(box).InsertAsync(doc)).ValueOrThrow();

        var stored = await fixture.Stored(box, doc.Key);
        stored.GetProperty("id").GetString().Should().Be(doc.Key.ToString("N"));
        stored.TryGetProperty("Key", out _).Should().BeFalse();
        (await client.GetDatabase(ConventionsFixture.Database).Box<KeyedDoc>(box).GetAsync(doc.Key)).ValueOrThrow().Key.Should().Be(doc.Key);
    }

    [Fact]
    public async Task A_type_without_an_id_property_keeps_its_fields_and_gets_the_server_id()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box(("orderId", "string"));
        var orders = client.GetDatabase(ConventionsFixture.Database).Box<Order>(box);
        var order = new Order { OrderId = Guid.CreateVersion7(), Total = 5 };

        var receipt = (await orders.InsertAsync(order)).ValueOrThrow();
        receipt.Id.Should().NotBe(StowId.From(order.OrderId), "OrderId is an ordinary field, not the id");

        var stored = await fixture.Stored(box, receipt.Id);
        stored.GetProperty("id").GetString().Should().Be(receipt.Id.ToString());
        stored.GetProperty("orderId").GetString().Should().Be(order.OrderId.ToString("N"));

        (await orders.GetAsync(receipt.Id)).ValueOrThrow().OrderId.Should().Be(order.OrderId);
        order.Total = 7;
        (await orders.SaveAsync(receipt.Id, order)).ValueOrThrow();
        (await fixture.Stored(box, receipt.Id)).GetProperty("total").GetDecimal().Should().Be(7);

        var page = await orders.Query().Where(o => o.OrderId == order.OrderId).ToPageAsync();
        page.Entries.Single().Id.Should().Be(receipt.Id);

        var save = () => orders.SaveAsync(order);
        await save.Should().ThrowAsync<StowMappingException>().WithMessage("*no id property*SaveAsync(id, document)*");
    }

    [Fact]
    public async Task Unmappable_types_are_refused_when_first_used()
    {
        await using var client = fixture.Client(o => o.Conventions.Naming = NamingConventions.AsDeclared);
        var box = await fixture.Box();

        ((Action)(() => client.GetDatabase(ConventionsFixture.Database).Box<LongIdDoc>(box))).Should().Throw<StowMappingException>().WithMessage("*LongIdDoc.Id*Int64*Guid or a string*");
        ((Action)(() => client.GetDatabase(ConventionsFixture.Database).Box<TwoIds>(box))).Should().Throw<StowMappingException>().WithMessage("*A and B*one id property*");
        ((Action)(() => client.GetDatabase(ConventionsFixture.Database).Box<NamedId>(box))).Should().Throw<StowMappingException>().WithMessage("*[StowField]*always stored as 'id'*");
        ((Action)(() => client.GetDatabase(ConventionsFixture.Database).Box<Shadow>(box))).Should().Throw<StowMappingException>().WithMessage("*Shadow.Other*'ID'*");
    }

    [Fact]
    public void StowId_accepts_only_UUIDv7()
    {
        var v7 = Guid.CreateVersion7();
        StowId.Parse(v7.ToString("D")).ToString().Should().Be(v7.ToString("N"));
        StowId.TryParse(Guid.NewGuid().ToString(), out _).Should().BeFalse("a version-4 UUID is not a StowDB id");
        StowId.TryParse("42", out _).Should().BeFalse();
        ((Action)(() => StowId.From(Guid.NewGuid()))).Should().Throw<ArgumentException>().WithMessage("*not a UUIDv7*");
    }

    [Fact]
    public void Metadata_finds_no_id_by_guessing()
    {
        ModelMetadataCache<Order>.Metadata.IdAccessor.HasIdProperty.Should().BeFalse("only Id or [StowId] is the id");
        ModelMetadataCache<KeyedDoc>.Metadata.IdAccessor.PropertyName.Should().Be("Key");
    }
}

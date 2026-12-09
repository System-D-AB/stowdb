using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client.Mapping;
using Stow.Client.Serialization;
using Stow.Client.Tests.Conventions;
using Xunit;

namespace Stow.Client.Tests.Declarations;

/// <summary>Spec 013 R1.5, R2, R11.2: an index field's path, declared type and name come from the member.</summary>
[Collection(ConventionsCollection.Name)]
public sealed class DerivationTests(ConventionsFixture fixture)
{
    public enum Color { Red, Blue }

    public sealed class Address
    {
        public string City { get; set; } = "";
    }

    [Box("every_type")]
    public sealed class EveryType
    {
        public Guid Id { get; set; }
        [Indexed] public string Text { get; set; } = "";
        [Indexed] public char Letter { get; set; }
        [Indexed] public byte Small { get; set; }
        [Indexed] public int Count { get; set; }
        [Indexed] public long Big { get; set; }
        [Indexed] public uint Unsigned { get; set; }
        [Indexed] public float Ratio { get; set; }
        [Indexed] public double Measure { get; set; }
        [Indexed] public decimal Money { get; set; }
        [Indexed] public bool Flag { get; set; }
        [Indexed] public DateTime At { get; set; }
        [Indexed] public DateTimeOffset When { get; set; }
        [Indexed] public Guid Ref { get; set; }
        [Indexed] public Color Shade { get; set; }
        [Indexed] public int? Maybe { get; set; }
        [Indexed] public List<string> Tags { get; set; } = [];
        [Indexed] public int[] Scores { get; set; } = [];
        [Indexed] public IEnumerable<Guid> Links { get; set; } = [];
        public Address Home { get; set; } = new();
    }

    private static readonly Dictionary<string, (string Type, bool IsArray)> Expected = new()
    {
        ["text"] = ("string", false), ["letter"] = ("string", false), ["small"] = ("number", false),
        ["count"] = ("number", false), ["big"] = ("number", false), ["unsigned"] = ("number", false),
        ["ratio"] = ("number", false), ["measure"] = ("number", false), ["money"] = ("number", false),
        ["flag"] = ("boolean", false), ["at"] = ("timestamp", false), ["when"] = ("timestamp", false),
        ["ref"] = ("guid", false), ["shade"] = ("string", false), ["maybe"] = ("number", false),
        ["tags"] = ("string", true), ["scores"] = ("number", true), ["links"] = ("guid", true),
    };

    [Fact]
    public async Task Every_row_of_the_table_is_the_declared_type_the_server_publishes()
    {
        await using var client = fixture.Client();
        var name = "deriv" + Guid.NewGuid().ToString("N")[..10];
        (await client.Admin.CreateDatabaseAsync(name)).ValueOrThrow();
        var db = client.GetDatabase(name);

        var report = await db.DeclareAsync([typeof(EveryType)]);
        report.InAgreement.Should().BeTrue(report.ToString());

        var published = (await db.Box<EveryType>().ListIndexesAsync()).ValueOrThrow()
            .ToDictionary(i => i.FieldDetails.Single().Path, i => (i.FieldDetails.Single().DeclaredType, i.FieldDetails.Single().IsArray));
        published.Should().BeEquivalentTo(Expected);
        (await db.DeclareAsync([typeof(EveryType)])).Items.Should().OnlyContain(i => i.Outcome == DeclarationOutcome.Present);
    }

    [Fact]
    public void An_enum_written_as_its_number_is_a_number()
    {
        var serializer = new StowSerializer(new StowClientOptions { Conventions = new StowConventions { Enums = EnumConventions.Number } });
        DeclaredTypes.Of(typeof(Color), serializer, "x").Should().Be(("number", false));
        DeclaredTypes.Of(typeof(Color), new StowSerializer(new StowClientOptions()), "x").Should().Be(("string", false));
    }

    [Box("bad")] public sealed class Dict { public Guid Id { get; set; } [Indexed] public Dictionary<string, int> Map { get; set; } = []; }
    [Box("bad")] public sealed class Obj { public Guid Id { get; set; } [Indexed] public Address Home { get; set; } = new(); }
    [Box("bad")] public sealed class Nested { public Guid Id { get; set; } [Indexed] public int[][] Grid { get; set; } = []; }
    [Box("bad")] public sealed class Anything { public Guid Id { get; set; } [Indexed] public object Value { get; set; } = 1; }
    [Box("bad")] public sealed class UniqueKind { public Guid Id { get; set; } [Indexed(Kind = IndexKind.Unique)] public string A { get; set; } = ""; }
    [Box("bad")] public sealed class FoldedNumber { public Guid Id { get; set; } [Indexed(IgnoreCase = true)] public int A { get; set; } }
    [Box("bad")][Index("ix_x", "A", "Nope")] public sealed class UnknownMember { public Guid Id { get; set; } public string A { get; set; } = ""; }
    [Box("bad")][Index("ix_a", "A", "B")] public sealed class SameNameTwice { public Guid Id { get; set; } [Indexed(Name = "ix_a")] public string A { get; set; } = ""; public string B { get; set; } = ""; }
    [Box("bad")][Index("ix_one", "A")] public sealed class OneMemberIndex { public Guid Id { get; set; } public string A { get; set; } = ""; }
    public sealed class NoBox { public Guid Id { get; set; } }

    [Theory]
    [InlineData(typeof(Dict), "Dictionary")]
    [InlineData(typeof(Obj), "Address")]
    [InlineData(typeof(Nested), "array of arrays")]
    [InlineData(typeof(Anything), "Object")]
    [InlineData(typeof(UniqueKind), "Unique = true")]
    [InlineData(typeof(FoldedNumber), "IgnoreCase")]
    [InlineData(typeof(UnknownMember), "Nope")]
    [InlineData(typeof(SameNameTwice), "ix_a")]
    [InlineData(typeof(OneMemberIndex), "one member")]
    [InlineData(typeof(NoBox), "[Box]")]
    public void A_member_no_index_can_hold_is_refused_by_name(Type type, string named)
    {
        var act = () => ModelDeclarations.For(type, new StowSerializer(new StowClientOptions()));
        act.Should().Throw<StowMappingException>().WithMessage($"*{named}*");
    }

    public sealed class Place
    {
        [Indexed] public string City { get; set; } = "";
    }

    [Box("paths")]
    public sealed class Paths
    {
        public Guid Id { get; set; }
        public Place ShipTo { get; set; } = new();
        public Place BillTo { get; set; } = new();
        public List<DeclLine> Lines { get; set; } = [];
        [Indexed, StowField("cust_id")] public string Customer { get; set; } = "";
    }

    [Fact]
    public void Paths_and_names_come_from_the_wire_and_an_embedded_class_gives_an_index_per_path()
    {
        var box = ModelDeclarations.For(typeof(Paths), new StowSerializer(new StowClientOptions()));

        box.Box.Should().Be("paths");
        box.Indexes.Select(i => (i.Name, i.Fields.Single().Path, i.Fields.Single().IsArray)).Should().BeEquivalentTo(
            [("ix_shipTo_city", "shipTo.city", false), ("ix_billTo_city", "billTo.city", false), ("ix_lines_sku", "lines[].sku", true),
             ("ix_cust_id", "cust_id", false)]);
        IndexNames.For("lines[].sku").Should().Be("ix_lines_sku");
        IndexNames.For("shipTo.city").Should().Be("ix_shipTo_city");
        IndexNames.For("customerId").Should().Be("ix_customerId");
    }

    public sealed class Node
    {
        [Indexed] public string Label { get; set; } = "";
        public Node? Parent { get; set; }
        public List<Node> Children { get; set; } = [];
    }

    [Box("trees")]
    public sealed class Tree
    {
        public Guid Id { get; set; }
        public Node Root { get; set; } = new();
    }

    [Fact]
    public void A_class_that_contains_itself_is_walked_once()
    {
        var box = ModelDeclarations.For(typeof(Tree), new StowSerializer(new StowClientOptions()));
        box.Indexes.Select(i => i.Fields.Single().Path).Should().Equal("root.label");
    }

    [Box("named_twice")]
    public sealed class NamedTwice
    {
        public Guid Id { get; set; }
        public Tagged A { get; set; } = new();
        public Tagged B { get; set; } = new();
    }

    public sealed class Tagged
    {
        [Indexed(Name = "ix_tag")] public string Tag { get; set; } = "";
    }

    [Fact]
    public void An_explicit_name_inside_a_class_embedded_twice_is_refused_by_name()
    {
        var act = () => ModelDeclarations.For(typeof(NamedTwice), new StowSerializer(new StowClientOptions()));
        act.Should().Throw<StowMappingException>().WithMessage("*ix_tag*");
    }
}

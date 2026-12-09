using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Stow.Client.Query;
using Xunit;

namespace Stow.Client.Tests.Query;

public class ExpressionVisitorTests
{
    public enum Role { Reader, Admin }

    public class Address
    {
        public string City { get; set; } = string.Empty;
    }

    public class Order
    {
        public Guid Id { get; set; }
        public string Status { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public string Sku { get; set; } = string.Empty;
        public string[] Tags { get; set; } = [];
        public DateTime CreatedAt { get; set; }
        public bool IsActive { get; set; }
        public Role Role { get; set; }
        public Address Address { get; set; } = new();

        [JsonPropertyName("cust_id")]
        public string CustomerId { get; set; } = string.Empty;

        [StowField("ref_no")]
        [JsonPropertyName("reference")]
        public string Reference { get; set; } = string.Empty;

        [StowIgnore]
        public string Scratch { get; set; } = string.Empty;
    }

    /// <summary>A value as the client sends it: its JSON text.</summary>
    private static string Wire(object? value) => ((JsonElement)value!).GetRawText();

    [Fact]
    public void Equality_TranslatesToEq()
    {
        var json = StowExpressionVisitor.Translate<Order>(o => o.Status == "open");

        json["field"].Should().Be("status");
        json["operator"].Should().Be("eq");
        Wire(json["value"]).Should().Be("\"open\"");
    }

    [Fact]
    public void Comparison_TranslatesToRange()
    {
        var json = StowExpressionVisitor.Translate<Order>(o => o.Price >= 50m);

        json["field"].Should().Be("price");
        json["operator"].Should().Be("range");
        Wire(json["gte"]).Should().Be("50");
    }

    [Fact]
    public void RangeOnSameField_CombinesBounds()
    {
        var json = StowExpressionVisitor.Translate<Order>(o => o.Price >= 50m && o.Price < 100m);

        json["field"].Should().Be("price");
        json["operator"].Should().Be("range");
        Wire(json["gte"]).Should().Be("50");
        Wire(json["lt"]).Should().Be("100");
    }

    [Fact]
    public void StartsWith_TranslatesToPrefix()
    {
        var json = StowExpressionVisitor.Translate<Order>(o => o.Sku.StartsWith("TSH-"));

        json["field"].Should().Be("sku");
        json["operator"].Should().Be("prefix");
        Wire(json["value"]).Should().Be("\"TSH-\"");
    }

    [Fact]
    public void ListContainsProperty_TranslatesToIn()
    {
        var allowedStatuses = new List<string> { "open", "pending" };
        var json = StowExpressionVisitor.Translate<Order>(o => allowedStatuses.Contains(o.Status));

        json["field"].Should().Be("status");
        json["operator"].Should().Be("in");
        ((IEnumerable<object?>)json["value"]!).Select(Wire).Should().Equal("\"open\"", "\"pending\"");
    }

    [Fact]
    public void ArrayContainsProperty_TranslatesToIn()
    {
        // C# 14 binds this to MemoryExtensions.Contains over a span (spec 018, finding 1).
        string[] allowedStatuses = ["open", "pending"];
        var json = StowExpressionVisitor.Translate<Order>(o => allowedStatuses.Contains(o.Status));

        json["field"].Should().Be("status");
        json["operator"].Should().Be("in");
        ((IEnumerable<object?>)json["value"]!).Select(Wire).Should().Equal("\"open\"", "\"pending\"");
    }

    [Fact]
    public void MultikeyPropertyContains_TranslatesToContains()
    {
        var json = StowExpressionVisitor.Translate<Order>(o => o.Tags.Contains("urgent"));

        json["field"].Should().Be("tags");
        json["operator"].Should().Be("contains");
        Wire(json["value"]).Should().Be("\"urgent\"");
    }

    [Fact]
    public void OrCondition_TranslatesToAny()
    {
        var json = StowExpressionVisitor.Translate<Order>(o => o.Status == "open" || o.Status == "pending");

        json.Should().ContainKey("any");
        var any = json["any"] as List<Dictionary<string, object?>>;
        any.Should().NotBeNull();
        any!.Count.Should().Be(2);
    }

    [Fact]
    public void UnboundedNegation_ThrowsNotSupportedException()
    {
        var act = () => StowExpressionVisitor.Translate<Order>(o => !o.IsActive);
        act.Should().Throw<NotSupportedException>()
            .WithMessage("*closed query surface (C1)*");
    }

    [Fact]
    public void NestedBoolean_TranslatesToNestedAllAny()
    {
        var json = StowExpressionVisitor.Translate<Order>(o => (o.Status == "open" || o.Status == "pending") && o.Sku == "ABC");

        json.Should().ContainKey("all");
        var all = json["all"] as List<Dictionary<string, object?>>;
        all.Should().NotBeNull();
        all!.Count.Should().Be(2);

        var first = all[0];
        first.Should().ContainKey("any");
        var any = first["any"] as List<Dictionary<string, object?>>;
        any.Should().NotBeNull();
        any!.Count.Should().Be(2);

        var second = all[1];
        second["field"].Should().Be("sku");
        second["operator"].Should().Be("eq");
        Wire(second["value"]).Should().Be("\"ABC\"");
    }

    // ---- spec 010: names and values come from the document serializer ----

    [Fact]
    public void NestedMember_IsTheWholePath()
    {
        StowExpressionVisitor.Translate<Order>(o => o.Address.City == "Oslo")["field"].Should().Be("address.city");
    }

    [Fact]
    public void JsonPropertyName_NamesTheField()
    {
        StowExpressionVisitor.Translate<Order>(o => o.CustomerId == "c-1")["field"].Should().Be("cust_id");
    }

    [Fact]
    public void StowField_WinsOverJsonPropertyName()
    {
        StowExpressionVisitor.Translate<Order>(o => o.Reference == "r")["field"].Should().Be("ref_no");
    }

    [Fact]
    public void IgnoredMember_IsRefused()
    {
        var act = () => StowExpressionVisitor.Translate<Order>(o => o.Scratch == "x");
        act.Should().Throw<NotSupportedException>().WithMessage("*Scratch*not stored*");
    }

    [Fact]
    public void Enum_IsSentAsItsDeclaredName_ByDefault()
    {
        Wire(StowExpressionVisitor.Translate<Order>(o => o.Role == Role.Admin)["value"]).Should().Be("\"Admin\"");
    }

    [Fact]
    public void Enum_IsSentAsItsNumber_UnderTheNumberConvention()
    {
        var options = new StowClientOptions { Conventions = { Enums = EnumConventions.Number } };
        Wire(StowExpressionVisitor.Translate<Order>(o => o.Role == Role.Admin, options)["value"]).Should().Be("1");
    }

    [Fact]
    public void AsDeclaredNaming_KeepsTheCSharpName()
    {
        var options = new StowClientOptions { Conventions = { Naming = NamingConventions.AsDeclared } };
        StowExpressionVisitor.Translate<Order>(o => o.Status == "open", options)["field"].Should().Be("Status");
        StowExpressionVisitor.Translate<Order>(o => o.Address.City == "x", options)["field"].Should().Be("Address.City");
    }

    [Fact]
    public void TheId_IsAlwaysId()
    {
        var options = new StowClientOptions { Conventions = { Naming = NamingConventions.AsDeclared } };
        StowExpressionVisitor.Translate<Order>(o => o.Id == Guid.Empty, options)["field"].Should().Be("id");
    }
}

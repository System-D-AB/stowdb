using Stow.Client;

namespace Stow.Examples;

// The shop of examples/data/shop.json, as an application writes it: plain classes, [Box] for the box, [Indexed] on
// what is queried. The attributes declare the same indexes the file lists; a test holds the two equal.

[Box("products")]
public sealed class Product
{
    public Guid Id { get; set; }
    [Indexed(Unique = true)] public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    [Indexed] public string Category { get; set; } = "";
    [Indexed(Kind = IndexKind.Range)] public decimal Price { get; set; }
    [Indexed] public List<string> Tags { get; set; } = [];
    public int Stock { get; set; }
}

[Box("customers")]
public sealed class Customer
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    [Indexed(Unique = true, IgnoreCase = true)] public string Email { get; set; } = "";
    [Indexed] public string Tier { get; set; } = "";
    [Indexed] public string? Phone { get; set; }
    public Address Home { get; set; } = new();
    [Indexed(Kind = IndexKind.Range)] public DateTime JoinedAt { get; set; }
}

public sealed class Address
{
    [Indexed] public string City { get; set; } = "";
}

[Box("orders")]
[Index("ix_status_newest", nameof(Status), nameof(PlacedAt), Direction = IndexDirection.Descending)]
public sealed class Order
{
    public Guid Id { get; set; }
    [Indexed] public Guid CustomerId { get; set; }
    [Indexed] public string Status { get; set; } = "";
    [Indexed(Kind = IndexKind.Range)] public decimal Total { get; set; }
    public DateTime PlacedAt { get; set; }
    public List<OrderLine> Lines { get; set; } = [];
}

public sealed class OrderLine
{
    [Indexed] public string Sku { get; set; } = "";
    public int Quantity { get; set; }
}

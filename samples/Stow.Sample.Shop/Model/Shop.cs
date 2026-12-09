using Stow.Client;

namespace Stow.Sample.Shop.Model;

// The shop's documents, written as an application would write them: plain C#, the client's conventions for names
// (camelCase on the wire), enums by name, instants in UTC. The attributes are the one definition of the stow_boxes and
// indexes; setup declares them with DeclareAsync (spec 013).

public enum CustomerTier { Basic, Silver, Gold }

public enum OrderStatus { Placed, Paid, Shipped, Delivered, Cancelled }

/// <summary>Embedded in customers (as Home) and orders (as ShipTo): one [Indexed], two indexes, one per path.</summary>
public sealed class Address
{
    public string Street { get; set; } = "";

    [Indexed] public string City { get; set; } = "";

    public string Country { get; set; } = "";
}

[Box("customers")]
public sealed class Customer
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    /// <summary>One customer per email, whatever its case.</summary>
    [Indexed(Unique = true, IgnoreCase = true)] public string Email { get; set; } = "";

    [Indexed] public CustomerTier Tier { get; set; }

    /// <summary>Present as null when unknown: null is a value, not an absent field (V24).</summary>
    public string? Phone { get; set; }

    public Address Home { get; set; } = new();

    public DateTime CreatedAt { get; set; }
}

[Box("products")]
public sealed class Product
{
    public Guid Id { get; set; }

    [Indexed(Unique = true)] public string Sku { get; set; } = "";

    public string Title { get; set; } = "";

    [Indexed] public string Category { get; set; } = "";

    [Indexed(Kind = IndexKind.Range)] public decimal Price { get; set; }

    /// <summary>An array of strings: queried with Contains.</summary>
    [Indexed] public List<string> Tags { get; set; } = [];

    public int Stock { get; set; }
}

/// <summary>A line of an order, embedded as the array Lines: [Indexed] here declares lines[].sku on orders.</summary>
public sealed class OrderLine
{
    [Indexed] public string Sku { get; set; } = "";

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

/// <summary>A status's newest orders first needs one index over both fields, descending (V32, V33.1).</summary>
[Box("orders")]
[Index("ix_status_newest", nameof(Status), nameof(PlacedAt), Direction = IndexDirection.Descending)]
public sealed class Order
{
    public Guid Id { get; set; }

    /// <summary>A reference by id to a customer.</summary>
    [Indexed] public Guid CustomerId { get; set; }

    public OrderStatus Status { get; set; }

    [Indexed(Kind = IndexKind.Range)] public DateTime PlacedAt { get; set; }

    /// <summary>Null until the order is delivered.</summary>
    public DateTime? DeliveredAt { get; set; }

    public Address ShipTo { get; set; } = new();

    public List<OrderLine> Lines { get; set; } = [];

    public decimal Total { get; set; }
}

[Box("reviews")]
public sealed class Review
{
    public Guid Id { get; set; }

    [Indexed] public Guid ProductId { get; set; }

    public Guid CustomerId { get; set; }

    [Indexed(Kind = IndexKind.Range)] public int Rating { get; set; }

    public string Title { get; set; } = "";

    public string Body { get; set; } = "";

    public DateTime CreatedAt { get; set; }
}

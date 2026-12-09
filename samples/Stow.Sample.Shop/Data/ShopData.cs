using Stow.Sample.Shop.Model;

namespace Stow.Sample.Shop.Data;

public sealed record ShopSize(string Name, int Customers, int Products, int Orders, int Reviews)
{
    public static readonly ShopSize Small = new("small", 50, 40, 200, 150);
    public static readonly ShopSize Medium = new("medium", 1_000, 500, 5_000, 4_000);
    public static readonly ShopSize Large = new("large", 20_000, 5_000, 100_000, 80_000);

    public static ShopSize? Named(string name) =>
        new[] { Small, Medium, Large }.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The shop's documents for a seed and a size (spec 012 R3.3): the same seed gives the same documents and the same ids,
/// so the tour can ask the server a question and ask this data the same one, and compare.
/// </summary>
public sealed class ShopData
{
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly string[] First = ["Ada", "Grace", "Alan", "Edsger", "Barbara", "Donald", "Frances", "Ken", "Radia", "Tim"];
    private static readonly string[] Last = ["Lovelace", "Hopper", "Turing", "Dijkstra", "Liskov", "Knuth", "Allen", "Thompson", "Perlman", "Berners-Lee"];
    private static readonly (string City, string Country)[] Cities =
        [("Lahore", "PK"), ("Berlin", "DE"), ("Toronto", "CA"), ("Lisbon", "PT"), ("Osaka", "JP"), ("Nairobi", "KE"), ("Austin", "US")];
    private static readonly string[] Categories = ["outdoor", "kitchen", "books", "garden", "office"];
    private static readonly string[] Tags = ["outdoor", "gift", "sale", "eco", "new", "bestseller"];

    public IReadOnlyList<Customer> Customers { get; }
    public IReadOnlyList<Product> Products { get; }
    public IReadOnlyList<Order> Orders { get; }
    public IReadOnlyList<Review> Reviews { get; }

    public ShopData(ShopSize size, int seed)
    {
        var random = new Random(seed);
        var ids = new SeededIds(random, Epoch);

        Customers = Enumerable.Range(0, size.Customers).Select(i =>
        {
            var (city, country) = Cities[random.Next(Cities.Length)];
            var first = First[random.Next(First.Length)];
            var last = Last[random.Next(Last.Length)];
            return new Customer
            {
                Id = ids.Next(),
                Name = $"{first} {last}",
                Email = $"{first}.{last}{i}@example.com".ToLowerInvariant(),
                Tier = (CustomerTier)random.Next(3),
                Phone = random.Next(4) == 0 ? null : $"+1-555-{random.Next(1000, 9999)}",
                Home = new Address { Street = $"{random.Next(1, 200)} Main St", City = city, Country = country },
                CreatedAt = Epoch.AddMinutes(i),
            };
        }).ToList();

        Products = Enumerable.Range(0, size.Products).Select(i => new Product
        {
            Id = ids.Next(),
            Sku = $"SKU-{i:D5}",
            Title = $"Product {i}",
            Category = Categories[random.Next(Categories.Length)],
            Price = Math.Round(1m + (decimal)random.NextDouble() * 199m, 2),
            Tags = Tags.Where(_ => random.Next(3) == 0).ToList(),
            Stock = random.Next(0, 500),
        }).ToList();

        Orders = Enumerable.Range(0, size.Orders).Select(i =>
        {
            var status = (OrderStatus)random.Next(5);
            var placed = Epoch.AddDays(30).AddMinutes(i * 7);   // distinct, increasing: "newest first" has one answer
            var lines = Enumerable.Range(0, random.Next(1, 5)).Select(_ =>
            {
                var product = Products[random.Next(Products.Count)];
                return new OrderLine { Sku = product.Sku, Quantity = random.Next(1, 4), UnitPrice = product.Price };
            }).ToList();
            var (city, country) = Cities[random.Next(Cities.Length)];
            return new Order
            {
                Id = ids.Next(),
                CustomerId = Customers[random.Next(Customers.Count)].Id,
                Status = status,
                PlacedAt = placed,
                DeliveredAt = status == OrderStatus.Delivered ? placed.AddDays(3) : null,
                ShipTo = new Address { Street = $"{random.Next(1, 200)} Market St", City = city, Country = country },
                Lines = lines,
                Total = lines.Sum(l => l.Quantity * l.UnitPrice),
            };
        }).ToList();

        Reviews = Enumerable.Range(0, size.Reviews).Select(i => new Review
        {
            Id = ids.Next(),
            ProductId = Products[random.Next(Products.Count)].Id,
            CustomerId = Customers[random.Next(Customers.Count)].Id,
            Rating = random.Next(1, 6),
            Title = $"Review {i}",
            Body = "Arrived on time and as described.",
            CreatedAt = Epoch.AddDays(60).AddMinutes(i),
        }).ToList();
    }
}

/// <summary>
/// UUIDv7 ids from a seeded clock and random source (spec 012 R3.3): valid UUIDv7s, which the server requires (V74), and
/// the same for the same seed. The version and variant bits are set as Guid.CreateVersion7 sets them.
/// </summary>
public sealed class SeededIds(Random random, DateTime start)
{
    private long _milliseconds = new DateTimeOffset(start).ToUnixTimeMilliseconds();

    public Guid Next()
    {
        Span<byte> bytes = stackalloc byte[16];
        random.NextBytes(bytes);
        var ms = _milliseconds++;
        for (var i = 5; i >= 0; i--)
        {
            bytes[i] = (byte)(ms & 0xFF);
            ms >>= 8;
        }

        bytes[6] = (byte)(0x70 | (bytes[6] & 0x0F));
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F));
        return new Guid(bytes, bigEndian: true);
    }
}

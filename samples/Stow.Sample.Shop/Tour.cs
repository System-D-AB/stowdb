using Stow.Client;
using Stow.Sample.Shop.Data;
using Stow.Sample.Shop.Model;

namespace Stow.Sample.Shop;

/// <summary>
/// The tour (spec 012 R5): numbered steps, each printing its intent, the C# it runs and the result, and each checking
/// the server's answer against the same question asked of the generated data. A step that does not get what it expects
/// stops the tour. The steps that write use documents the tour makes itself, so the seed stays as generated and the
/// tour can run again on the same database.
/// </summary>
public sealed class Tour(IStowDatabase shop, ShopData data, TextWriter output)
{
    private readonly IDocumentBox<Customer> _customers = shop.Box<Customer>();
    private readonly IDocumentBox<Product> _products = shop.Box<Product>();
    private readonly IDocumentBox<Order> _orders = shop.Box<Order>();
    private readonly IDocumentBox<Review> _reviews = shop.Box<Review>();
    private int _step;

    public async Task RunAsync()
    {
        await Step("Seed the shop with InsertManyAsync, one result per document",
            "await customers.InsertManyAsync(data.Customers)   // and products, orders, reviews", async () =>
            {
                var c = await Seed(_customers, data.Customers);
                var p = await Seed(_products, data.Products);
                var o = await Seed(_orders, data.Orders);
                var r = await Seed(_reviews, data.Reviews);
                return $"customers {c}, products {p}, orders {o}, reviews {r}";
            });

        var first = data.Customers[0];
        await Step("Read one customer by id",
            "await customers.GetAsync(first.Id)", async () =>
            {
                var read = (await _customers.GetAsync(first.Id)).ValueOrThrow();
                Expect(read.Email == first.Email && read.Phone == first.Phone, "the stored customer", read.Email);
                return $"{read.Name} <{read.Email}>, {read.Tier}, {read.Home.City}, phone {read.Phone ?? "null"}";
            });

        var shouted = first.Email.ToUpperInvariant();
        await Step("Find a customer by email, in another case (the index ignores case)",
            $"await customers.Query().Where(c => c.Email == \"{shouted}\").ToListAsync()", async () =>
            {
                var found = await _customers.Query().Where(c => c.Email == shouted).ToListAsync();
                Expect(found.Count == 1 && found[0].Id == first.Id, first.Id.ToString(), string.Join(",", found.Select(f => f.Id)));
                return $"found {found[0].Name}";
            });

        await Step("Products in a category under a price (equality and range)",
            "await products.Query().Where(p => p.Category == \"outdoor\" && p.Price < 50m).ToListAsync()", async () =>
            {
                var found = await _products.Query().Where(p => p.Category == "outdoor" && p.Price < 50m).ToListAsync();
                var expected = data.Products.Where(p => p.Category == "outdoor" && p.Price < 50m).Select(p => p.Id).ToHashSet();
                ExpectSet(expected, found.Select(p => p.Id));
                return $"{found.Count} products";
            });

        await Step("Products tagged \"eco\" (Contains on an array)",
            "await products.Query().Where(p => p.Tags.Contains(\"eco\")).ToListAsync()", async () =>
            {
                var found = await _products.Query().Where(p => p.Tags.Contains("eco")).ToListAsync();
                ExpectSet(data.Products.Where(p => p.Tags.Contains("eco")).Select(p => p.Id).ToHashSet(), found.Select(p => p.Id));
                return $"{found.Count} products";
            });

        var newestPaid = data.Orders.Where(o => o.Status == OrderStatus.Paid).OrderByDescending(o => o.PlacedAt).Take(20).Select(o => o.Id).ToList();
        await Step("A status's newest orders, a page at a time (the compound index, descending)",
            "var page = await orders.Query().Where(o => o.Status == OrderStatus.Paid).OrderByDescending(o => o.PlacedAt).Take(10).ToPageAsync();\n" +
            "    var next = await orders.Query()….After(page.ContinuationToken).ToPageAsync();", async () =>
            {
                var query = () => _orders.Query().Where(o => o.Status == OrderStatus.Paid).OrderByDescending(o => o.PlacedAt).Take(10);
                var first = await query().ToPageAsync();
                var second = first.ContinuationToken is null ? null : await query().After(first.ContinuationToken).ToPageAsync();
                var got = first.Items.Concat(second?.Items ?? []).Select(o => o.Id).ToList();
                Expect(got.SequenceEqual(newestPaid), "the 20 newest paid orders, newest first", $"{got.Count} orders");
                return $"page 1: {first.Items.Count}, page 2: {second?.Items.Count ?? 0}; newest placed {first.Items.FirstOrDefault()?.PlacedAt:u}";
            });

        var busiest = data.Orders.GroupBy(o => o.CustomerId).OrderByDescending(g => g.Count()).First();
        await Step("Count a customer's orders; the count says whether it is exact",
            "await orders.Query().Where(o => o.CustomerId == customerId).CountAsync()", async () =>
            {
                var count = await _orders.Query().Where(o => o.CustomerId == busiest.Key).CountAsync();
                Expect(count.IsExact && count.Count == busiest.Count(), $"{busiest.Count()} (exact)", count.ToString());
                return $"{count} ({(count.IsExact ? "exact" : "a lower bound")})";
            });

        await Step("Explain the newest-orders query before running it",
            "await orders.Query().Where(o => o.Status == OrderStatus.Paid).OrderByDescending(o => o.PlacedAt).ExplainAsync()", async () =>
            {
                var plan = await _orders.Query().Where(o => o.Status == OrderStatus.Paid).OrderByDescending(o => o.PlacedAt).ExplainAsync();
                Expect(plan.Index == "ix_status_newest", "ix_status_newest", plan.Index ?? "none");
                return $"index {plan.Index}, strategy {plan.Strategy}, covered {plan.Covered}";
            });

        await Step("Orders by status, and the price range, from the indexes alone",
            "await orders.Query().GroupByAsync(o => o.Status);  await products.Query().MinAsync(p => p.Price)", async () =>
            {
                var groups = await _orders.Query().GroupByAsync(o => o.Status);
                foreach (var group in groups.Where(g => g.HasKey))
                {
                    Expect(group.Count == data.Orders.Count(o => o.Status == group.Key), $"{group.Key} count", group.Count.ToString());
                }

                var min = await _products.Query().MinAsync(p => p.Price);
                var max = await _products.Query().MaxAsync(p => p.Price);
                Expect(min == data.Products.Min(p => p.Price) && max == data.Products.Max(p => p.Price), "the price range", $"{min}–{max}");
                return string.Join(", ", groups.Where(g => g.HasKey).Select(g => $"{g.Key} {g.Count}")) + $"; prices {min:0.00}–{max:0.00}";
            });

        // The writing steps use an order of the tour's own.
        var mine = new Order
        {
            CustomerId = first.Id, Status = OrderStatus.Placed, PlacedAt = DateTime.UtcNow,
            Lines = [new OrderLine { Sku = data.Products[0].Sku, Quantity = 1, UnitPrice = data.Products[0].Price }],
            Total = data.Products[0].Price, ShipTo = first.Home,
        };
        await Step("Insert an order, then patch its status",
            "await orders.InsertAsync(order);  await orders.PatchAsync(order.Id, p => p.Set(o => o.Status, OrderStatus.Paid))", async () =>
            {
                var inserted = (await _orders.InsertAsync(mine)).ValueOrThrow();
                var patched = (await _orders.PatchAsync(inserted.Id, p => p.Set(o => o.Status, OrderStatus.Paid))).ValueOrThrow();
                var read = (await _orders.GetAsync(inserted.Id)).ValueOrThrow();
                Expect(read.Status == OrderStatus.Paid && patched.Revision > inserted.Revision, "Paid, at a later revision", read.Status.ToString());
                return $"order {inserted.Id}: {inserted.Outcome} at revision {inserted.Revision}, {patched.Outcome} at {patched.Revision}";
            });

        await Step("A stale update is refused: two copies, one saved, the other's expected revision is old",
            "await orders.SaveAsync(copyB, expectedRevision: revisionBothCopiesRead)", async () =>
            {
                var read = await _orders.GetAsync(mine.Id);
                var copyA = read.ValueOrThrow();
                var copyB = (await _orders.GetAsync(mine.Id)).ValueOrThrow();
                copyA.Status = OrderStatus.Shipped;
                (await _orders.SaveAsync(copyA, expectedRevision: read.Revision)).ValueOrThrow();
                copyB.Status = OrderStatus.Cancelled;
                var stale = await _orders.SaveAsync(copyB, expectedRevision: read.Revision);
                Expect(stale.Error?.Code == "conflict", "conflict", stale.Error?.Code ?? "saved");
                return $"[{stale.Error!.Code}] {stale.Error.Message}";
            });

        await Step("A second customer with the same email, in another case, is refused",
            $"await customers.InsertAsync(new Customer {{ Email = \"{shouted}\" }})", async () =>
            {
                var twin = await _customers.InsertAsync(new Customer { Name = "Twin", Email = shouted, CreatedAt = DateTime.UtcNow });
                Expect(twin.Error?.Code == "duplicate_value", "duplicate_value", twin.Error?.Code ?? "inserted");
                return $"[{twin.Error!.Code}] {twin.Error.Message}";
            });

        await Step("Inserting an id that exists is refused; it is never overwritten",
            "await customers.InsertAsync(new Customer { Id = first.Id, … })", async () =>
            {
                var again = await _customers.InsertAsync(new Customer { Id = first.Id, Name = "Impostor", Email = "impostor@example.com" });
                Expect(again.Error?.Code == "already_exists", "already_exists", again.Error?.Code ?? "inserted");
                var still = (await _customers.GetAsync(first.Id)).ValueOrThrow();
                Expect(still.Name == first.Name, first.Name, still.Name);
                return $"[{again.Error!.Code}] {again.Error.Message}";
            });

        await Step("A query on a field no index names is refused, with the server's remedy",
            "await customers.Query().Where(c => c.Name == \"Ada Lovelace\").ToListAsync()", async () =>
            {
                try
                {
                    await _customers.Query().Where(c => c.Name == "Ada Lovelace").ToListAsync();
                }
                catch (StowDomainException refused)
                {
                    Expect(refused.Error.Code == "index_required", "index_required", refused.Error.Code);
                    var remedy = refused.Error.Remedy is { } r && !refused.Error.Message.Contains(r, StringComparison.Ordinal) ? $" Remedy: {r}" : "";
                    return $"[{refused.Error.Code}] {refused.Error.Message}{remedy}";
                }

                throw new TourException("the query was answered; it should have been refused");
            });

        await Step("Delete the tour's order, then read it back",
            "await orders.DeleteAsync(order.Id);  await orders.GetAsync(order.Id)", async () =>
            {
                var deleted = (await _orders.DeleteAsync(mine.Id)).ValueOrThrow();
                var gone = await _orders.GetAsync(mine.Id);
                Expect(gone.Error?.Code == "not_found", "not_found", gone.Error?.Code ?? "found");
                return $"{deleted.Outcome}; read back: [{gone.Error!.Code}]";
            });

        output.WriteLine();
        output.WriteLine($"All {_step} steps answered as the data says. The reviews stow_box holds {data.Reviews.Count:N0} reviews; "
            + $"browse it in the Explorer ({_reviews.BoxName}).");
    }

    private async Task Step(string intent, string code, Func<Task<string>> run)
    {
        _step++;
        output.WriteLine();
        output.WriteLine($"{_step,2}. {intent}");
        output.WriteLine($"    {code}");
        string result;
        try
        {
            result = await run();
        }
        catch (TourException e)
        {
            throw new TourException($"step {_step} ({intent}): {e.Message}");
        }

        output.WriteLine($"    → {result}");
    }

    /// <summary>Inserts, and counts the outcomes. A document already there (a second run) is fine; anything else stops the tour.</summary>
    private static async Task<string> Seed<T>(IDocumentBox<T> box, IReadOnlyList<T> documents)
    {
        var results = await box.InsertManyAsync(documents);
        var inserted = results.Count(r => r.IsSuccess);
        var present = results.Count(r => r.Error?.Code == "already_exists");
        var failed = results.FirstOrDefault(r => !r.IsSuccess && r.Error?.Code != "already_exists");
        if (failed.Error is not null)
        {
            throw new TourException($"{box.BoxName}/{failed.Id}: [{failed.Error.Code}] {failed.Error.Message}");
        }

        return present == 0 ? $"{inserted:N0} inserted" : $"{inserted:N0} inserted, {present:N0} already there";
    }

    private static void Expect(bool condition, string expected, string got)
    {
        if (!condition)
        {
            throw new TourException($"expected {expected}, got {got}");
        }
    }

    private static void ExpectSet(HashSet<Guid> expected, IEnumerable<Guid> got)
    {
        var answered = got.ToHashSet();
        if (!answered.SetEquals(expected))
        {
            throw new TourException($"expected {expected.Count} documents, got {answered.Count} ({answered.Except(expected).Count()} extra, {expected.Except(answered).Count()} missing)");
        }
    }
}

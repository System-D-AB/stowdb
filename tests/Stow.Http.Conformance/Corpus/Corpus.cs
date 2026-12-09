using System;
using System.Collections.Generic;

namespace Stow.Http.Conformance.Corpus;

/// <summary>
/// Authoritative corpus declarations across the four domain stow_boxes (R4.1, R4.2).
/// Both the seeder and the independent query oracle consume this exact definition.
/// </summary>
public static class Corpus
{
    public const string DatabaseName = "conformance_db";

    public static class Boxes
    {
        public const string Orders = "orders";
        public const string Products = "products";
        public const string Customers = "customers";
        public const string Ledger = "ledger";
    }

    /// <summary>
    /// Index declarations for each stow_box.
    /// </summary>
    public static readonly Dictionary<string, List<CorpusIndexDefinition>> IndexDefinitions = new()
    {
        [Boxes.Orders] = new()
        {
            new("IX_orders_status", new[] { new CorpusIndexField("status", "string", "asc") }),
            new("IX_orders_status_total", new[] { new CorpusIndexField("status", "string", "asc"), new CorpusIndexField("total", "number", "asc") }),
            new("IX_orders_isGift", new[] { new CorpusIndexField("isGift", "boolean", "asc") }),
            new("IX_orders_createdAt", new[] { new CorpusIndexField("createdAt", "timestamp", "asc") }),
            new("IX_orders_deliveredAt", new[] { new CorpusIndexField("deliveredAt", "timestamp", "asc") }),
            new("IX_orders_giftMessage", new[] { new CorpusIndexField("giftMessage", "string", "asc") }),
            new("IX_orders_billingZip", new[] { new CorpusIndexField("billingZip", "string", "asc") }),
            new("IX_orders_shippingZip", new[] { new CorpusIndexField("shippingZip", "string", "asc") })
        },
        [Boxes.Products] = new()
        {
            new("IX_products_tags", new[] { new CorpusIndexField("tags", "string", "asc", IsArray: true) }, IsArray: true),
            // Spec 037 F1 — tags covered by a SECOND index (single + compound), so the corpus
            // exercises an array field named twice, written with elements. This is the
            // intersection D-8 lived in: before 037 it 409'd on the first such write.
            new("IX_products_tags_sku", new[] { new CorpusIndexField("tags", "string", "asc", IsArray: true), new CorpusIndexField("sku", "string", "asc") }, IsArray: true),
            new("IX_products_price", new[] { new CorpusIndexField("price", "number", "asc") }),
            new("IX_products_stock", new[] { new CorpusIndexField("stock", "number", "asc") }),
            new("IX_products_sku", new[] { new CorpusIndexField("sku", "string", "asc") }),
            new("IX_products_description", new[] { new CorpusIndexField("description", "string", "asc") })
        },
        [Boxes.Customers] = new()
        {
            new("IX_customers_email", new[] { new CorpusIndexField("email", "string", "asc", IgnoreCase: true) }, IgnoreCase: true),
            new("IX_customers_tier", new[] { new CorpusIndexField("tier", "string", "asc") }),
            new("IX_customers_name", new[] { new CorpusIndexField("name", "string", "asc") })
        },
        [Boxes.Ledger] = new()
        {
            new("IX_ledger_amount", new[] { new CorpusIndexField("amount", "number", "asc") }),
            new("IX_ledger_postedAt", new[] { new CorpusIndexField("postedAt", "timestamp", "asc") }),
            new("IX_ledger_reference", new[] { new CorpusIndexField("reference", "string", "asc") })
        }
    };

    public static readonly IReadOnlyList<CorpusDocument> OrdersDocuments = new List<CorpusDocument>
    {
        new("order.pending.1", """{"status":"pending","total":100.50,"isGift":false,"createdAt":"2026-01-01T10:00:00Z","giftMessage":null,"billingZip":"90210","shippingZip":"90210"}"""),
        new("order.pending.2", """{"status":"pending","total":250.00,"isGift":true,"createdAt":"2026-01-02T11:00:00Z","giftMessage":"Happy Birthday!","billingZip":"10001","shippingZip":"90210"}"""),
        new("order.pending.3.absent", """{"status":"pending","total":50.00,"isGift":false,"createdAt":"2026-01-03T12:00:00Z","billingZip":"90210","shippingZip":"10001"}"""), // giftMessage absent, deliveredAt absent
        new("order.delivered.1", """{"status":"delivered","total":100.50,"isGift":false,"createdAt":"2026-01-04T09:00:00Z","deliveredAt":"2026-01-06T15:00:00Z","giftMessage":null,"billingZip":"30301","shippingZip":"30301"}"""),
        new("order.delivered.2", """{"status":"delivered","total":75.25,"isGift":true,"createdAt":"2026-01-05T14:00:00Z","deliveredAt":"2026-01-07T16:30:00Z","giftMessage":"Congratulations!","billingZip":"30301","shippingZip":"90210"}"""),
        new("order.delivered.3.null", """{"status":"delivered","total":500.00,"isGift":false,"createdAt":"2026-01-06T18:00:00Z","deliveredAt":"2026-01-08T10:00:00Z","giftMessage":null,"billingZip":"90210","shippingZip":"90210"}"""),
        new("order.shipped.1", """{"status":"shipped","total":1500.00,"isGift":false,"createdAt":"2026-01-07T08:00:00Z","giftMessage":null,"billingZip":"10001","shippingZip":"10001"}"""),
        new("order.shipped.2", """{"status":"shipped","total":1500.00,"isGift":true,"createdAt":"2026-01-08T08:00:00Z","giftMessage":"Thank you","billingZip":"10001","shippingZip":"30301"}"""), // Differs only in sort / gift
        new("order.cancelled.1", """{"status":"cancelled","total":0.00,"isGift":false,"createdAt":"2026-01-09T12:00:00Z","billingZip":"90210","shippingZip":"90210"}"""),
        // Spec 037 F1 — explicit null on a field covered by TWO indexes (status is in
        // IX_orders_status and IX_orders_status_total). Before 037 this exact shape 409'd on
        // the first document; the corpus keeps the intersection alive so it cannot return.
        new("order.nullstatus.1", """{"status":null,"total":10.00,"isGift":false,"createdAt":"2026-01-10T10:00:00Z","giftMessage":null,"billingZip":"90210","shippingZip":"90210"}""")
    };

    public static readonly IReadOnlyList<CorpusDocument> ProductsDocuments = new List<CorpusDocument>
    {
        new("product.apparel.1", """{"sku":"SKU-001","tags":["apparel","sale"],"price":29.99,"stock":100,"description":"Cotton T-Shirt"}"""),
        new("product.apparel.2", """{"sku":"SKU-002","tags":["apparel","featured","summer"],"price":49.99,"stock":50,"description":"Summer Dress"}"""),
        new("product.single_tag", """{"sku":"SKU-003","tags":["apparel"],"price":19.99,"stock":20,"description":"Cotton Socks"}"""),
        new("product.empty_tags", """{"sku":"SKU-004","tags":[],"price":9.99,"stock":0,"description":"Generic Laces"}"""),
        new("product.absent_tags", """{"sku":"SKU-005","price":0.00,"stock":-5,"description":"Zero Price Promo Item"}"""), // Zero price, negative stock, absent tags
        new("product.large_num", """{"sku":"SKU-006","tags":["luxury"],"price":999999.99,"stock":1,"description":"Diamond Watch"}"""),
        new("product.fractional", """{"sku":"SKU-007","tags":["hardware"],"price":0.0001,"stock":50000,"description":"Micro Precision Screw"}"""),
        new("product.negative_price", """{"sku":"SKU-008","tags":["promo","rebate"],"price":-10.00,"stock":10,"description":"Instant Rebate Coupon"}"""),
        new("product.unicode", """{"sku":"SKU-009","tags":["gourmet"],"price":15.50,"stock":25,"description":"Café Münchën ☕ & Crêpe"}"""),
        new("product.255_exact", $$"""{"sku":"SKU-010","tags":["boundary"],"price":1.00,"stock":1,"description":"{{"A".PadRight(255, 'A')}}"}"""),
        new("product.256_overflow", $$"""{"sku":"SKU-011","tags":["boundary"],"price":2.00,"stock":1,"description":"{{"B".PadRight(256, 'B')}}"}"""),
        new("product.unicode_255_boundary", """{"sku":"SKU-012","tags":["boundary"],"price":3.00,"stock":1,"description":"Üñîçødé ☕ — Long Multibyte Test String with special symbols across 255 utf8 byte boundary."}""")
    };

    public static readonly IReadOnlyList<CorpusDocument> CustomersDocuments = new List<CorpusDocument>
    {
        new("customer.alice", """{"name":"Alice Wonderland","email":"Alice@Example.COM","tier":"gold"}"""),
        new("customer.bob", """{"name":"Bob Builder","email":"bob.builder@domain.org","tier":"silver"}"""),
        new("customer.charlie", """{"name":"Charlie Chaplin","email":"CHARLIE@example.com","tier":"gold"}"""),
        new("customer.unicode_name", """{"name":"François Müller 🌟","email":"francois.muller@societe.fr","tier":"bronze"}"""),
        new("customer.mixed_email", """{"name":"David Bowie","email":"David.Bowie@StowDB.io","tier":"silver"}""")
    };

    public static readonly IReadOnlyList<CorpusDocument> LedgerDocuments = new List<CorpusDocument>
    {
        // 2026 EU DST begins Sunday, March 29, 2026: UTC+1 jumps to UTC+2 at 02:00
        new("ledger.1001", """{"amount":1000000000000.50,"postedAt":"2026-03-29T01:30:00+01:00","reference":"REF-DST-PRE"}"""),
        new("ledger.1002", """{"amount":0.00,"postedAt":"2026-03-29T03:30:00+02:00","reference":"REF-DST-POST"}"""),
        new("ledger.1003", """{"amount":-50000.00,"postedAt":"2026-03-29T04:00:00Z","reference":"REF-OFFSET-UTC"}"""),
        new("ledger.1004", """{"amount":123.45,"postedAt":"2026-03-29T04:00:00+00:00","reference":"REF-DUPLICATE-TIME"}"""),
        new("ledger.1005", """{"amount":99.99,"postedAt":"2026-03-30T10:00:00Z","reference":"REF-REGULAR"}""")
    };

    public static IReadOnlyDictionary<string, IReadOnlyList<CorpusDocument>> AllBoxes =>
        new Dictionary<string, IReadOnlyList<CorpusDocument>>
        {
            [Boxes.Orders] = OrdersDocuments,
            [Boxes.Products] = ProductsDocuments,
            [Boxes.Customers] = CustomersDocuments,
            [Boxes.Ledger] = LedgerDocuments
        };

}

public sealed record CorpusIndexDefinition(
    string Name,
    IReadOnlyList<CorpusIndexField> Fields,
    bool IsArray = false,
    bool IgnoreCase = false,
    bool Unique = false);

public sealed record CorpusIndexField(
    string Path,
    string Type,
    string Direction = "asc",
    bool IsArray = false,
    bool IgnoreCase = false);

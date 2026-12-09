using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Server.Local;
using Xunit;

namespace Stow.Client.Tests.Integration;

public class ClientIntegrationTests : IAsyncLifetime
{
    public class Customer
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Tier { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class Product
    {
        public Guid Id { get; set; }
        public string Sku { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public int InventoryCount { get; set; }
        public bool IsAvailable { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    private StowLocal _server = null!;
    private StowClient _client = null!;
    private IStowDatabase _db = null!;

    public async Task InitializeAsync()
    {
        _server = await StowLocal.StartAsync();

        var http = _server.CreateClient();
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _server.AdminToken);

        await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, "/v2/dbs", new { name = "test_ecommerce" });
        await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, "/v2/dbs/test_ecommerce/boxes", new { name = "customers" });
        await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, "/v2/dbs/test_ecommerce/boxes", new { name = "products" });

        _client = new StowClient(new StowClientOptions
        {
            BaseUrl = _server.ApiUri.ToString(),
            AuthToken = _server.AdminToken,
        }, _server.CreateClient());
        _db = _client.GetDatabase("test_ecommerce");
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_server != null)
        {
            await _server.DisposeAsync();
        }
    }

    [Fact]
    public async Task PointCrud_Lifecycle_Succeeds()
    {
        var customer = new Customer
        {
            Id = Guid.Empty, // Client should auto-generate UUIDv7
            Name = "John Doe",
            Email = "john.doe@example.com",
            Tier = "gold",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        // 1. Insert
        var insertResult = await _db.Box<Customer>().InsertAsync(customer);
        insertResult.IsSuccess.Should().BeTrue();
        insertResult.Value.Id.IsEmpty.Should().BeFalse();
        insertResult.Value.Revision.Should().BeGreaterThan(0);

        var generatedId = insertResult.Value.Id;

        // 2. Point Get
        var getResult = await _db.Box<Customer>().GetAsync(generatedId);
        getResult.IsSuccess.Should().BeTrue();
        getResult.Value!.Name.Should().Be("John Doe");
        getResult.Value.Email.Should().Be("john.doe@example.com");

        // 3. Update (CAS)
        customer.Name = "Johnathan Doe";
        var updateResult = await _db.Box<Customer>().UpdateAsync(customer, expectedRevision: insertResult.Value.Revision);
        updateResult.IsSuccess.Should().BeTrue();
        updateResult.Value.Revision.Should().BeGreaterThan(insertResult.Value.Revision);

        // 4. Update with a stale revision -> Concurrency conflict
        var conflictResult = await _db.Box<Customer>().UpdateAsync(customer, expectedRevision: insertResult.Value.Revision);
        conflictResult.IsSuccess.Should().BeFalse();
        conflictResult.Error!.Code.Should().Be("conflict");

        // 5. Partial Update (Patch)
        var patchResult = await _db.Box<Customer>().PatchAsync(generatedId, p => p.Set(c => c.Tier, "platinum"));
        patchResult.IsSuccess.Should().BeTrue();

        var refreshed = await _db.Box<Customer>().GetAsync(generatedId);
        refreshed.Value!.Tier.Should().Be("platinum");

        // 6. Delete
        var deleteResult = await _db.Box<Customer>().DeleteAsync(generatedId);
        deleteResult.IsSuccess.Should().BeTrue();

        // 7. Get after Delete -> NotFound
        var deletedGet = await _db.Box<Customer>().GetAsync(generatedId);
        deletedGet.IsSuccess.Should().BeFalse();
        deletedGet.Error!.Code.Should().Be("not_found");
    }

    [Fact]
    public async Task BatchOperations_SaveAndGetMany_Succeeds()
    {
        var products = Enumerable.Range(1, 25).Select(i => new Product
        {
            Id = Guid.Empty,
            Sku = $"SKU-{i:D4}",
            Title = $"Product {i}",
            Category = "electronics",
            Price = 9.99m * i,
            InventoryCount = 100 + i,
            IsAvailable = true,
            CreatedAt = DateTime.UtcNow
        }).ToList();

        // 1. SaveMany
        var saveResults = await _db.Box<Product>().SaveManyAsync(products);
        saveResults.Should().HaveCount(25);
        saveResults.Should().OnlyContain(r => r.IsSuccess);

        var savedIds = saveResults.Select(r => r.Id).ToList();

        // 2. GetMany
        var getResults = await _db.Box<Product>().GetManyAsync(savedIds);
        getResults.Should().HaveCount(25);
        getResults.Should().OnlyContain(r => r.IsSuccess && r.Value != null);
        getResults.Select(r => r.Value!.Title).Should().Contain("Product 1", "Product 25");

        // 3. DeleteMany
        var deleteResults = await _db.Box<Product>().DeleteManyAsync(savedIds);
        deleteResults.Should().HaveCount(25);
        deleteResults.Should().OnlyContain(r => r.IsSuccess);
    }

    /// <summary>Spec 231 G1: a reader writing gets the typed forbidden error; a database it holds no grant on is not found.</summary>
    [Fact]
    public async Task A_reader_is_forbidden_to_write_and_cannot_see_other_databases()
    {
        var http = _server.CreateClient();
        (await http.PostAsync("/v2/_users", new System.Net.Http.StringContent("{\"name\":\"ro\",\"secret\":\"ro-secret\"}", System.Text.Encoding.UTF8, "application/json"))).IsSuccessStatusCode.Should().BeTrue();
        (await http.PostAsync("/v2/_grants", new System.Net.Http.StringContent("{\"id\":\"ro\",\"database\":\"test_ecommerce\",\"role\":\"reader\"}", System.Text.Encoding.UTF8, "application/json"))).IsSuccessStatusCode.Should().BeTrue();

        using var reader = new StowClient(new StowClientOptions
        {
            BaseUrl = _server.ApiUri.ToString(),
            AuthToken = "stow_ro_ro-secret",
        }, _server.CreateUnauthenticatedClient());

        var write = async () => await reader.GetDatabase("test_ecommerce").Box<Customer>().SaveAsync(new Customer { Name = "Mallory" });
        await write.Should().ThrowAsync<StowForbiddenException>();
        var read = async () => await reader.GetDatabase("test_ecommerce").Box<Customer>().Query().ToListAsync();
        await read.Should().NotThrowAsync("a reader may read its database");

        using var elsewhere = new StowClient(new StowClientOptions
        {
            BaseUrl = _server.ApiUri.ToString(),
            AuthToken = "stow_ro_ro-secret",
        }, _server.CreateUnauthenticatedClient());
        var other = async () => await elsewhere.GetDatabase("default").Box<Customer>().Query().ToListAsync();
        (await other.Should().ThrowAsync<StowDomainException>()).Which.Error.Code.Should().Be("not_found");
    }

    /// <summary>Spec 230 I2: the typed aggregates, keys deserialised to the member's type.</summary>
    [Fact]
    public async Task Aggregates_return_typed_keys()
    {
        var http = _server.CreateClient();
        foreach (var index in new[]
                 {
                     "{\"name\":\"ix_category\",\"fields\":[{\"path\":\"category\",\"type\":\"string\"}]}",
                     "{\"name\":\"ix_price\",\"kind\":\"range\",\"fields\":[{\"path\":\"price\",\"type\":\"number\"}]}",
                     "{\"name\":\"ix_available_price\",\"fields\":[{\"path\":\"isAvailable\",\"type\":\"boolean\"},{\"path\":\"price\",\"type\":\"number\"}]}",
                 })
        {
            var declared = await http.PostAsync("/v2/dbs/test_ecommerce/boxes/products/indexes",
                new System.Net.Http.StringContent(index, System.Text.Encoding.UTF8, "application/json"));
            declared.IsSuccessStatusCode.Should().BeTrue(await declared.Content.ReadAsStringAsync());
        }

        var products = _db.Box<Product>();
        await products.SaveManyAsync(new List<Product>
        {
            new() { Sku = "A", Category = "tools", Price = 10m, IsAvailable = true },
            new() { Sku = "B", Category = "tools", Price = 25.5m, IsAvailable = false },
            new() { Sku = "C", Category = "garden", Price = 4m, IsAvailable = true },
        });

        var groups = await products.Query().GroupByAsync(p => p.Category);
        groups.Select(g => (g.Key, g.HasKey, g.Count)).Should().Equal(("garden", true, 1L), ("tools", true, 2L));

        (await products.Query().DistinctAsync(p => p.Category)).Should().Equal("garden", "tools");
        (await products.Query().MinAsync(p => p.Price)).Should().Be(4m);
        (await products.Query().MaxAsync(p => p.Price)).Should().Be(25.5m);
        (await products.Query().Where(p => p.IsAvailable == true).MaxAsync(p => p.Price)).Should().Be(10m);
    }

    [Fact]
    public async Task Query_WithSecondaryIndex_FiltersAndPages()
    {
        var box = _db.Box<Customer>();

        // 1. Declare secondary index
        var indexDef = new IndexDefinition("tier", "equality", unique: false);
        var idxRes = await box.CreateIndexAsync(indexDef);
        idxRes.IsSuccess.Should().BeTrue();

        // 2. Seed data
        var customers = new List<Customer>
        {
            new() { Id = Guid.Empty, Name = "Alice", Email = "alice@example.com", Tier = "gold", IsActive = true },
            new() { Id = Guid.Empty, Name = "Bob", Email = "bob@example.com", Tier = "silver", IsActive = true },
            new() { Id = Guid.Empty, Name = "Charlie", Email = "charlie@example.com", Tier = "gold", IsActive = true },
            new() { Id = Guid.Empty, Name = "David", Email = "david@example.com", Tier = "standard", IsActive = false }
        };

        await box.SaveManyAsync(customers);

        // 3. Query
        var goldCustomers = await box.Query()
            .Where(c => c.Tier == "gold")
            .ToListAsync();

        goldCustomers.Should().HaveCount(2);
        goldCustomers.Select(c => c.Name).Should().Contain("Alice", "Charlie");

        // 4. Count
        var count = await box.Query()
            .Where(c => c.Tier == "gold")
            .CountAsync();

        count.Should().Be(new StowCount(2, IsExact: true));
    }
}

using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client.Tests.Conventions;
using Xunit;

namespace Stow.Client.Tests.Correctness;

/// <summary>Spec 009 R3.3, R4 (queries mean what the expression says), R6 (results report what the server said),
/// R7 (calls that exist work) and R8 (clients and databases).</summary>
[Collection(ConventionsCollection.Name)]
public sealed class QueryResultAndCallTests(ConventionsFixture fixture)
{
    public sealed class Order
    {
        public Guid Id { get; set; }
        public string Status { get; set; } = "";
        public decimal Total { get; set; }
        public string Code { get; set; } = "";
    }

    private async Task<(StowClient Client, IDocumentBox<Order> Orders, string Box)> Seeded()
    {
        var client = fixture.Client();
        var box = await fixture.Box(("status", "string"), ("total", "number"), ("code", "string"));
        var orders = client.GetDatabase(ConventionsFixture.Database).Box<Order>(box);
        foreach (var (status, total) in new[] { ("paid", 2m), ("paid", 6m), ("paid", 7m), ("open", 9m) })
        {
            (await orders.InsertAsync(new Order { Status = status, Total = total, Code = $"{status}-{total}" })).ValueOrThrow();
        }

        return (client, orders, box);
    }

    // ---- R4 ----

    /// <summary>#11: &amp;&amp; on two fields was sent as a top-level "all", which the protocol refuses.</summary>
    [Fact]
    public async Task A_query_on_two_fields_answers_through_every_endpoint()
    {
        var (client, orders, _) = await Seeded();
        await using var _c = client;

        var list = await orders.Query().Where(o => o.Status == "paid" && o.Total > 5).ToListAsync();
        list.Select(o => o.Total).Should().BeEquivalentTo([6m, 7m]);

        (await orders.Query().Where(o => o.Status == "paid" && o.Total > 5).CountAsync()).Should().Be(new StowCount(2, IsExact: true));
        (await orders.Query().Where(o => o.Status == "open" || o.Total < 3).ToListAsync()).Should().HaveCount(2);
        (await orders.Query().Where(o => o.Status == "paid").Where(o => o.Total > 5).ToListAsync()).Should().HaveCount(2);
        (await orders.Query().Where(o => o.Status == "paid" && o.Total > 5).ExplainAsync()).Should().NotBeNull();
    }

    /// <summary>#4: x &gt; 5 &amp;&amp; x &gt; 1 became x &gt; 1.</summary>
    [Fact]
    public async Task Repeated_bounds_on_one_field_keep_both()
    {
        var (client, orders, _) = await Seeded();
        await using var _c = client;

        (await orders.Query().Where(o => o.Total > 5 && o.Total > 1).ToListAsync()).Select(o => o.Total).Should().BeEquivalentTo([6m, 7m, 9m]);
        (await orders.Query().Where(o => o.Total > 1 && o.Total > 5).ToListAsync()).Select(o => o.Total).Should().BeEquivalentTo([6m, 7m, 9m]);
        (await orders.Query().Where(o => o.Total < 9 && o.Total < 7).ToListAsync()).Select(o => o.Total).Should().BeEquivalentTo([2m, 6m]);
    }

    // ---- R3.3, R6 ----

    /// <summary>#3: InsertManyAsync sent "save" and overwrote an existing document.</summary>
    [Fact]
    public async Task InsertMany_never_overwrites()
    {
        var (client, orders, box) = await Seeded();
        await using var _c = client;
        var existing = new Order { Status = "kept", Total = 1, Code = "ins" };
        (await orders.InsertAsync(existing)).ValueOrThrow();

        var results = await orders.InsertManyAsync([new Order { Id = existing.Id, Status = "replaced", Total = 99, Code = "ins2" }]);

        results.Single().IsSuccess.Should().BeFalse("the id exists");
        (await fixture.Stored(box, existing.Id)).GetProperty("status").GetString().Should().Be("kept");
    }

    /// <summary>#15: SaveAsync over an existing document reported Inserted.</summary>
    [Fact]
    public async Task A_save_over_an_existing_document_reports_an_update()
    {
        var (client, orders, _) = await Seeded();
        await using var _c = client;
        var order = new Order { Status = "s", Code = "sv" };
        (await orders.InsertAsync(order)).ValueOrThrow();
        order.Total = 3;

        (await orders.SaveAsync(order)).ValueOrThrow().Outcome.Should().Be(WriteOutcome.Updated);
    }

    /// <summary>#2: a save the server refused in a batch was reported as a successful insert.</summary>
    [Fact]
    public async Task A_refused_save_in_a_batch_is_a_failure_with_the_servers_code()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        (await fixture.Raw.PostAsync($"/v2/dbs/{ConventionsFixture.Database}/boxes/{box}/indexes",
            ConventionsFixture.Json(new { name = "u_code", unique = true, fields = new[] { new { path = "code", type = "string" } } }))).EnsureSuccessStatusCode();

        var results = await client.GetDatabase(ConventionsFixture.Database).Box<Order>(box).SaveManyAsync([new Order { Code = "dup" }, new Order { Code = "dup" }]);

        results.Count(r => r.IsSuccess).Should().Be(1);
        var failed = results.Single(r => !r.IsSuccess);
        failed.Error!.Code.Should().NotBeNullOrEmpty().And.NotBe("error", "the server's protocol code, not a placeholder");
        (await fixture.All(box)).Should().HaveCount(1);
    }

    /// <summary>#20, #12 of the server side: a delete of a missing document was reported as deleted.</summary>
    [Fact]
    public async Task Deleting_a_missing_document_in_a_batch_is_not_reported_as_deleted()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();

        var result = (await client.GetDatabase(ConventionsFixture.Database).Box<Order>(box).DeleteManyAsync([StowId.New()])).Single();

        result.IsSuccess.Should().BeFalse();
    }

    // ---- R7 ----

    /// <summary>#13: IDocumentBox.ListIndexesAsync expected a list and threw on the server's {"indexes":[…]}.</summary>
    [Fact]
    public async Task ListIndexes_on_a_box_reads_the_definitions()
    {
        var (client, orders, _) = await Seeded();
        await using var _c = client;

        var indexes = (await orders.ListIndexesAsync()).ValueOrThrow();

        indexes.Should().HaveCount(3);
    }

    /// <summary>#19: an index kind the client does not know became Equality, silently.</summary>
    [Fact]
    public async Task An_unknown_value_from_the_server_is_refused_by_name()
    {
        var stub = new StubServer((_, _) => StubServer.Json(HttpStatusCode.OK,
            """{"indexes":[{"name":"x","kind":"Spatial","state":"Ready","unique":false,"fields":[]}]}"""));
        await using var client = stub.Client();

        var act = () => client.GetDatabase("d").Box<Order>("b").ListIndexesAsync();

        (await act.Should().ThrowAsync<StowProtocolException>()).Which.Message.Should().Contain("Spatial");
    }

    /// <summary>#22: CreatePrincipalAsync made up a token when the server sent none.</summary>
    [Fact]
    public async Task No_token_is_made_up()
    {
        var stub = new StubServer((_, _) => StubServer.Json(HttpStatusCode.Created, """{"id":"u1"}"""));
        await using var client = stub.Client();

        var act = () => client.Admin.CreatePrincipalAsync("u1", "secret");

        await act.Should().ThrowAsync<StowProtocolException>();
    }

    // ---- R8 ----
    // 009 R8 (ForDatabase and [Database]) is superseded by spec 014: a database is a handle on a connection, and a type
    // never names its database. Its tests are in Connections/ConnectionAndDatabaseTests.
}

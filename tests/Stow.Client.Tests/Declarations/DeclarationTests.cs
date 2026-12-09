using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client.Tests.Conventions;
using Xunit;

namespace Stow.Client.Tests.Declarations;

public enum DeclTier { Basic, Gold }

public enum DeclStatus { Open, Paid }

public sealed class DeclLine
{
    [Indexed] public string Sku { get; set; } = "";   // inside an embedded class: lines[].sku (spec 013, option A)
    public int Qty { get; set; }
}

[Box("decl_customers")]
public sealed class DeclCustomer
{
    public Guid Id { get; set; }
    [Indexed(Unique = true, IgnoreCase = true)] public string Email { get; set; } = "";
    [Indexed] public DeclTier Tier { get; set; }
}

[Box("decl_orders")]
[Index("ix_status_newest", nameof(Status), nameof(PlacedAt), Direction = IndexDirection.Descending)]
public sealed class DeclOrder
{
    public Guid Id { get; set; }
    [Indexed] public Guid CustomerId { get; set; }
    [Indexed] public DeclStatus Status { get; set; }
    [Indexed(Kind = IndexKind.Range)] public DateTime PlacedAt { get; set; }
    [Indexed] public List<string> Tags { get; set; } = [];
    public List<DeclLine> Lines { get; set; } = [];
    public decimal Total { get; set; }
}

/// <summary>Spec 013 R3–R6, R11.1: one call brings a database into agreement with the model, and reports the rest.</summary>
[Collection(ConventionsCollection.Name)]
public sealed class DeclarationTests(ConventionsFixture fixture)
{
    private static readonly Type[] Model = [typeof(DeclCustomer), typeof(DeclOrder)];

    private async Task<(StowClient Client, IStowDatabase Db)> FreshDatabase()
    {
        var client = fixture.Client();
        var name = "decl" + Guid.NewGuid().ToString("N")[..10];
        (await client.Admin.CreateDatabaseAsync(name)).ValueOrThrow();
        return (client, client.GetDatabase(name));
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task The_first_call_creates_everything_and_the_second_finds_it_present()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;

        var first = await db.DeclareAsync(Model);
        first.InAgreement.Should().BeTrue(first.ToString());
        first.Items.Where(i => i.Index is null).Select(i => (i.Box, i.Outcome)).Should().BeEquivalentTo(
            [("decl_customers", DeclarationOutcome.Created), ("decl_orders", DeclarationOutcome.Created)]);
        first.Items.Where(i => i.Index is not null).Select(i => i.Index).Should().BeEquivalentTo(
            ["ix_email", "ix_tier", "ix_customerId", "ix_status", "ix_placedAt", "ix_tags", "ix_status_newest", "ix_lines_sku"]);
        first.Items.Should().OnlyContain(i => i.Outcome == DeclarationOutcome.Created);

        var second = await db.DeclareAsync(Model);
        second.InAgreement.Should().BeTrue(second.ToString());
        second.Items.Should().OnlyContain(i => i.Outcome == DeclarationOutcome.Present, second.ToString());

        // What was declared answers: a case-insensitive unique email, an enum by name, a descending compound sort.
        var customers = db.Box<DeclCustomer>();
        (await customers.InsertAsync(new DeclCustomer { Email = "Ada@Example.com", Tier = DeclTier.Gold })).ValueOrThrow();
        (await customers.Query().Where(c => c.Email == "ada@example.com").ToListAsync()).Should().ContainSingle();
        (await customers.InsertAsync(new DeclCustomer { Email = "ADA@example.com" })).Error!.Code.Should().Be("duplicate_value");
        (await customers.Query().Where(c => c.Tier == DeclTier.Gold).ToListAsync()).Should().ContainSingle();
        var orders = db.Box<DeclOrder>();
        (await orders.InsertAsync(new DeclOrder { Status = DeclStatus.Paid, PlacedAt = DateTime.UtcNow, Tags = ["x"], Lines = [new() { Sku = "S1" }] })).ValueOrThrow();
        (await orders.Query().Where(o => o.Status == DeclStatus.Paid).OrderByDescending(o => o.PlacedAt).ToListAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task A_changed_definition_is_reported_and_left_alone_and_an_extra_index_is_not_dropped()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;
        (await db.CreateBoxAsync("decl_customers")).ValueOrThrow();
        var indexes = $"/v2/dbs/{db.Name}/boxes/decl_customers/indexes";
        (await fixture.Raw.PostAsync(indexes, Json("""{"name":"ix_tier","unique":true,"fields":[{"path":"tier","type":"string"}]}"""))).EnsureSuccessStatusCode();
        (await fixture.Raw.PostAsync(indexes, Json("""{"name":"ix_extra","fields":[{"path":"other","type":"number"}]}"""))).EnsureSuccessStatusCode();

        var report = await db.DeclareAsync([typeof(DeclCustomer)]);

        report.InAgreement.Should().BeFalse();
        var tier = report.Items.Single(i => i.Index == "ix_tier");
        tier.Outcome.Should().Be(DeclarationOutcome.Differs);
        tier.Message.Should().Contain("new Name").And.Contain("drop");
        report.Items.Single(i => i.Index == "ix_extra").Outcome.Should().Be(DeclarationOutcome.Extra);
        report.Items.Single(i => i.Index == "ix_email").Outcome.Should().Be(DeclarationOutcome.Created);

        var after = (await db.Box<DeclCustomer>().ListIndexesAsync()).ValueOrThrow();
        after.Single(i => i.Name == "ix_tier").IsUnique.Should().BeTrue("a Differs index is never changed");
        after.Should().Contain(i => i.Name == "ix_extra", "an Extra index is never dropped");
        var act = report.ThrowIfNotInAgreement;
        act.Should().Throw<StowDeclarationException>().WithMessage("*ix_tier*");
    }

    [Box("decl_customers")]
    public sealed class DeclCustomerV2
    {
        public Guid Id { get; set; }
        [Indexed(Unique = true, IgnoreCase = true)] public string Email { get; set; } = "";
        [Indexed(Unique = true, Name = "ix_tier_unique")] public DeclTier Tier { get; set; }
    }

    [Fact]
    public async Task An_index_changes_by_a_new_name_beside_the_old_then_a_drop()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;
        (await db.DeclareAsync([typeof(DeclCustomer)])).InAgreement.Should().BeTrue();

        var report = await db.DeclareAsync([typeof(DeclCustomerV2)]);

        report.Items.Single(i => i.Index == "ix_tier_unique").Outcome.Should().Be(DeclarationOutcome.Created);
        report.Items.Single(i => i.Index == "ix_tier").Outcome.Should().Be(DeclarationOutcome.Extra);
        (await db.Box<DeclCustomerV2>().DropIndexAsync("ix_tier")).ValueOrThrow();
        (await db.DeclareAsync([typeof(DeclCustomerV2)])).Items.Should().OnlyContain(i => i.Outcome == DeclarationOutcome.Present);
    }

    [Box("decl_customers")]
    public sealed class DeclCustomerFolded
    {
        public Guid Id { get; set; }
        [Indexed(Name = "ix_tier_folded", IgnoreCase = true)] public string Tier { get; set; } = "";
    }

    [Fact]
    public async Task A_fold_change_beside_the_old_index_is_refused_with_the_servers_reason()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;
        (await db.CreateBoxAsync("decl_customers")).ValueOrThrow();
        (await fixture.Raw.PostAsync($"/v2/dbs/{db.Name}/boxes/decl_customers/indexes",
            Json("""{"name":"ix_tier","fields":[{"path":"tier","type":"string"}]}"""))).EnsureSuccessStatusCode();

        var report = await db.DeclareAsync([typeof(DeclCustomerFolded)]);

        var folded = report.Items.Single(i => i.Index == "ix_tier_folded");
        folded.Outcome.Should().Be(DeclarationOutcome.Refused);
        folded.Error!.Code.Should().Be("collation_mismatch");
    }

    [Fact]
    public async Task A_database_that_does_not_exist_is_refused_and_not_created()
    {
        await using var client = fixture.Client();
        var missing = "nodb" + Guid.NewGuid().ToString("N")[..10];

        var report = await client.GetDatabase(missing).DeclareAsync(Model);

        report.Items.Should().ContainSingle().Which.Outcome.Should().Be(DeclarationOutcome.Refused);
        report.Items[0].Error!.Code.Should().Be("not_found");
        (await client.Admin.ListDatabasesAsync()).ValueOrThrow().Should().NotContain(d => d.Name == missing);
    }

    [Fact]
    public async Task Two_concurrent_calls_both_end_in_agreement()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;

        var reports = await Task.WhenAll(Task.Run(() => db.DeclareAsync(Model)), Task.Run(() => db.DeclareAsync(Model)));

        reports.Should().OnlyContain(r => r.InAgreement, string.Join("\n---\n", reports.Select(r => r.ToString())));
    }

    [Fact]
    public async Task A_plan_writes_nothing()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;

        var plan = await db.DeclareAsync(Model, new DeclareOptions { PlanOnly = true });

        plan.Items.Should().OnlyContain(i => i.Outcome == DeclarationOutcome.Missing);
        plan.InAgreement.Should().BeFalse();
        (await db.ListBoxesAsync()).ValueOrThrow().Should().BeEmpty();
    }

    [Fact]
    public async Task Waiting_returns_with_every_created_index_ready()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;

        var report = await db.DeclareAsync(Model, new DeclareOptions { WaitUntilReady = true });

        report.InAgreement.Should().BeTrue(report.ToString());
        (await db.Box<DeclOrder>().ListIndexesAsync()).ValueOrThrow().Should().OnlyContain(i => i.State == IndexState.Ready);
    }

    [Fact]
    public async Task An_assembly_declares_its_box_types()
    {
        var (client, db) = await FreshDatabase();
        await using var _ = client;

        Reconciler.BoxTypes(typeof(DeclarationTests).Assembly).Should().Contain([typeof(DeclCustomer), typeof(DeclOrder)])
            .And.NotContain(typeof(DeclLine), "a type without [Box] is not declared");

        // This test assembly also holds types no index can hold (DerivationTests): the whole call is refused by name,
        // before anything is sent (R2.3).
        var act = () => db.DeclareAsync(typeof(DeclarationTests).Assembly, new DeclareOptions { PlanOnly = true });
        await act.Should().ThrowAsync<StowMappingException>();
        (await db.ListBoxesAsync()).ValueOrThrow().Should().BeEmpty();
    }
}

using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;

namespace Stow.Client.Tests.Conventions;

/// <summary>
/// Spec 010 R8.2: whatever names a field, the document stores it and every query names it the same way. Each case writes
/// a document, reads the stored body, then queries, sorts, projects and patches through the client by the C# member,
/// and checks one name throughout. Before 010 the probe showed N3 (own options: 0 documents), N4 ([JsonPropertyName]:
/// refused) and N8 (string enums: 0 documents).
/// </summary>
[Collection(ConventionsCollection.Name)]
public sealed class NamingMatrixTests(ConventionsFixture fixture)
{
    public enum Role { Reader, Admin }

    public sealed class Person
    {
        public Guid Id { get; set; }
        public string UserName { get; set; } = "";
        public Role Role { get; set; }
        public Address Address { get; set; } = new();
    }

    public sealed class Address
    {
        public string City { get; set; } = "";
    }

    public sealed class Tagged
    {
        public Guid Id { get; set; }

        [JsonPropertyName("cust_id")]
        public string CustomerId { get; set; } = "";

        [StowField("ref_no")]
        [JsonPropertyName("reference")]
        public string Reference { get; set; } = "";
    }

    [Theory]
    [InlineData("camel", "userName")]
    [InlineData("declared", "UserName")]
    public async Task A_naming_convention_names_the_field_everywhere(string convention, string expected)
    {
        await using var client = fixture.Client(o => o.Conventions.Naming =
            convention == "camel" ? NamingConventions.CamelCase : NamingConventions.AsDeclared);
        var box = await fixture.Box((expected, "string"));
        var docs = client.GetDatabase(ConventionsFixture.Database).Box<Person>(box);

        var ann = new Person { UserName = "Ann" };
        var bob = new Person { UserName = "Bob" };
        (await docs.InsertAsync(ann)).ValueOrThrow();
        (await docs.InsertAsync(bob)).ValueOrThrow();

        var stored = await fixture.Stored(box, ann.Id);
        stored.TryGetProperty(expected, out var value).Should().BeTrue($"the field is stored as '{expected}': {stored}");
        value.GetString().Should().Be("Ann");
        stored.TryGetProperty("id", out _).Should().BeTrue("the id is always 'id'");

        (await docs.Query().Where(p => p.UserName == "Ann").ToListAsync()).Select(p => p.Id).Should().Equal(ann.Id);
        (await docs.Query().OrderBy(p => p.UserName).ToListAsync()).Select(p => p.UserName).Should().Equal("Ann", "Bob");

        var page = await docs.Query().Where(p => p.UserName == "Bob").Select(p => p.UserName).ToPageAsync();
        page.Items.Single().UserName.Should().Be("Bob");

        (await docs.PatchAsync(ann.Id, p => p.Set(x => x.UserName, "Anna"))).ValueOrThrow();
        (await fixture.Stored(box, ann.Id)).GetProperty(expected).GetString().Should().Be("Anna");
    }

    [Fact]
    public async Task JsonPropertyName_and_StowField_name_the_field_everywhere()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box(("cust_id", "string"), ("ref_no", "string"));
        var docs = client.GetDatabase(ConventionsFixture.Database).Box<Tagged>(box);
        var doc = new Tagged { CustomerId = "c-1", Reference = "r-1" };
        (await docs.InsertAsync(doc)).ValueOrThrow();

        var stored = await fixture.Stored(box, doc.Id);
        stored.GetProperty("cust_id").GetString().Should().Be("c-1");
        stored.GetProperty("ref_no").GetString().Should().Be("r-1", "[StowField] wins over [JsonPropertyName]");
        stored.TryGetProperty("reference", out _).Should().BeFalse();

        (await docs.Query().Where(t => t.CustomerId == "c-1").ToListAsync()).Should().ContainSingle();
        (await docs.Query().Where(t => t.Reference == "r-1").ToListAsync()).Should().ContainSingle();

        (await docs.PatchAsync(doc.Id, p => p.Set(x => x.Reference, "r-2"))).ValueOrThrow();
        (await fixture.Stored(box, doc.Id)).GetProperty("ref_no").GetString().Should().Be("r-2");
    }

    [Fact]
    public async Task A_nested_member_is_queried_by_its_whole_path()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box(("address.city", "string"));
        var docs = client.GetDatabase(ConventionsFixture.Database).Box<Person>(box);
        var oslo = new Person { UserName = "o", Address = new Address { City = "Oslo" } };
        (await docs.InsertAsync(oslo)).ValueOrThrow();
        (await docs.InsertAsync(new Person { UserName = "b", Address = new Address { City = "Bergen" } })).ValueOrThrow();

        (await docs.Query().Where(p => p.Address.City == "Oslo").ToListAsync()).Select(p => p.Id).Should().Equal(oslo.Id);
    }

    [Fact]
    public async Task A_nested_patch_is_refused_before_anything_is_sent()
    {
        await using var client = fixture.Client();
        var box = await fixture.Box();
        var docs = client.GetDatabase(ConventionsFixture.Database).Box<Person>(box);
        var doc = new Person { UserName = "x", Address = new Address { City = "Oslo" } };
        (await docs.InsertAsync(doc)).ValueOrThrow();

        var act = () => docs.PatchAsync(doc.Id, p => p.Set(x => x.Address.City, "Bergen"));
        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*top-level fields (V45)*'Address'*");
        var stored = await fixture.Stored(box, doc.Id);
        stored.GetProperty("address").GetProperty("city").GetString().Should().Be("Oslo");
        stored.TryGetProperty("city", out _).Should().BeFalse("before 010 this patch wrote a top-level 'city'");
    }

    [Theory]
    [InlineData("name", "\"Admin\"")]
    [InlineData("number", "1")]
    public async Task An_enum_is_stored_and_queried_the_same_way(string convention, string expectedJson)
    {
        await using var client = fixture.Client(o => o.Conventions.Enums =
            convention == "name" ? EnumConventions.Name : EnumConventions.Number);
        var box = await fixture.Box(("role", convention == "name" ? "string" : "number"));
        var docs = client.GetDatabase(ConventionsFixture.Database).Box<Person>(box);
        var admin = new Person { UserName = "a", Role = Role.Admin };
        (await docs.InsertAsync(admin)).ValueOrThrow();
        (await docs.InsertAsync(new Person { UserName = "r", Role = Role.Reader })).ValueOrThrow();

        (await fixture.Stored(box, admin.Id)).GetProperty("role").GetRawText().Should().Be(expectedJson);
        (await docs.Query().Where(p => p.Role == Role.Admin).ToListAsync()).Select(p => p.Id).Should().Equal(admin.Id);
        (await docs.GetAsync(admin.Id)).ValueOrThrow().Role.Should().Be(Role.Admin);
    }
}

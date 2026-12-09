using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client.Tests.Conventions;
using Xunit;

namespace Stow.Client.Tests.Correctness;

/// <summary>
/// Spec 009 R10.2: each expression selects, through the server, exactly the documents the same expression selects when
/// run in C# over the stored documents. Counts agree too.
/// </summary>
[Collection(ConventionsCollection.Name)]
public sealed class QueryEquivalenceTests(ConventionsFixture fixture)
{
    public sealed class Item
    {
        public Guid Id { get; set; }
        public string Status { get; set; } = "";
        public decimal Total { get; set; }
        public string Code { get; set; } = "";
    }

    public static TheoryData<string> Expressions => new(Table.Keys);

    private static readonly Dictionary<string, Expression<Func<Item, bool>>> Table = new()
    {
        ["eq"] = i => i.Status == "paid",
        ["gt"] = i => i.Total > 5,
        ["lte"] = i => i.Total <= 6,
        ["range"] = i => i.Total >= 3 && i.Total < 9,
        ["reversed range"] = i => 9 > i.Total && 3 <= i.Total,
        ["two lower bounds"] = i => i.Total > 1 && i.Total > 5,
        ["two upper bounds"] = i => i.Total < 9 && i.Total < 7,
        ["three bounds"] = i => i.Total > 1 && i.Total < 9 && i.Total >= 6,
        ["and, two fields"] = i => i.Status == "paid" && i.Total > 5,
        ["or, two fields"] = i => i.Status == "open" || i.Total < 3,
        ["or of ands"] = i => (i.Status == "paid" && i.Total < 3) || (i.Status == "open" && i.Total > 8),
        ["prefix"] = i => i.Code.StartsWith("paid-"),
        ["prefix and range"] = i => i.Code.StartsWith("p") && i.Total > 2,
    };

    private static readonly (string Status, decimal Total)[] Seed =
        [("paid", 2m), ("paid", 6m), ("paid", 7m), ("open", 9m), ("open", 1m), ("void", 5m), ("void", 9m)];

    [Theory]
    [MemberData(nameof(Expressions))]
    public async Task The_server_selects_what_the_expression_selects(string name)
    {
        await using var client = fixture.Client();
        var box = await fixture.Box(("status", "string"), ("total", "number"), ("code", "string"));
        var items = client.GetDatabase(ConventionsFixture.Database).Box<Item>(box);
        var stored = new List<Item>();
        foreach (var (status, total) in Seed)
        {
            var item = new Item { Status = status, Total = total, Code = $"{status}-{total}" };
            (await items.InsertAsync(item)).ValueOrThrow();
            stored.Add(item);
        }

        var expression = Table[name];
        var expected = stored.Where(expression.Compile()).Select(i => i.Id).ToList();

        var answered = await items.Query().Where(expression).ToListAsync();
        answered.Select(i => i.Id).Should().BeEquivalentTo(expected, name);
        (await items.Query().Where(expression).CountAsync()).Should().Be(new StowCount(expected.Count, IsExact: true), name);
    }
}

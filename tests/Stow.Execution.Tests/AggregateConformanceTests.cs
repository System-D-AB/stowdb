using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Algebra;
using Stow.Algebra.Reference;
using Stow.Planning;
using Stow.Layout.Catalog;
using Stow.Layout.Encoding;
using Stow.Layout.Loading;
using Stow.Storage.Kernel;
using Stow.Layout.Writes;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;
using SortDirection = Stow.Layout.Encoding.SortDirection;

namespace Stow.Execution.Tests;

/// <summary>
/// 230 D5, algebra.md § 7. Documents in every state of § 2 are written through the real write path into three stow_boxes:
/// ascending single and compound indexes, descending indexes, and unique indexes. Every aggregate is planned and
/// executed and compared with the reference evaluator, group for group and in order. A case that must refuse
/// (§ 7.4) is checked to refuse; a case that must plan is checked to plan. An answer that differs fails.
/// </summary>
public sealed class AggregateConformanceTests : IAsyncLifetime
{
    private static readonly DeclaredField[] Fields =
    [
        new("name", FieldKind.String),
        new("nick", FieldKind.String, IgnoreCase: true),
        new("age", FieldKind.Number),
        new("active", FieldKind.Boolean),
        new("born", FieldKind.Timestamp),
        new("tags", FieldKind.String, IsArray: true),
        new("items[].sku", FieldKind.String, IsArray: true),
    ];

    private static readonly DeclaredField[] CodeFields = [new("code", FieldKind.String), new("kind", FieldKind.String)];

    private readonly ITestOutputHelper _output;
    private readonly List<ReferenceDocument> _documents = new();
    private readonly List<ReferenceDocument> _codes = new();
    private string _path = "";
    private TestDatabase _database = null!;
    private StowCatalog _catalog = null!;

    public AggregateConformanceTests(ITestOutputHelper output) => _output = output;

    public async Task InitializeAsync()
    {
        _path = ExecutionHost.NewPath();
        _database = TestDatabase.Open(_path);
        _catalog = ExecutionHost.Articles();
        _catalog.DeclareBox("reversed", ExecutionHost.IdSpec);
        _catalog.DeclareBox("codes", ExecutionHost.IdSpec);
        foreach (var field in Fields)
        {
            var suffix = field.Path.Replace("[].", "_", StringComparison.Ordinal);
            _catalog.DeclareIndex("by_" + suffix, "articles", [Spec(field)]);
            _catalog.DeclareIndex("desc_" + suffix, "reversed", [Spec(field) with { Direction = SortDirection.Descending }]);
        }

        _catalog.DeclareIndex("active_age", "articles", [Spec(Fields[3]), Spec(Fields[2])]);
        _catalog.DeclareIndex("active_born_desc", "articles", [Spec(Fields[3]), Spec(Fields[4]) with { Direction = SortDirection.Descending }]);
        _catalog.DeclareIndex("active_tags", "articles", [Spec(Fields[3]), Spec(Fields[5])]);
        _catalog.DeclareIndex("unique_code", "codes", [Spec(CodeFields[0])], isUnique: true);
        _catalog.DeclareIndex("by_kind", "codes", [Spec(CodeFields[1])]);

        var writer = new DocumentWriter(_database.Kernel, _database.Bind(_catalog));
        var random = new Random(230);
        for (var id = 1; id <= 240; id++)
        {
            var text = id.ToString(CultureInfo.InvariantCulture);
            var body = Generate(random, id);
            await writer.SaveAsync("articles", new SaveDocumentRequest(text, body), CancellationToken.None);
            await writer.SaveAsync("reversed", new SaveDocumentRequest(text, body), CancellationToken.None);
            _documents.Add(new ReferenceDocument(text, body));
        }

        for (var id = 1; id <= 40; id++)
        {
            var text = id.ToString(CultureInfo.InvariantCulture);
            var body = $"{{\"code\":\"C{(id * 7919) % 1000:D3}\",\"kind\":{(id % 5 == 0 ? "null" : $"\"k{id % 3}\"")}}}";
            await writer.SaveAsync("codes", new SaveDocumentRequest(text, body), CancellationToken.None);
            _codes.Add(new ReferenceDocument(text, body));
        }
    }

    public async Task DisposeAsync()
    {
        await _database.DisposeAsync();
        ExecutionHost.Delete(_path);
    }

    private static Compare Eq(string path, AlgebraValue value) => new(path, CompareOp.Eq, value);

    private static AlgebraValue Num(decimal value) => new AlgebraValue.Decimal(value);

    private static AlgebraValue Text(string value) => new AlgebraValue.String(value);

    private static AlgebraValue Flag(bool value) => new AlgebraValue.Bool(value);

    private static AlgebraValue At(int year) => new AlgebraValue.DateTime(new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    private static Composition All(params Predicate[] operands) => new(CompositionKind.All, operands);

    /// <summary>(name, stow_box, op, field, where, must plan).</summary>
    public static IEnumerable<object[]> Cases()
    {
        var ops = new[] { AggregateOp.GroupBy, AggregateOp.Distinct, AggregateOp.Min, AggregateOp.Max };

        // A1: no filter, every field and every operation, ascending and descending.
        foreach (var box in new[] { "articles", "reversed" })
        {
            foreach (var field in Fields)
            {
                foreach (var op in ops)
                {
                    yield return [$"{box} {op} {field.Path}", box, op, field.Path, null!, true];
                }
            }
        }

        // A1′: predicates on the aggregate field itself.
        var onField = new (string Name, string Field, Predicate Where)[]
        {
            ("age gt 40", "age", new Compare("age", CompareOp.Gt, Num(40))),
            ("age lte -1", "age", new Compare("age", CompareOp.Lte, Num(-1))),
            ("age gte 10 and lt 50", "age", All(new Compare("age", CompareOp.Gte, Num(10)), new Compare("age", CompareOp.Lt, Num(50)))),
            ("age in", "age", new InList("age", [Num(10), Num(20.5m), Num(-3)])),
            ("age exists", "age", new Exists("age", true)),
            ("age not exists", "age", new Exists("age", false)),
            ("name prefix", "name", new PrefixMatch("name", "B")),
            ("nick eq folds", "nick", Eq("nick", Text("ÄRLA"))),
            ("born gte 2020", "born", new Compare("born", CompareOp.Gte, At(2020))),
            ("tags exists", "tags", new Exists("tags", true)),
            ("tags not exists", "tags", new Exists("tags", false)),
            ("sku exists", "items[].sku", new Exists("items[].sku", true)),
        };
        foreach (var box in new[] { "articles", "reversed" })
        {
            foreach (var (name, field, where) in onField)
            {
                foreach (var op in ops)
                {
                    // prefix is bounded only on an ascending string (as for queries); descending refuses it.
                    var plans = !(box == "reversed" && where is PrefixMatch);
                    yield return [$"{box} {op} {field} where {name}", box, op, field, where, plans];
                }
            }
        }

        // A2 and A3: equality on the fields before the aggregate field in a compound.
        var compound = new (string Name, string Field, Predicate Where)[]
        {
            ("age where active", "age", Eq("active", Flag(true))),
            ("age where inactive", "age", Eq("active", Flag(false))),
            ("born (descending) where active", "born", Eq("active", Flag(true))),
            ("tags where active", "tags", Eq("active", Flag(true))),
            ("age where active and 10 <= age < 50", "age", All(Eq("active", Flag(true)), new Compare("age", CompareOp.Gte, Num(10)), new Compare("age", CompareOp.Lt, Num(50)))),
            ("born where active and born > 2019", "born", All(Eq("active", Flag(false)), new Compare("born", CompareOp.Gt, At(2019)))),
        };
        foreach (var (name, field, where) in compound)
        {
            foreach (var op in ops)
            {
                yield return [$"articles {op} {name}", "articles", op, field, where, true];
            }
        }

        // Unique indexes: the id is in the value, each entry one document.
        foreach (var op in ops)
        {
            yield return [$"codes {op} code (unique)", "codes", op, "code", null!, true];
            yield return [$"codes {op} kind", "codes", op, "kind", null!, true];
        }

        // § 7.4 refusals: defined, and no single index serves them.
        yield return ["no (active, name)", "articles", AggregateOp.GroupBy, "name", Eq("active", Flag(true)), false];
        yield return ["no (name, age)", "articles", AggregateOp.GroupBy, "age", Eq("name", Text("Carl")), false];
        yield return ["array filtered by its own element", "articles", AggregateOp.GroupBy, "tags", new ArrayContains("tags", Text("red")), false];
        yield return ["min of array filtered by its own element", "articles", AggregateOp.Min, "tags", Eq("tags", Text("red")), false];
        yield return ["any", "articles", AggregateOp.GroupBy, "age", new Composition(CompositionKind.Any, [Eq("active", Flag(true)), Eq("name", Text("Carl"))]), false];
        yield return ["range on the prefix field", "articles", AggregateOp.GroupBy, "age", new Compare("active", CompareOp.Gt, Flag(false)), false];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Every_aggregate_answers_as_the_algebra_defines(string name, string box, AggregateOp op, string field, Predicate? where, bool mustPlan)
    {
        var query = new AggregateQuery(op, field, where, box);
        var outcome = AggregatePlanner.Build(query, _catalog.Snapshot());
        if (!mustPlan)
        {
            outcome.Should().BeOfType<AggregateRefusal>($"'{name}' has no single-index plan (algebra § 7.4)");
            _output.WriteLine($"{name}: refused, {((AggregateRefusal)outcome).Remedy}");
            return;
        }

        outcome.Should().BeOfType<AggregatePlan>($"'{name}' must plan");
        var plan = (AggregatePlan)outcome;
        var (documents, fields) = box == "codes" ? (_codes, CodeFields) : (_documents, Fields);
        var expected = ReferenceEvaluator.Aggregate(query, documents, fields, IdKind.Long);

        await using var snapshot = _database.BeginQuery();
        var answer = await AggregateExecutor.RunAsync(
            plan, ExecutionHost.IdSpec, snapshot.Read(_catalog.Snapshot().Box(plan.Index.Box).BoxId), maxGroups: 10_000, maxEntries: 1_000_000, CancellationToken.None);

        if (op is AggregateOp.Min or AggregateOp.Max)
        {
            Plain(answer.Value).Should().Be(Plain(expected.Value), $"'{name}' ({plan.Rule} over {plan.Index.Name})");
        }
        else
        {
            var got = answer.Groups.Select(g => (Plain(g.Key), op == AggregateOp.GroupBy ? g.Count : 0)).ToList();
            var want = expected.Groups.Select(g => (Plain(g.Key), op == AggregateOp.GroupBy ? g.Count : 0)).ToList();
            got.Should().Equal(want, $"'{name}' ({plan.Rule} over {plan.Index.Name}) must give § 7.3's groups in order");
        }

        _output.WriteLine($"{name}: {plan.Rule} over {plan.Index.Name}, {expected.Groups.Count} groups, as defined");
    }

    [Fact]
    public async Task Crossing_a_limit_refuses_and_returns_nothing()
    {
        var plan = (AggregatePlan)AggregatePlanner.Build(new AggregateQuery(AggregateOp.GroupBy, "age", null, "articles"), _catalog.Snapshot());
        await using var snapshot = _database.BeginQuery();

        var entries = async () => await AggregateExecutor.RunAsync(plan, ExecutionHost.IdSpec, snapshot.Read(_catalog.Snapshot().Box(plan.Index.Box).BoxId), 10_000, maxEntries: 10, CancellationToken.None);
        (await entries.Should().ThrowAsync<AggregateLimitExceededException>()).Which.Kind.Should().Be(AggregateLimitKind.Entries);

        var groups = async () => await AggregateExecutor.RunAsync(plan, ExecutionHost.IdSpec, snapshot.Read(_catalog.Snapshot().Box(plan.Index.Box).BoxId), maxGroups: 3, 1_000_000, CancellationToken.None);
        (await groups.Should().ThrowAsync<AggregateLimitExceededException>()).Which.Kind.Should().Be(AggregateLimitKind.Groups);

        var distinct = (AggregatePlan)AggregatePlanner.Build(new AggregateQuery(AggregateOp.Distinct, "age", null, "articles"), _catalog.Snapshot());
        var distinctGroups = async () => await AggregateExecutor.RunAsync(distinct, ExecutionHost.IdSpec, snapshot.Read(_catalog.Snapshot().Box(plan.Index.Box).BoxId), maxGroups: 3, 1_000_000, CancellationToken.None);
        await distinctGroups.Should().ThrowAsync<AggregateLimitExceededException>();
    }

    [Fact]
    public void A_field_in_no_relation_is_ill_typed()
    {
        var outcome = AggregatePlanner.Build(new AggregateQuery(AggregateOp.GroupBy, "colour", null, "articles"), _catalog.Snapshot());
        outcome.Should().BeOfType<AggregateRefusal>().Which.IllTyped.Should().BeTrue();
    }

    /// <summary>One spelling for both sides: evaluator values and executor slot values.</summary>
    private static string? Plain(object? value) => value switch
    {
        null => null,
        TypedValue.StringValue s => s.Value,
        TypedValue.DecimalValue d => d.Value.ToString("G29", CultureInfo.InvariantCulture),
        TypedValue.BoolValue b => b.Value ? "true" : "false",
        TypedValue.DateTimeValue t => t.Value.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
        string s => s,
        decimal d => d.ToString("G29", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        DateTime t => t.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static FieldSpec Spec(DeclaredField field) => new(
        field.Kind switch
        {
            FieldKind.Number => FieldType.Decimal,
            FieldKind.Boolean => FieldType.Bool,
            FieldKind.Timestamp => FieldType.DateTime,
            _ => FieldType.String,
        },
        FoldInvariant: field.IgnoreCase,
        Path: field.Path,
        IsArray: field.IsArray);

    /// <summary>Every field in every state of § 2, non-ASCII text, a string past 255 bytes, 20 and 20.0, duplicate tags.</summary>
    private static string Generate(Random random, int id)
    {
        string[] names = ["Ärla", "Bjørn", "Carl", "Åsa", "bob", "Łucja", new string('x', 260) + "tail" + id.ToString(CultureInfo.InvariantCulture)];
        string[] tags = ["red", "blue", "green"];
        var parts = new List<string>();
        Add(parts, random, "name", () => Quote(names[random.Next(names.Length)]));
        Add(parts, random, "nick", () => Quote(random.Next(2) == 0 ? names[random.Next(names.Length - 1)].ToUpperInvariant() : names[random.Next(names.Length - 1)]));
        Add(parts, random, "age", () => random.Next(5) switch
        {
            0 => "20.0",
            1 => "20",
            _ => (random.Next(-20, 80) + (random.Next(4) == 0 ? 0.5m : 0)).ToString(CultureInfo.InvariantCulture),
        });
        Add(parts, random, "active", () => random.Next(2) == 0 ? "true" : "false");
        Add(parts, random, "born", () => Quote(new DateTime(2015 + random.Next(10), 1 + random.Next(12), 1 + random.Next(28), 0, 0, 0, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture)));
        switch (random.Next(4))
        {
            case 0: break;
            case 1: parts.Add("\"tags\":[]"); break;
            default:
                parts.Add("\"tags\":[" + string.Join(",", Enumerable.Range(0, 1 + random.Next(4)).Select(_ => Quote(tags[random.Next(tags.Length)]))) + "]");
                break;
        }

        switch (random.Next(4))
        {
            case 0: break;
            case 1: parts.Add("\"items\":[]"); break;
            case 2: parts.Add("\"items\":[{\"qty\":1}]"); break;
            default:
                parts.Add("\"items\":[" + string.Join(",", Enumerable.Range(0, 1 + random.Next(3)).Select(_ => "{\"sku\":" + Quote("S" + random.Next(4).ToString(CultureInfo.InvariantCulture)) + "}")) + "]");
                break;
        }

        return "{" + string.Join(",", parts) + "}";
    }

    private static void Add(List<string> parts, Random random, string name, Func<string> value)
    {
        var roll = random.Next(8);
        if (roll < 2)
        {
            return;
        }

        parts.Add("\"" + name + "\":" + (roll == 2 ? "null" : value()));
    }

    private static string Quote(string text) => JsonSerializer.Serialize(text);
}

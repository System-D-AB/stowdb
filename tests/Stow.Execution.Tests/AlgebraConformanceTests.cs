using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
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
using AlgebraDirection = Stow.Algebra.SortDirection;
using SortKey = Stow.Algebra.SortKey;

namespace Stow.Execution.Tests;

/// <summary>
/// 229 Q4 and Q5, algebra.md § 6. Documents covering every state of § 2 and every declared type are
/// written through the real write path; every query is planned and executed and compared with the
/// reference evaluator, the whole result and every page. A plan may refuse (algebra § 5): a refusal is
/// reported, never compared. An answer that differs from the definition fails.
/// </summary>
public sealed class AlgebraConformanceTests : IAsyncLifetime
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
        // Spec 011: a path that differs from "name" only in case is another field, and a Guid is one value in every spelling.
        new("Name", FieldKind.String),
        new("ref", FieldKind.Guid),
    ];

    private static readonly Guid[] Refs =
    [
        Guid.Parse("01920000-0000-7000-8000-000000000001"), Guid.Parse("01920000-0000-7000-8000-0000000000a2"),
        Guid.Parse("7fffffff-0000-7000-8000-000000000003"), Guid.Parse("ffffffff-0000-7000-8000-000000000004"),
    ];

    private readonly ITestOutputHelper _output;
    private readonly QueryExecutor _executor = new();
    private readonly List<ReferenceDocument> _documents = new();
    private string _path = "";
    private TestDatabase _database = null!;
    private StowCatalog _catalog = null!;

    public AlgebraConformanceTests(ITestOutputHelper output) => _output = output;

    public async Task InitializeAsync()
    {
        _path = ExecutionHost.NewPath();
        _database = TestDatabase.Open(_path);
        _catalog = ExecutionHost.Articles();
        foreach (var field in Fields)
        {
            var exact = field.Path == field.Path.ToLowerInvariant() ? "" : "_upper";
            _catalog.DeclareIndex("by_" + field.Path.Replace("[].", "_", StringComparison.Ordinal) + exact, "articles", [Spec(field)]);
        }

        // 229 G4/G5: compound indexes. Equality then a range on the next component, ascending and
        // descending; and an array component matched by contains.
        _catalog.DeclareIndex("active_age", "articles", [Spec(Fields[3]), Spec(Fields[2])]);
        _catalog.DeclareIndex("active_born_desc", "articles", [Spec(Fields[3]), Spec(Fields[4]) with { Direction = Stow.Layout.Encoding.SortDirection.Descending }]);
        _catalog.DeclareIndex("active_tags", "articles", [Spec(Fields[3]), Spec(Fields[5])]);

        var writer = new DocumentWriter(_database.Kernel, _database.Bind(_catalog));
        var random = new Random(229);
        for (var id = 1; id <= 240; id++)
        {
            var body = Generate(random, id);
            await writer.SaveAsync("articles", new SaveDocumentRequest(id.ToString(CultureInfo.InvariantCulture), body), CancellationToken.None);
            _documents.Add(new ReferenceDocument(id.ToString(CultureInfo.InvariantCulture), body));
        }
    }

    public async Task DisposeAsync()
    {
        await _database.DisposeAsync();
        ExecutionHost.Delete(_path);
    }

    public static IEnumerable<object[]> Queries()
    {
        var predicates = new (string Name, Predicate Where)[]
        {
            ("name eq", new Compare("name", CompareOp.Eq, new AlgebraValue.String("Ärla"))),
            ("nick eq folds", new Compare("nick", CompareOp.Eq, new AlgebraValue.String("ÄRLA"))),
            ("name prefix", new PrefixMatch("name", "B")),
            ("nick prefix folds", new PrefixMatch("nick", "BJ")),
            ("age gt", new Compare("age", CompareOp.Gt, new AlgebraValue.Decimal(40))),
            ("age lte negative", new Compare("age", CompareOp.Lte, new AlgebraValue.Decimal(-1))),
            ("age in", new InList("age", [new AlgebraValue.Decimal(10), new AlgebraValue.Decimal(20.5m)])),
            ("active eq", new Compare("active", CompareOp.Eq, new AlgebraValue.Bool(true))),
            ("born gte", new Compare("born", CompareOp.Gte, new AlgebraValue.DateTime(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)))),
            ("name exists", new Exists("name", true)),
            ("name not exists", new Exists("name", false)),
            ("age exists (null is present)", new Exists("age", true)),
            ("tags exists ([] is present)", new Exists("tags", true)),
            ("tags not exists", new Exists("tags", false)),
            ("tags contains", new ArrayContains("tags", new AlgebraValue.String("red"))),
            ("tags eq means contains", new Compare("tags", CompareOp.Eq, new AlgebraValue.String("blue"))),
            ("sku contains", new ArrayContains("items[].sku", new AlgebraValue.String("S2"))),
            ("sku exists", new Exists("items[].sku", true)),
            ("ids", new IdList([new AlgebraValue.Long(3), new AlgebraValue.Long(77), new AlgebraValue.Long(999)])),
            ("all", new Composition(CompositionKind.All, [new Compare("active", CompareOp.Eq, new AlgebraValue.Bool(true)), new Compare("age", CompareOp.Gt, new AlgebraValue.Decimal(30))])),
            ("eq then two-sided range", new Composition(CompositionKind.All, [new Compare("active", CompareOp.Eq, new AlgebraValue.Bool(true)), new Compare("age", CompareOp.Gte, new AlgebraValue.Decimal(10)), new Compare("age", CompareOp.Lt, new AlgebraValue.Decimal(50))])),
            ("eq then range, descending tail", new Composition(CompositionKind.All, [new Compare("active", CompareOp.Eq, new AlgebraValue.Bool(false)), new Compare("born", CompareOp.Gt, new AlgebraValue.DateTime(new DateTime(2019, 6, 1, 0, 0, 0, DateTimeKind.Utc)))])),
            ("eq then range, descending tail, upper", new Composition(CompositionKind.All, [new Compare("active", CompareOp.Eq, new AlgebraValue.Bool(true)), new Compare("born", CompareOp.Lte, new AlgebraValue.DateTime(new DateTime(2018, 1, 1, 0, 0, 0, DateTimeKind.Utc)))])),
            ("eq then array contains", new Composition(CompositionKind.All, [new Compare("active", CompareOp.Eq, new AlgebraValue.Bool(true)), new ArrayContains("tags", new AlgebraValue.String("green"))])),
            ("any", new Composition(CompositionKind.Any, [new ArrayContains("tags", new AlgebraValue.String("red")), new Compare("name", CompareOp.Eq, new AlgebraValue.String("Carl"))])),
            ("Name eq is not name", new Compare("Name", CompareOp.Eq, new AlgebraValue.String("Ärla"))),
            ("Name exists", new Exists("Name", true)),
            ("ref eq, any spelling", new Compare("ref", CompareOp.Eq, new AlgebraValue.Guid(Refs[1]))),
            ("ref gte by bytes", new Compare("ref", CompareOp.Gte, new AlgebraValue.Guid(Refs[2]))),
            ("ref in", new InList("ref", [new AlgebraValue.Guid(Refs[0]), new AlgebraValue.Guid(Refs[3])])),
            ("born eq, an instant written with an offset", new Compare("born", CompareOp.Eq, new AlgebraValue.DateTime(new DateTime(2020, 3, 3, 10, 0, 0, DateTimeKind.Utc)))),
        };

        foreach (var (name, where) in predicates)
        {
            yield return [name, where, null!];
        }

        yield return ["all, sort id desc", null!, new SortKey("id", AlgebraDirection.Descending)];
        yield return ["age gt, sort age asc", new Compare("age", CompareOp.Gt, new AlgebraValue.Decimal(0)), new SortKey("age", AlgebraDirection.Ascending)];
        yield return ["sort name desc", null!, new SortKey("name", AlgebraDirection.Descending)];
        yield return ["sort born asc", null!, new SortKey("born", AlgebraDirection.Ascending)];
        yield return ["sort ref asc", null!, new SortKey("ref", AlgebraDirection.Ascending)];
    }

    [Theory]
    [MemberData(nameof(Queries))]
    public async Task Every_plan_answers_as_the_algebra_defines(string name, Predicate? where, SortKey? sort)
    {
        var expected = ReferenceEvaluator.Answer(new AlgebraQuery(where, sort, 0, null, Box: "articles"), _documents, Fields, IdKind.Long);
        var outcome = AlgebraPlanner.Build(new AlgebraQuery(where, sort, 0, null, Box: "articles"), _catalog.Snapshot());
        if (outcome is RefusedQuery refused)
        {
            // algebra § 5: a refusal never changes meaning. Reported, so the gap is visible, and not compared.
            _output.WriteLine($"{name}: no plan ({refused.Message}); the definition answers {expected.Count} documents");
            return;
        }

        var whole = await Run((PlannedQuery)outcome);
        var missing = expected.Except(whole).ToList();
        var extra = whole.Except(expected).ToList();
        if (missing.Count > 0 || extra.Count > 0 || !whole.SequenceEqual(expected))
        {
            _output.WriteLine(
                $"{name}: plan {PlanText.Explain(((PlannedQuery)outcome).Root)}; {missing.Count} missing, {extra.Count} extra, " +
                $"{(missing.Count == 0 && extra.Count == 0 ? "same documents, different order" : "different documents")}; " +
                $"missing [{string.Join(",", missing.Take(8))}] extra [{string.Join(",", extra.Take(8))}] first got [{string.Join(",", whole.Take(8))}] first expected [{string.Join(",", expected.Take(8))}]");
        }

        whole.Should().BeEquivalentTo(expected, $"'{name}' must return exactly the documents algebra.md § 3 defines");
        whole.Should().Equal(expected, $"'{name}' must return them in the order algebra § 3 defines");

        // Every page is the matching slice, continued from the position of the page before's last row:
        // its id in id order, its (sort key, id) under a field sort (algebra § 3, R12.6).
        var pages = new List<string>();
        string? after = null;
        while (true)
        {
            var next = AlgebraPlanner.Build(new AlgebraQuery(where, sort, 7, after, Box: "articles"), _catalog.Snapshot());
            next.Should().BeOfType<PlannedQuery>($"'{name}' planned unpaged, so it must plan with a continuation too");
            var page = await Run((PlannedQuery)next);
            pages.AddRange(page);
            if (page.Count < 7)
            {
                break;
            }

            var lastId = new TypedValue.LongValue(long.Parse(page[^1], CultureInfo.InvariantCulture));
            var key = SortPosition.IsIdOrder(sort)
                ? null
                : SortPosition.KeyOf(Encoding.UTF8.GetBytes(_documents.Single(d => d.Id == page[^1]).Body), sort!.Path, _catalog.Snapshot().Box("articles"), _catalog.Snapshot());
            after = SortPosition.Token(sort, lastId, key);
        }

        pages.Should().Equal(expected, $"'{name}' paged by 7 must equal the definition's order");
        _output.WriteLine($"{name}: {whole.Count} documents, as defined; plan {PlanText.Explain(((PlannedQuery)outcome).Root)}");
    }

    /// <summary>229 Q5: the extractor writes exactly the states and values algebra § 2 defines.</summary>
    [Fact]
    public void The_extractor_writes_what_section_3_2_defines()
    {
        var indexes = _catalog.Snapshot().IndexesOf("articles").ToList();
        foreach (var document in _documents)
        {
            var entries = DocumentExtractor.Extract(Encoding.UTF8.GetBytes(document.Body), indexes);
            using var json = JsonDocument.Parse(document.Body);
            foreach (var field in Fields)
            {
                var index = indexes.Single(i => i.Key.Count == 1 && i.Key[0].Path == field.Path);
                var expected = ReferenceEvaluator.ValueOf(json.RootElement, field);
                var written = entries[index.Name].Select(e => e.Key[0]).ToList();
                switch (expected.State)
                {
                    case FieldState.Absent:
                        written.Should().Equal([TypedValue.Absent], $"{document.Id}.{field.Path}");
                        break;
                    case FieldState.Null:
                        written.Should().Equal([TypedValue.Null], $"{document.Id}.{field.Path}");
                        break;
                    case FieldState.Empty:
                        written.Should().Equal([TypedValue.Empty], $"{document.Id}.{field.Path}");
                        break;
                    default:
                        written.Select(v => Plain(v, field)).Should().BeEquivalentTo(
                            expected.Values.Select(v => Plain(v, field)), $"{document.Id}.{field.Path}");
                        break;
                }
            }
        }
    }

    private async Task<List<string>> Run(PlannedQuery plan)
    {
        var rows = await ExecutionHost.Collect(_executor.Execute(plan, _catalog.Snapshot(), ExecutionHost.Open(_database), CancellationToken.None));
        return rows.Select(r => ((TypedValue.LongValue)r.Id).Value.ToString(CultureInfo.InvariantCulture)).ToList();
    }

    private static string Plain(object value, DeclaredField field) => value switch
    {
        TypedValue.StringValue s => s.Value,
        TypedValue.DecimalValue d => d.Value.ToString(CultureInfo.InvariantCulture),
        TypedValue.BoolValue b => b.Value ? "true" : "false",
        TypedValue.DateTimeValue t => t.Value.Ticks.ToString(CultureInfo.InvariantCulture),
        string s => s,
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        DateTime t => t.Ticks.ToString(CultureInfo.InvariantCulture),
        TypedValue.GuidValue g => g.Value.ToString("N"),
        Guid g => g.ToString("N"),
        _ => value.ToString() ?? "",
    };

    private static FieldSpec Spec(DeclaredField field) => new(
        field.Kind switch
        {
            FieldKind.Number => FieldType.Decimal,
            FieldKind.Boolean => FieldType.Bool,
            FieldKind.Timestamp => FieldType.DateTime,
            FieldKind.Guid => FieldType.Guid,
            _ => FieldType.String,
        },
        FoldInvariant: field.IgnoreCase,
        Path: field.Path,
        IsArray: field.IsArray);

    /// <summary>Every field in every state of § 2, with non-ASCII text and a string longer than 255 bytes.</summary>
    private static string Generate(Random random, int id)
    {
        string[] names = ["Ärla", "Bjørn", "Carl", "Åsa", "bob", "Łucja", new string('x', 260) + "tail" + id.ToString(CultureInfo.InvariantCulture)];
        string[] tags = ["red", "blue", "green"];
        var parts = new List<string>();
        Add(parts, random, "name", () => Quote(names[random.Next(names.Length)]));
        Add(parts, random, "nick", () => Quote(names[random.Next(names.Length - 1)].ToUpperInvariant()));
        Add(parts, random, "age", () => (random.Next(-20, 80) + (random.Next(4) == 0 ? 0.5m : 0)).ToString(CultureInfo.InvariantCulture));
        Add(parts, random, "active", () => random.Next(2) == 0 ? "true" : "false");
        Add(parts, random, "born", () => random.Next(6) == 0
            ? Quote(id % 2 == 0 ? "2020-03-03T12:00:00+02:00" : "2020-03-03T10:00:00Z")   // one instant, two spellings
            : Quote(new DateTime(2015 + random.Next(10), 1 + random.Next(12), 1 + random.Next(28), 0, 0, 0, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture)));
        Add(parts, random, "Name", () => Quote(names[random.Next(names.Length)].ToLowerInvariant()));
        Add(parts, random, "ref", () =>
        {
            var g = Refs[random.Next(Refs.Length)];
            return Quote(random.Next(3) switch { 0 => g.ToString("N"), 1 => g.ToString("D").ToUpperInvariant(), _ => g.ToString("B") });
        });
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
                parts.Add("\"items\":[" + string.Join(",", Enumerable.Range(0, 1 + random.Next(3)).Select(i => "{\"sku\":" + Quote("S" + random.Next(4).ToString(CultureInfo.InvariantCulture)) + "}")) + "]");
                break;
        }

        return "{" + string.Join(",", parts) + "}";
    }

    /// <summary>A scalar field: absent a quarter of the time, null an eighth, otherwise a value.</summary>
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

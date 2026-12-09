using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Algebra.Reference;
using Stow.Engine;
using Stow.Server.Local;
using Stow.Server.Protocol;
using Xunit;
using A = Stow.Algebra;

namespace Stow.Server.IntegrationTests.Spec017;

/// <summary>
/// Spec 017 R6.1 (algebra.md § 3, § 6): a byte-bounded page is a non-empty prefix of what the reference evaluator
/// answers from the same position, and the pages together are the evaluator's answer. In id order and under a field
/// sort, ascending and descending, with and without a projection.
///
/// <para>The engine is called directly, so the byte budget can be made small enough to cut every page. Each query is
/// written twice: as the wire grammar the engine takes, and as the algebra the evaluator takes. The evaluator reads
/// only the documents and the declared fields.</para>
/// </summary>
public sealed class PagesEqualTheAlgebraTests : IAsyncLifetime
{
    private const string Box = "pages";
    private const int Count = 150;
    private static string Url => $"/v2/dbs/default/boxes/{Box}";
    private static StringContent J(string s) => new(s, Encoding.UTF8, "application/json");
    private static string Id(int n) => $"01920000000070008000{n:x12}";

    private static readonly DeclaredField[] Fields =
    [
        new("status", FieldKind.String),
        new("total", FieldKind.Number),
        new("score", FieldKind.Number),
    ];

    private static readonly string[] Statuses = ["paid", "shipped", "refunded"];

    private StowLocal _server = null!;
    private HttpClient _client = null!;
    private IStowDatabase _database = null!;
    private readonly List<ReferenceDocument> _documents = new();

    public async Task InitializeAsync()
    {
        _server = await StowLocal.StartAsync();
        _client = _server.CreateClient();
        (await _client.PostAsync("/v2/dbs/default/boxes", J($$"""{"name":"{{Box}}"}"""))).EnsureSuccessStatusCode();
        (await _client.PostAsync($"{Url}/indexes", J("""{"name":"ix_status","fields":[{"path":"status","type":"string"}]}"""))).EnsureSuccessStatusCode();
        (await _client.PostAsync($"{Url}/indexes", J("""{"name":"ix_total","fields":[{"path":"total","type":"number"}]}"""))).EnsureSuccessStatusCode();
        (await _client.PostAsync($"{Url}/indexes", J("""{"name":"ix_score_desc","direction":"desc","fields":[{"path":"score","type":"number"}]}"""))).EnsureSuccessStatusCode();

        // Bodies of very different sizes, so a byte budget cuts pages at uneven places; totals repeat, so a sort has
        // ties; some documents have no total or a null one, the one rank that sorts before every value.
        var random = new Random(17);
        for (var n = 1; n <= Count; n++)
        {
            var parts = new List<string> { $"\"status\":\"{Statuses[random.Next(Statuses.Length)]}\"" };
            switch (random.Next(8))
            {
                case 0: break;
                case 1: parts.Add("\"total\":null"); break;
                default: parts.Add("\"total\":" + (random.Next(1, 12) * 50).ToString(CultureInfo.InvariantCulture)); break;
            }

            parts.Add("\"score\":" + random.Next(0, 20).ToString(CultureInfo.InvariantCulture));
            parts.Add("\"pad\":\"" + new string('p', random.Next(0, 800)) + "\"");
            var body = "{" + string.Join(",", parts) + "}";
            (await _client.PutAsync($"{Url}/documents/{Id(n)}", J(body))).EnsureSuccessStatusCode();
            _documents.Add(new ReferenceDocument(Id(n), body));
        }

        _database = await _server.Engine.OpenDatabaseAsync("default", CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_server is not null) await _server.DisposeAsync();
    }

    private static A.Compare Eq(string path, string value) => new(path, A.CompareOp.Eq, new A.AlgebraValue.String(value));
    private static A.Compare Number(string path, A.CompareOp op, decimal value) => new(path, op, new A.AlgebraValue.Decimal(value));

    public static IEnumerable<object[]> Queries() =>
    [
        ["id order", "{}", null, null],
        ["id order, projected", """{"select":["status","total"]}""", null, null],
        ["id descending", """{"sort":[{"id":"desc"}]}""", null, new A.SortKey("id", A.SortDirection.Descending)],
        ["status eq", """{"where":{"status":"paid"}}""", Eq("status", "paid"), null],
        ["status in", """{"where":{"status":{"in":["paid","refunded"]}}}""",
            new A.InList("status", [new A.AlgebraValue.String("paid"), new A.AlgebraValue.String("refunded")]), null],
        ["total range", """{"where":{"total":{"gte":200,"lt":450}}}""",
            new A.Composition(A.CompositionKind.All, [Number("total", A.CompareOp.Gte, 200), Number("total", A.CompareOp.Lt, 450)]), null],
        ["any", """{"where":{"any":[{"status":"shipped"},{"total":100}]}}""",
            new A.Composition(A.CompositionKind.Any, [Eq("status", "shipped"), Number("total", A.CompareOp.Eq, 100)]), null],
        ["sort total ascending", """{"sort":[{"total":"asc"}]}""", null, new A.SortKey("total", A.SortDirection.Ascending)],
        ["sort score descending", """{"sort":[{"score":"desc"}]}""", null, new A.SortKey("score", A.SortDirection.Descending)],
        ["sort total ascending, projected", """{"sort":[{"total":"asc"}],"select":["total"]}""", null, new A.SortKey("total", A.SortDirection.Ascending)],
    ];

    [Theory]
    [MemberData(nameof(Queries))]
    public async Task Every_page_is_a_prefix_of_the_definition_and_the_pages_are_the_definition(
        string name, string wire, A.Predicate where, A.SortKey sort)
    {
        var expected = ReferenceEvaluator.Answer(new A.AlgebraQuery(where, sort, 0, null, Box: Box), _documents, Fields, IdKind.Guid);
        expected.Should().NotBeEmpty($"'{name}' must select something, or it proves nothing");

        // One page with room for everything: the answer itself, and the written length of every document in it.
        var whole = await _database.ExecuteQueryAsync(Box, QueryParser.Parse(wire) with { Take = 1000 }, int.MaxValue);
        whole.Items.Select(i => i.Id).Should().Equal(expected, $"'{name}' unbounded must be what algebra.md § 3 defines");
        whole.ContinuationToken.Should().BeNullOrEmpty($"'{name}' fits one page, so nothing follows");
        var lengths = whole.Items.Select(i => i.Body.Length).ToList();

        foreach (var (take, budget) in new[] { (7, int.MaxValue), (7, 1500), (1000, 1500), (1000, 1), (3, 400) })
        {
            var because = $"'{name}' with take {take} and {budget} bytes a page";
            var read = 0;
            string after = null;
            while (true)
            {
                var page = await _database.ExecuteQueryAsync(Box, QueryParser.Parse(wire) with { Take = take, After = after }, budget);
                AssertPrefix(page, expected, lengths, read, take, budget, because);
                read += page.Items.Count;
                after = page.ContinuationToken;
                if (string.IsNullOrEmpty(after))
                {
                    break;
                }
            }

            read.Should().Be(expected.Count, $"{because}: the pages together are the whole answer");
        }
    }

    [Fact]
    public async Task The_document_list_pages_the_same_way()
    {
        var expected = ReferenceEvaluator.Answer(new A.AlgebraQuery(null, null, 0, null, Box: Box), _documents, Fields, IdKind.Guid);
        var whole = await _database.ScanDocumentsAsync(Box, 1000, int.MaxValue);
        whole.Items.Select(i => i.Id).Should().Equal(expected);
        whole.ContinuationToken.Should().BeNullOrEmpty();
        var lengths = whole.Items.Select(i => i.Body.Length).ToList();

        foreach (var (take, budget) in new[] { (7, int.MaxValue), (7, 1500), (1000, 1500), (1000, 1), (3, 400) })
        {
            var because = $"the document list with take {take} and {budget} bytes a page";
            var read = 0;
            string after = null;
            while (true)
            {
                var page = await _database.ScanDocumentsAsync(Box, take, budget, after);
                AssertPrefix(page, expected, lengths, read, take, budget, because);
                read += page.Items.Count;
                after = page.ContinuationToken;
                if (string.IsNullOrEmpty(after))
                {
                    break;
                }
            }

            read.Should().Be(expected.Count, $"{because}: the pages together are the whole stow_box");
        }
    }

    /// <summary>
    /// One page against the definition, from the position <paramref name="read"/> documents in: the same documents in
    /// the same order; never empty; within <c>take</c> and within the budget unless it is one document; as long as
    /// the two bounds allow; and a continuation exactly when something follows.
    /// </summary>
    private static void AssertPrefix(
        QueryResult page, IReadOnlyList<string> expected, IReadOnlyList<int> lengths, int read, int take, int budget, string because)
    {
        var count = page.Items.Count;
        count.Should().BeGreaterThan(0, $"{because}: a page is never empty while documents remain (position {read})");
        count.Should().BeLessThanOrEqualTo(take, because);
        page.Items.Select(i => i.Id).Should().Equal(expected.Skip(read).Take(count), $"{because}: the page at position {read} is a prefix of the definition");

        long bytes = page.Items.Sum(i => (long)i.Body.Length);
        if (count > 1)
        {
            bytes.Should().BeLessThanOrEqualTo(budget, $"{because}: only a single document may exceed the budget");
        }

        var follows = read + count < expected.Count;
        string.IsNullOrEmpty(page.ContinuationToken).Should().Be(!follows, $"{because}: a continuation exactly when a document follows (position {read})");
        if (follows && count < take)
        {
            (bytes + lengths[read + count]).Should().BeGreaterThan(budget, $"{because}: a page shorter than take stopped because the next document did not fit");
        }
    }
}

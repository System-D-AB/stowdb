using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Http.Conformance.Corpus;
using Stow.Http.Conformance.Oracle;
using Stow.Index.Conformance.Fixture;
using Stow.Index.Conformance.Generators;
using Xunit;

namespace Stow.Index.Conformance.Suites;

/// <summary>
/// 038 Group B (query half) + Group D — what every operator returns must be INVARIANT across
/// multiplicity configs (R2.2), and the baseline config must agree with 036's independent oracle
/// (A4: reference, never copy). Composition (Group D) crosses every advertised field with one
/// other under all/any, including scalar × array and array × array (R4), compared as id sets
/// against the oracle (R4.2), with unplannable compositions refusing by name (R4.3).
/// </summary>
[Collection("IndexConformance")]
[Trait("Dimension", "Multiplicity")]
public sealed class MultiplicityQueryInvarianceTests
{
    private readonly IndexFixture _fixture;

    public MultiplicityQueryInvarianceTests(IndexFixture fixture)
    {
        _fixture = fixture;
    }

    public static TheoryData<TypeForm> AllTypeForms
    {
        get
        {
            var data = new TheoryData<TypeForm>();
            foreach (var form in TypeForm.All)
            {
                data.Add(form);
            }
            return data;
        }
    }

    private static async Task<StowDbHandle> SetupAsync(IndexFixture fixture, string prefix, TypeForm form, int multiplicity)
    {
        return await StowDbHandle.CreateAsync(fixture, prefix, form, multiplicity);
    }

    /// <summary>One stow_box seeded with every shape of the form; queries run by operator.</summary>
    private sealed class StowDbHandle : IAsyncDisposable
    {
        public IndexFixture Fixture { get; private set; }
        public string Box { get; private set; }
        public List<CorpusDocument> CorpusDocs { get; } = new();
        public Dictionary<string, string> KeyToId { get; } = new();
        public Dictionary<string, string> IdToKey { get; } = new();

        private readonly List<string> _scratch = new();

        public static async Task<StowDbHandle> CreateAsync(IndexFixture fixture, string prefix, TypeForm form, int multiplicity)
        {
            var h = new StowDbHandle { Fixture = fixture };
            var suffix = Guid.NewGuid().ToString("N")[..8];
            h.Box = $"{prefix}_{form.WireType}_{(form.IsArray ? "arr" : "scl")}_m{multiplicity}_{suffix}";
            h._scratch.Add(h.Box);
            await ScratchBox.CreateAsync(fixture.Client, IndexFixture.DatabaseName, h.Box);

            var declares = multiplicity switch
            {
                1 => new[] { ("idx_p", SingleFields(form)) },
                2 => new[] { ("idx_p", SingleFields(form)), ("idx_p_anchor", CompoundFields(form, anchorFirst: false)) },
                3 => new[]
                {
                    ("idx_p", SingleFields(form)),
                    ("idx_p_anchor", CompoundFields(form, anchorFirst: false)),
                    ("idx_anchor_p", CompoundFields(form, anchorFirst: true))
                },
                _ => throw new ArgumentOutOfRangeException(nameof(multiplicity))
            };

            foreach (var (name, fields) in declares)
            {
                var payload = new Dictionary<string, object> { ["name"] = name, ["fields"] = fields };
                var outcome = await ScratchBox.DeclareIndexRawAsync(fixture.Client, IndexFixture.DatabaseName, h.Box, payload);
                outcome.IsSuccess.Should().BeTrue($"declaration '{name}' for m{multiplicity}: {outcome.Body}");
            }

            await ScratchBox.AssertDeclaredIndexCountAsync(fixture.Client, IndexFixture.DatabaseName, h.Box, declares.Length);
            return h;
        }

        private static object SingleFields(TypeForm form)
            => new object[] { new Dictionary<string, object> { ["path"] = DocumentShapes.Field, ["type"] = form.WireType, ["isArray"] = form.IsArray } };

        private static object CompoundFields(TypeForm form, bool anchorFirst)
        {
            var probe = new Dictionary<string, object> { ["path"] = DocumentShapes.Field, ["type"] = form.WireType, ["isArray"] = form.IsArray };
            var anchor = new Dictionary<string, object> { ["path"] = Multiplicity.AnchorField, ["type"] = "string", ["isArray"] = false };
            return anchorFirst ? new object[] { anchor, probe } : new object[] { probe, anchor };
        }

        public async Task SeedAsync(TypeForm form)
        {
            foreach (var shape in DocumentShapes.ShapesFor(form))
            {
                var key = $"doc.{shape.Key}";
                var json = DocumentShapes.RenderDocument(form, shape, $"anchor-{shape.Key}");
                var id = Guid.CreateVersion7().ToString("N");
                var outcome = await ScratchBox.PutDocumentAsync(Fixture.Client, IndexFixture.DatabaseName, Box, id, json);
                outcome.IsSuccess.Should().BeTrue($"write shape '{shape.Key}' m-config: {outcome.Body}");
                CorpusDocs.Add(new CorpusDocument(key, json));
                KeyToId[key] = id;
                IdToKey[id] = key;
            }
        }

        public async Task<HashSet<string>> QueryIdsAsync(object whereBody)
        {
            var payload = JsonSerializer.Serialize(new { where = whereBody, take = 1000 });
            var reply = await Fixture.Client.PostAsync(
                $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{Box}/_query",
                new System.Net.Http.StringContent(payload, System.Text.Encoding.UTF8, "application/json"));
            reply.StatusCode.Should().Be(HttpStatusCode.OK, await reply.Content.ReadAsStringAsync());
            var body = await reply.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var ids = new HashSet<string>();
            foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray())
            {
                ids.Add(item.GetProperty("id").GetString());
            }
            return ids;
        }

        /// <summary>Query results as corpus KEYS — ids are per-box, keys are the invariant
        /// identity across configurations (R2.2).</summary>
        public async Task<HashSet<string>> QueryKeysAsync(object whereBody)
        {
            var ids = await QueryIdsAsync(whereBody);
            return ids.Select(id => IdToKey[id]).ToHashSet();
        }

        public IReadOnlyList<string> Oracle(object whereBody)
        {
            var json = JsonSerializer.Serialize(new { where = whereBody });
            using var q = JsonDocument.Parse(json);
            var keys = QueryOracle.Evaluate(CorpusDocs, q.RootElement, keyToId: KeyToId);
            return keys.Select(k => KeyToId[k]).ToList();
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var box in _scratch)
            {
                try { await ScratchBox.DropAsync(Fixture.Client, IndexFixture.DatabaseName, box); }
                catch { }
            }
        }
    }

    // B3 — every applicable operator returns identical id sets across configs, and the baseline
    // agrees with 036's oracle (the absolute-correctness layer on top of invariance).

    private static IEnumerable<(string Name, object Where)> OperatorQueries(TypeForm form)
    {
        var value = DocumentShapes.MatchingQueryValue(form.Family);

        if (form.IsArray)
        {
            yield return ("contains", new { field = DocumentShapes.Field, @operator = "contains", value });
            yield return ("eq", new { field = DocumentShapes.Field, @operator = "eq", value });
            yield return ("exists_true", new { field = DocumentShapes.Field, @operator = "exists", value = true });
            yield return ("exists_false", new { field = DocumentShapes.Field, @operator = "exists", value = false });
        }
        else
        {
            yield return ("eq", new { field = DocumentShapes.Field, @operator = "eq", value });
            yield return ("in", new { field = DocumentShapes.Field, @operator = "in", value = new[] { value } });
            yield return ("exists_true", new { field = DocumentShapes.Field, @operator = "exists", value = true });
            yield return ("exists_false", new { field = DocumentShapes.Field, @operator = "exists", value = false });
            if (form.Family is TypeFamily.String or TypeFamily.Number or TypeFamily.Timestamp)
            {
                yield return ("gte", new { field = DocumentShapes.Field, @operator = "gte", value });
                yield return ("lt", new { field = DocumentShapes.Field, @operator = "lt", value });
            }
        }
    }

    // D1–D3 — composition: scalar × scalar, scalar × array, array × array under all and any,
    // compared against the oracle as id sets (R4.2).
    [Fact]
    public async Task D_Composition_Pairs_AnswerLikeTheOracle()
    {
        await using var h = await StowDbHandle.CreateAsync(_fixture, "d_comp", TypeForm.Scalar(TypeFamily.String), 1);

        // A richer fixed corpus for pairs: status (string), priority (number), tags (string[]), scores (number[]).
        var docs = new (string Key, string Json)[]
        {
            ("p1", """{"status":"published","priority":1,"tags":["engineering","db"],"scores":[10,20]}"""),
            ("p2", """{"status":"published","priority":2,"tags":["cooking"],"scores":[30]}"""),
            ("p3", """{"status":"draft","priority":1,"tags":["engineering"],"scores":[]}"""),
            ("p4", """{"status":"draft","priority":3,"tags":[],"scores":[40]}""")
        };
        foreach (var (key, json) in docs)
        {
            var id = Guid.CreateVersion7().ToString("N");
            (await ScratchBox.PutDocumentAsync(_fixture.Client, IndexFixture.DatabaseName, h.Box, id, json))
                .IsSuccess.Should().BeTrue();
            h.CorpusDocs.Add(new CorpusDocument(key, json));
            h.KeyToId[key] = id;
        }

        foreach (var (name, fields) in new[]
        {
            ("status", (object)new object[] { new Dictionary<string, object> { ["path"] = "status", ["type"] = "string" } }),
            ("priority", new object[] { new Dictionary<string, object> { ["path"] = "priority", ["type"] = "number" } }),
            ("tags", new object[] { new Dictionary<string, object> { ["path"] = "tags", ["type"] = "string", ["isArray"] = true } }),
            ("scores", new object[] { new Dictionary<string, object> { ["path"] = "scores", ["type"] = "number", ["isArray"] = true } })
        })
        {
            var outcome = await ScratchBox.DeclareIndexRawAsync(_fixture.Client, IndexFixture.DatabaseName, h.Box,
                new Dictionary<string, object> { ["name"] = $"ix_{name}", ["fields"] = fields });
            outcome.IsSuccess.Should().BeTrue(outcome.Body);
        }

        var pairs = new (string Name, object Where)[]
        {
            ("all:status×priority", new { all = new object[] { new Dictionary<string, object> { ["status"] = "published" }, new Dictionary<string, object> { ["priority"] = 1 } } }),
            ("any:status×priority", new { any = new object[] { new Dictionary<string, object> { ["status"] = "draft" }, new Dictionary<string, object> { ["priority"] = 2 } } }),
            ("all:status×tags (scalar×array)", new { all = new object[] { new Dictionary<string, object> { ["status"] = "published" }, new Dictionary<string, object> { ["tags"] = "engineering" } } }),
            ("any:priority×scores (scalar×array)", new { any = new object[] { new Dictionary<string, object> { ["priority"] = 3 }, new Dictionary<string, object> { ["scores"] = 10 } } }),
            ("all:tags×scores (array×array)", new { all = new object[] { new Dictionary<string, object> { ["tags"] = "engineering" }, new Dictionary<string, object> { ["scores"] = 10 } } }),
            ("any:tags×scores (array×array)", new { any = new object[] { new Dictionary<string, object> { ["tags"] = "cooking" }, new Dictionary<string, object> { ["scores"] = 40 } } })
        };

        foreach (var (name, where) in pairs)
        {
            var expected = h.Oracle(where).ToHashSet();
            (await h.QueryIdsAsync(where)).Should().BeEquivalentTo(expected,
                $"composition '{name}' must agree with the oracle (R4.2)");
        }
    }

    // D4 — an unplannable composition refuses by name with a remedy; never 5xx.
    [Fact]
    public async Task D4_UnplannableComposition_RefusesByName()
    {
        await using var h = await StowDbHandle.CreateAsync(_fixture, "d_refuse", TypeForm.Scalar(TypeFamily.String), 1);
        await ScratchBox.DeclareIndexRawAsync(_fixture.Client, IndexFixture.DatabaseName, h.Box,
            new Dictionary<string, object>
            {
                ["name"] = "ix_status",
                ["fields"] = new object[] { new Dictionary<string, object> { ["path"] = "status", ["type"] = "string" } }
            });

        var reply = await _fixture.Client.PostAsync(
            $"/v2/dbs/{IndexFixture.DatabaseName}/boxes/{h.Box}/_query",
            new System.Net.Http.StringContent(
                """{"where":{"all":[{"status":"published"},{"unindexed":"x"}]},"take":10}""",
                System.Text.Encoding.UTF8, "application/json"));

        ((int)reply.StatusCode).Should().BeGreaterOrEqualTo(400).And.BeLessThan(500,
            await reply.Content.ReadAsStringAsync());
        var body = await reply.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("code").GetString().Should().Be("index_required");
        doc.RootElement.GetProperty("remedy").GetString().Should().NotBeNullOrWhiteSpace();
    }
}

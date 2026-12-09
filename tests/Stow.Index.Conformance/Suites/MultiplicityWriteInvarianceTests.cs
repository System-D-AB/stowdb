using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Index.Conformance.Fixture;
using Stow.Index.Conformance.Generators;
using Xunit;

namespace Stow.Index.Conformance.Suites;

/// <summary>
/// 038 A6 / R2.2 / R3.2 — the WRITE half of multiplicity invariance.
///
/// The assertion is invariance, not a fixed expectation (design § 3): the suite does not need to
/// know what {"x": null} should return — it needs to know the outcome is the same whether the
/// field is named by one index or by three. That framing catches the whole 037 defect class,
/// including variants nobody predicted.
///
/// Expected to FAIL on the unfixed build: explicit null through a field in two or more indexes
/// refuses 409, and array elements through a field in two or more indexes refuse 409 — while the
/// single-index configs accept the same writes (roadmap § 4a, defects D-8).
/// </summary>
[Collection("IndexConformance")]
[Trait("Dimension", "Multiplicity")]
public sealed class MultiplicityWriteInvarianceTests
{
    private readonly IndexFixture _fixture;

    public MultiplicityWriteInvarianceTests(IndexFixture fixture)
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

    [Theory]
    [MemberData(nameof(AllTypeForms))]
    public async Task WriteOutcomes_AreIdentical_AcrossAllMultiplicityConfigs(TypeForm form)
    {
        var shapes = DocumentShapes.ShapesFor(form);
        var boxes = new List<string>();

        try
        {
            // Phase 1 — one scratch stow_box per config; declare; anti-vacuity guard (A3).
            foreach (var config in Multiplicity.Configs)
            {
                var box = BoxName(form, config);
                boxes.Add(box);
                await ScratchBox.CreateAsync(_fixture.Client, IndexFixture.DatabaseName, box);

                foreach (var index in config.Build(DocumentShapes.Field, form))
                {
                    var decl = await ScratchBox.DeclareIndexAsync(
                        _fixture.Client, IndexFixture.DatabaseName, box, index.Name, index.Fields);
                    decl.IsSuccess.Should().BeTrue(
                        $"declaration '{index.Name}' on config '{config.Name}' for {form} must be accepted, " +
                        $"got {decl.Describe()}: {decl.Body}");
                }

                await ScratchBox.AssertDeclaredIndexCountAsync(
                    _fixture.Client, IndexFixture.DatabaseName, box, config.ExpectedIndexCount);
            }

            // Phase 2 — write the same probe shapes into every config; record outcomes.
            var outcomes = new Dictionary<string, Dictionary<string, ScratchBox.Outcome>>();
            foreach (var config in Multiplicity.Configs)
            {
                var box = BoxName(form, config);
                outcomes[config.Name] = new Dictionary<string, ScratchBox.Outcome>();

                foreach (var shape in shapes)
                {
                    var id = Guid.CreateVersion7().ToString("N");
                    var json = DocumentShapes.RenderDocument(form, shape, $"anchor-{config.Name}-{shape.Key}");
                    outcomes[config.Name][shape.Key] = await ScratchBox.PutDocumentAsync(
                        _fixture.Client, IndexFixture.DatabaseName, box, id, json);
                }
            }

            // Phase 3 — invariance: every shape must produce the same outcome in every config.
            var divergences = new List<string>();
            var baselineConfig = Multiplicity.Configs[0].Name;

            foreach (var shape in shapes)
            {
                var baseline = outcomes[baselineConfig][shape.Key];

                foreach (var config in Multiplicity.Configs.Skip(1))
                {
                    var actual = outcomes[config.Name][shape.Key];
                    if (actual.Status != baseline.Status || actual.ErrorCode != baseline.ErrorCode)
                    {
                        divergences.Add(
                            $"shape '{shape.Key}': config '{config.Name}' → {actual.Describe()} " +
                            $"but config '{baselineConfig}' → {baseline.Describe()}");
                    }
                }
            }

            divergences.Should().BeEmpty(
                $"how many indexes name a path changes nothing about what can be written (R2.2) — " +
                $"type form {form} diverged between configs:\n{string.Join("\n", divergences)}");
        }
        finally
        {
            foreach (var box in boxes)
            {
                try
                {
                    await ScratchBox.DropAsync(_fixture.Client, IndexFixture.DatabaseName, box);
                }
                catch
                {
                    // Teardown must not mask a phase failure; the temp directory dies with the fixture.
                }
            }
        }
    }

    private static string BoxName(TypeForm form, MultiplicityConfig config)
        => $"mx_{form.WireType}_{(form.IsArray ? "arr" : "scl")}_{config.Name}";
}

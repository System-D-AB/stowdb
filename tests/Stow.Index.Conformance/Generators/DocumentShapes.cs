using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Stow.Index.Conformance.Generators;

public enum TypeFamily
{
    String,
    Number,
    Boolean,
    Timestamp
}

/// <summary>
/// One of the eight declared type forms (038 R3.2): every family as scalar AND as array.
/// The axis is exhaustive and named here so it cannot quietly shrink to whatever a corpus
/// happens to hold — defect D-12 survived 036 precisely because its corpus held one array
/// field and it was string.
/// </summary>
public sealed record TypeForm(TypeFamily Family, bool IsArray)
{
    public string WireType => Family switch
    {
        TypeFamily.String => "string",
        TypeFamily.Number => "number",
        TypeFamily.Boolean => "boolean",
        TypeFamily.Timestamp => "timestamp",
        _ => throw new InvalidOperationException()
    };

    public static TypeForm Scalar(TypeFamily family) => new(family, false);
    public static TypeForm Array(TypeFamily family) => new(family, true);

    public static IReadOnlyList<TypeForm> All { get; } = new List<TypeForm>
    {
        Scalar(TypeFamily.String), Array(TypeFamily.String),
        Scalar(TypeFamily.Number), Array(TypeFamily.Number),
        Scalar(TypeFamily.Boolean), Array(TypeFamily.Boolean),
        Scalar(TypeFamily.Timestamp), Array(TypeFamily.Timestamp)
    };

    public override string ToString() => WireType + (IsArray ? "[]" : "");
}

/// <summary>
/// A document shape for one indexed path (038 R3.1): a value, explicit null, absent — and for
/// arrays also [], one element, many elements, duplicate elements.
/// </summary>
public sealed record DocumentShape(string Key, bool IsArrayOnly)
{
    public override string ToString() => Key;
}

public static class DocumentShapes
{
    /// <summary>The indexed path under test, valid on every stow_box the suite creates.</summary>
    public const string Field = "probe";

    // Boundary values per type, drawn from the 036 corpus rules (R3.3): 255-byte and longer
    // strings, 0 / negative / fractional / very large numbers, false as well as true,
    // timestamps with offsets and across a DST boundary, non-ASCII and mixed case.

    public const string BoundaryString =
        "Café-Ångström-Ω-Ж-ページ-中文-한국어-🌟-MixedCase-café-Ω-Ж-страница-" +
        "Café-Ångström-Ω-Ж-ページ-中文-한국어-🌟-MixedCase-café-Ω-Ж-страница-" +
        "Café-Ångström-Ω-Ж-ページ-中文-한국어-🌟-MixedCase-café-Ω-Ж-страница-255";

    public static readonly decimal BoundaryNumberNegative = -0.5m;
    public static readonly decimal BoundaryNumberZero = 0m;
    public static readonly decimal BoundaryNumberFractional = 123.45m;
    public static readonly decimal BoundaryNumberLarge = 9999999999999999.99m;

    // 2026-03-29 is the EU DST switch: 01:30+01:00 and 03:30+02:00 are one hour apart in UTC.
    public const string TimestampDstPre = "2026-03-29T01:30:00+01:00";
    public const string TimestampDstPost = "2026-03-29T03:30:00+02:00";
    public const string TimestampUtc = "2026-03-29T04:00:00Z";
    public const string TimestampOld = "1999-01-01T00:00:00Z";

    public static IReadOnlyList<DocumentShape> ShapesFor(TypeForm form)
        => form.IsArray
            ? ArrayShapes
            : ScalarShapes;

    public static IReadOnlyList<DocumentShape> ScalarShapes { get; } = new List<DocumentShape>
    {
        new("value", false),
        new("null", false),
        new("absent", false)
    };

    public static IReadOnlyList<DocumentShape> ArrayShapes { get; } = new List<DocumentShape>
    {
        new("one_element", true),
        new("many_elements", true),
        new("duplicate_elements", true),
        new("empty_array", true),
        new("null", true),
        new("absent", true)
    };

    /// <summary>
    /// Renders the complete document JSON for a shape. Deterministic: no wall clock, no generated
    /// values (R9.2). The anchor field is always present so compound partners have something to
    /// index. Absent omits the probe field; null writes it as explicit JSON null (V24).
    /// </summary>
    public static string RenderDocument(TypeForm form, DocumentShape shape, string anchorValue)
    {
        var doc = new Dictionary<string, object>
        {
            [Multiplicity.AnchorField] = anchorValue
        };

        if (shape.Key != "absent")
        {
            doc[Field] = RenderValue(form, shape);
        }

        return JsonSerializer.Serialize(doc);
    }

    private static object RenderValue(TypeForm form, DocumentShape shape)
    {
        if (shape.Key == "null") return null;

        if (!form.IsArray)
        {
            return ScalarValue(form.Family);
        }

        return shape.Key switch
        {
            "empty_array" => Array.Empty<object>(),
            "one_element" => new[] { Element(form.Family, 0) },
            "many_elements" => new[] { Element(form.Family, 0), Element(form.Family, 1), Element(form.Family, 2) },
            "duplicate_elements" => new[] { Element(form.Family, 1), Element(form.Family, 1), Element(form.Family, 0) },
            _ => throw new InvalidOperationException($"Unknown array shape '{shape.Key}'")
        };
    }

    private static object ScalarValue(TypeFamily family) => Element(family, 1);

    /// <summary>One boundary value per family and position; positions never vary between runs.</summary>
    private static object Element(TypeFamily family, int position)
        => family switch
        {
            TypeFamily.String => position switch
            {
                0 => "alpha-Ångström-π",
                1 => BoundaryString,
                _ => "omega-café-Ω"
            },
            TypeFamily.Number => position switch
            {
                0 => BoundaryNumberNegative,
                1 => BoundaryNumberFractional,
                _ => BoundaryNumberLarge
            },
            TypeFamily.Boolean => position switch
            {
                0 => false,
                1 => false, // false as well as true (R3.3) — the scalar value is false
                _ => true
            },
            TypeFamily.Timestamp => position switch
            {
                0 => TimestampOld,
                1 => TimestampDstPre,
                _ => TimestampDstPost
            },
            _ => throw new InvalidOperationException()
        };

    /// <summary>A query value that SHOULD match at least one seeded document, per family (R3.2 note).</summary>
    public static object MatchingQueryValue(TypeFamily family)
        => Element(family, 1);
}

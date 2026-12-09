using System.Collections.Generic;

namespace Stow.Index.Conformance.Generators;

/// <summary>What a generated declaration must do: accept, or refuse with a code naming an element.</summary>
public enum ExpectedKind
{
    Accepted,
    Refused
}

public sealed record ExpectedOutcome(ExpectedKind Kind, string ErrorCode = null, string NamedElement = null);

/// <summary>
/// One case in the declaration input space: the wire JSON, and the outcome declared in the
/// generator — not inferred from the run (038 design § 2). That is the difference between a
/// test and a recording.
/// </summary>
public sealed record DeclarationCase(string Id, string Json, ExpectedOutcome Expected);

/// <summary>
/// The declaration input space, enumerated one-invalid-at-a-time against a valid baseline
/// (038 R1.1, design § 2). Pairwise-invalid combinations are deliberately out: two mistakes in
/// one declaration teach nothing the single-mistake cases do not, and double the DDL cost.
/// </summary>
public static class DeclarationSpace
{
    private static ExpectedOutcome Accepted() => new(ExpectedKind.Accepted);

    private static ExpectedOutcome Refused(string code, string named = null)
        => new(ExpectedKind.Refused, code, named);

    public static IReadOnlyList<DeclarationCase> AllCases { get; } = new List<DeclarationCase>
    {
        // ---- the valid baseline and valid combinations -------------------------------
        // Each valid case gets its own path: cases that share a path would exercise
        // multiplicity and collation-cross-talk, which Group B and the refusal cases own.
        new("baseline_single_string", """{"name":"ix_ok","fields":[{"path":"x","type":"string"}]}""", Accepted()),
        new("valid_compound", """{"name":"ix_ok_cmp","fields":[{"path":"x","type":"string"},{"path":"y_cmp","type":"number"}]}""", Accepted()),
        new("valid_unique", """{"name":"ix_ok_uniq","unique":true,"fields":[{"path":"x_uniq","type":"string"}]}""", Accepted()),
        new("valid_array", """{"name":"ix_ok_arr","fields":[{"path":"tags_arr","type":"string","isArray":true}]}""", Accepted()),
        new("valid_ignoreCase_string", """{"name":"ix_ok_ic","fields":[{"path":"x_ic","type":"string","ignoreCase":true}]}""", Accepted()),
        new("valid_direction_desc", """{"name":"ix_ok_desc","direction":"desc","fields":[{"path":"x_desc","type":"string"}]}""", Accepted()),
        new("valid_direction_ASC_uppercase", """{"name":"ix_ok_ascu","direction":"ASC","fields":[{"path":"x_ascu","type":"string"}]}""", Accepted()),
        new("valid_direction_ascending_enum", """{"name":"ix_ok_asc_enum","direction":"Ascending","fields":[{"path":"x_asc_enum","type":"string"}]}""", Accepted()),

        // ---- name --------------------------------------------------------------------
        new("name_absent", """{"fields":[{"path":"x","type":"string"}]}""", Refused("invalid_parameter", "name")),
        // A blank name is "requires a name" (wire boundary, 037 R3.1), not a reserved name.
        new("name_empty", """{"name":"","fields":[{"path":"x","type":"string"}]}""", Refused("invalid_parameter", "name")),
        new("name_200_chars", """{"name":"ix_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","fields":[{"path":"x","type":"string"}]}""", Refused("name_reserved")),
        new("name_reserved_prefix", """{"name":"_internal","fields":[{"path":"x","type":"string"}]}""", Refused("name_reserved")),

        // ---- fields ------------------------------------------------------------------
        new("fields_absent", """{"name":"ix_nofields"}""", Refused("invalid_parameter")),
        new("fields_empty_array", """{"name":"ix_emptyfields","fields":[]}""", Refused("invalid_parameter")),
        new("field_path_absent", """{"name":"ix_nopath","fields":[{"type":"string"}]}""", Refused("invalid_parameter", "path")),
        new("field_path_empty", """{"name":"ix_emptypath","fields":[{"path":"","type":"string"}]}""", Refused("invalid_parameter")),

        // ---- path shapes -------------------------------------------------------------
        // Nested OBJECT paths are legitimate; declarations are schemaless so the nested-ARRAY
        // form is accepted at declaration and refuses at the write (037 D-E).
        new("path_nested_object", """{"name":"ix_nested_obj","fields":[{"path":"meta.city","type":"string"}]}""", Accepted()),
        new("path_nested_in_array_declared", """{"name":"ix_nested_arr","fields":[{"path":"items.tags","type":"string","isArray":true}]}""", Accepted()),

        // ---- type ----------------------------------------------------------------------
        new("type_absent_defaults_string", """{"name":"ix_type_absent","fields":[{"path":"x_abs"}]}""", Accepted()),
        new("type_banana", """{"name":"ix_banana","fields":[{"path":"x_banana","type":"banana"}]}""", Refused("invalid_parameter", "x_banana")),
        new("type_STRING_uppercase", """{"name":"ix_type_upper","fields":[{"path":"x_upper","type":"STRING"}]}""", Refused("invalid_parameter", "x_upper")),   // spec 011 R3.2: one spelling
        new("type_number", """{"name":"ix_type_num","fields":[{"path":"x_num","type":"number"}]}""", Accepted()),
        new("type_boolean", """{"name":"ix_type_bool","fields":[{"path":"x_bool","type":"boolean"}]}""", Accepted()),
        new("type_timestamp", """{"name":"ix_type_ts","fields":[{"path":"x_ts","type":"timestamp"}]}""", Accepted()),
        new("type_synonym_decimal", """{"name":"ix_type_syn","fields":[{"path":"x_syn","type":"decimal"}]}""", Refused("invalid_parameter", "x_syn")),   // spec 011 R3.2: no aliases
        new("type_guid", """{"name":"ix_type_guid","fields":[{"path":"x_guid","type":"guid"}]}""", Accepted()),

        // ---- isArray / ignoreCase ------------------------------------------------------
        new("isArray_false_explicit", """{"name":"ix_isarr_false","fields":[{"path":"x","type":"string","isArray":false}]}""", Accepted()),
        new("ignoreCase_on_number", """{"name":"ix_ic_num","fields":[{"path":"x_ic_num","type":"number","ignoreCase":true}]}""", Refused("ignore_case_type", "x_ic_num")),
        new("ignoreCase_absent", """{"name":"ix_ic_absent","fields":[{"path":"x","type":"string"}]}""", Accepted()),

        // ---- unique / direction ----------------------------------------------------------
        new("unique_false_explicit", """{"name":"ix_uniq_false","unique":false,"fields":[{"path":"x","type":"string"}]}""", Accepted()),
        new("direction_sideways", """{"name":"ix_sideways","direction":"sideways","fields":[{"path":"x","type":"string"}]}""", Refused("invalid_parameter", "direction")),

        // ---- structure -------------------------------------------------------------------
        new("duplicate_path_in_compound", """{"name":"ix_dup","fields":[{"path":"x","type":"string"},{"path":"x","type":"string"}]}""", Refused("invalid_parameter", "x")),
        new("two_array_fields", """{"name":"ix_two_arr","fields":[{"path":"a","type":"string","isArray":true},{"path":"b","type":"string","isArray":true}]}""", Refused("shape_refused"))
    };
}

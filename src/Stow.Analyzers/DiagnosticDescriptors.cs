using Microsoft.CodeAnalysis;

namespace Stow.Analyzers;

public static class DiagnosticDescriptors
{
    public const string QuerySafetyCategory = "Stow.QuerySafety";
    public const string ModelDesignCategory = "Stow.ModelDesign";

    public static readonly DiagnosticDescriptor UnindexedFieldRule = new(
        id: "STOW001",
        title: "Query predicate on unindexed property",
        messageFormat: "Property '{0}' on document '{1}' is not marked as indexed. StowDB has a closed query surface (C1) and requires a declared index.",
        category: QuerySafetyCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "StowDB queries require an index on all filter properties to prevent full box scans.");

    public static readonly DiagnosticDescriptor UnsupportedExpressionRule = new(
        id: "STOW002",
        title: "Unsupported LINQ query expression",
        messageFormat: "Expression '{0}' cannot be translated to a valid StowDB query. Unbounded negation and unsupported methods are refused (C1).",
        category: QuerySafetyCategory,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "StowDB does not support unbounded negation or arbitrary methods in query expressions.");

    public static readonly DiagnosticDescriptor NonRangeSortRule = new(
        id: "STOW003",
        title: "OrderBy requires a range index",
        messageFormat: "Property '{0}' on document '{1}' is not marked with a range index",
        category: QuerySafetyCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Sorting requires a range index in StowDB.");

    public static readonly DiagnosticDescriptor IdMappingRule = new(
        id: "STOW004",
        title: "Document id cannot be mapped",
        messageFormat: "{0}",
        category: ModelDesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A document's id is the property named Id or marked [StowId], a Guid or a string holding a UUIDv7, always stored as 'id' (spec 010). A type may have no id property; then the server makes its id.");

    public static readonly DiagnosticDescriptor RangeFilterSortMismatchRule = new(
        id: "STOW005",
        title: "Range filter and sort on separate fields require a compound index",
        messageFormat: "Query combines range filter on '{0}' with sort on '{1}'. Declare a compound index on ({0}, {1}).",
        category: QuerySafetyCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Range filtering on one field combined with sorting on a different field requires a compound index.");

    public static readonly DiagnosticDescriptor FieldNameConflictRule = new(
        id: "STOW006",
        title: "[StowField] and [JsonPropertyName] name a property differently",
        messageFormat: "Property '{0}' is stored as '{1}' ([StowField]) but [JsonPropertyName] says '{2}'. StowDB uses '{1}'; other JSON uses '{2}'.",
        category: ModelDesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "[StowField] wins over [JsonPropertyName] (spec 010 R3.1). When both are present and differ, the difference should be deliberate: the document is stored under one name and serialised elsewhere under another.");

    public static readonly DiagnosticDescriptor UnindexableMemberRule = new(
        id: "STOW007",
        title: "[Indexed] cannot be applied to this member",
        messageFormat: "{0}",
        category: ModelDesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "An index field is a string, a number, a boolean, an instant, a Guid or an enum, or an array of one; IgnoreCase applies to strings; Kind is Equality or Range (spec 013 R1.2, R2). The client refuses the type when it declares it.");

    public static readonly DiagnosticDescriptor IndexDeclarationRule = new(
        id: "STOW008",
        title: "Index declaration names something that does not exist, or a name twice",
        messageFormat: "{0}",
        category: ModelDesignCategory,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "[Index] members are the type's properties (a dotted path for a nested one, [] for an array's elements), and each index name is used once per type, including the default names ix_{path} (spec 013 R1.3, R1.5).");
}

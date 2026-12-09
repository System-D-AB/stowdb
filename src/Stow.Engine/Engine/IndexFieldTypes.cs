namespace Stow.Engine;

/// <summary>
/// The declared types an index field accepts (spec 011 R3.2): one name each, no aliases. Shared by every engine, so a
/// declaration means the same thing whichever engine stores it. An array is declared with <c>isArray</c>, not a type.
/// </summary>
public static class IndexFieldTypes
{
    public const string String = "string";
    public const string Number = "number";
    public const string Boolean = "boolean";
    public const string Timestamp = "timestamp";
    public const string Guid = "guid";

    public static readonly string[] All = [String, Number, Boolean, Timestamp, Guid];

    public const string AcceptedTypesText = "\"string\", \"number\", \"boolean\", \"timestamp\", \"guid\"";

    /// <summary>The declared type, exactly as one of <see cref="All"/>. A missing type is a string.</summary>
    public static bool TryNormalize(string raw, out string canonical)
    {
        canonical = string.IsNullOrEmpty(raw) ? String : System.Array.IndexOf(All, raw) >= 0 ? raw : null;
        return canonical != null;
    }

    public static string NormalizeOrThrow(IndexFieldDeclaration field, string indexName)
    {
        if (TryNormalize(field.DeclaredType, out var canonical))
        {
            return canonical;
        }

        throw new InvalidParameterException(
            $"Index '{indexName}' declares type '{field.DeclaredType}' on field '{field.Path}'. Accepted types: {AcceptedTypesText}.",
            field: field.Path,
            remedy: $"Declare one of the accepted types — {AcceptedTypesText} — for field '{field.Path}'. An array is declared with \"isArray\": true.");
    }
}

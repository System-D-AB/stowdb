using System;
using System.Text.Json;

namespace Stow.Explorer.Rendering;

/// <summary>
/// Finds the one identity of a document, and answers whether a field *is* that identity
/// (013 R4.3, defect 1 — the id rendered twice).
///
/// Ids are not always strings: a stow_box fixes its id type at creation and `long` is one of the
/// three (V12.3). <c>GetString()</c> returns null for those, which is why the previous code left
/// the id column blank on long-id stow_boxes rather than showing the number.
/// </summary>
public static class DocumentIdentity
{
    public static bool IsIdField(string name)
        => string.Equals(name, "id", StringComparison.OrdinalIgnoreCase);

    public static string Of(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object) return "";

        foreach (var property in document.EnumerateObject())
        {
            if (!IsIdField(property.Name)) continue;

            return property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString() ?? "",
                JsonValueKind.Null => "",
                _ => property.Value.GetRawText(),
            };
        }

        return "";
    }
}

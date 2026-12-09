using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Html;

namespace Stow.Explorer.Rendering;

/// <summary>
/// One cell of a table: a JSON value as text, typed by colour. <c>null</c> and absent never look the same (V24): a
/// JSON null is a value the document holds; an absent field has no entry at all.
/// </summary>
public static class ValueRenderer
{
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Default;

    public static IHtmlContent Null()
        => new HtmlString("<span class=\"cell-value-null\" title=\"null: the field is present and its value is null\">null</span>");

    public static IHtmlContent Absent()
        => new HtmlString("<span class=\"cell-value-absent\" title=\"not present on this document\"></span>");

    public static IHtmlContent Render(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => Null(),
        JsonValueKind.True => new HtmlString("<span class=\"cell-value-bool\">true</span>"),
        JsonValueKind.False => new HtmlString("<span class=\"cell-value-bool\">false</span>"),
        JsonValueKind.Number => new HtmlString($"<span class=\"cell-value-number\">{Encoder.Encode(value.GetRawText())}</span>"),
        JsonValueKind.String => Text(value.GetString()),
        JsonValueKind.Object => Nested("{…}", CountProperties(value), "field"),
        JsonValueKind.Array => Nested("[…]", value.GetArrayLength(), "item"),
        _ => new HtmlString(Encoder.Encode(value.GetRawText())),
    };

    /// <summary>Canonical 32-hex form of a Guid id (spec 010); other id types as they are.</summary>
    public static string CanonicalId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        return Guid.TryParse(id, out var g) ? g.ToString("N") : id;
    }

    /// <summary>A UUIDv7 begins with its time, so ids made together share their first digits: the tail tells them apart.</summary>
    public static string ShortId(string id) => id.Length > 12 ? "…" + id[^12..] : id;

    private static IHtmlContent Text(string? s)
    {
        if (s is null) return Null();
        var shown = s.Length > 80 ? s[..80] + "…" : s;
        return new HtmlString($"<span class=\"cell-value-string\" title=\"{Encoder.Encode(s.Length > 80 ? s : "")}\">{Encoder.Encode(shown)}</span>");
    }

    private static IHtmlContent Nested(string brace, int count, string noun)
        => new HtmlString($"<span class=\"cell-value-nested\">{brace} {count} {noun}{(count == 1 ? "" : "s")}</span>");

    private static int CountProperties(JsonElement value)
    {
        var n = 0;
        foreach (var _ in value.EnumerateObject()) n++;
        return n;
    }
}

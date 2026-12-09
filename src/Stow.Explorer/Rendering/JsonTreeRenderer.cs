using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Html;

namespace Stow.Explorer.Rendering;

/// <summary>
/// Spec 007-0 R4.2 (JsonTree), design § 6: a document as a collapsible tree of <c>&lt;details&gt;</c> elements, so
/// expanding and collapsing need no script. Every key and value goes through <see cref="HtmlEncoder"/> as element
/// text only (007 R1.2); nothing server-supplied reaches an attribute. Objects and arrays are open to
/// <paramref name="openDepth"/>; strings longer than <see cref="CutAt"/> are cut in the display with a disclosure,
/// never in what is copied (Copy JSON reads the stored bytes).
/// </summary>
public static class JsonTreeRenderer
{
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Default;

    public const int CutAt = 200;

    public static IHtmlContent RenderDocument(JsonElement doc, int openDepth = 1)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"Json\">");
        RenderValue(sb, doc, depth: 0, openDepth);
        sb.Append("</div>");
        return new HtmlString(sb.ToString());
    }

    private static void RenderValue(StringBuilder sb, JsonElement value, int depth, int openDepth)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var count = 0;
                foreach (var _ in value.EnumerateObject()) count++;
                if (count == 0)
                {
                    sb.Append("<span class=\"Json-punct\">{}</span>");
                    return;
                }

                sb.Append(depth < openDepth ? "<details open vx-preserve-attr=\"open\">" : "<details vx-preserve-attr=\"open\">");
                sb.Append("<summary><span class=\"Json-punct\">{</span> <span class=\"Json-count\">")
                  .Append(count).Append(count == 1 ? " field" : " fields").Append("</span></summary>");
                sb.Append("<div class=\"Json-children\">");
                foreach (var prop in value.EnumerateObject())
                {
                    sb.Append("<div><span class=\"Json-key\">\"").Append(Encoder.Encode(prop.Name)).Append("\"</span><span class=\"Json-punct\">: </span>");
                    RenderValue(sb, prop.Value, depth + 1, openDepth);
                    sb.Append("</div>");
                }

                sb.Append("</div><span class=\"Json-punct\">}</span></details>");
                return;
            }

            case JsonValueKind.Array:
            {
                var count = value.GetArrayLength();
                if (count == 0)
                {
                    sb.Append("<span class=\"Json-punct\">[]</span>");
                    return;
                }

                sb.Append(depth < openDepth ? "<details open vx-preserve-attr=\"open\">" : "<details vx-preserve-attr=\"open\">");
                sb.Append("<summary><span class=\"Json-punct\">[</span> <span class=\"Json-count\">")
                  .Append(count).Append(count == 1 ? " item" : " items").Append("</span></summary>");
                sb.Append("<div class=\"Json-children\">");
                foreach (var item in value.EnumerateArray())
                {
                    sb.Append("<div>");
                    RenderValue(sb, item, depth + 1, openDepth);
                    sb.Append("</div>");
                }

                sb.Append("</div><span class=\"Json-punct\">]</span></details>");
                return;
            }

            case JsonValueKind.String:
            {
                var s = value.GetString() ?? "";
                if (s.Length <= CutAt)
                {
                    sb.Append("<span class=\"v-string\">\"").Append(Encoder.Encode(s)).Append("\"</span>");
                }
                else
                {
                    sb.Append("<details class=\"Json-long\"><summary><span class=\"v-string\">\"").Append(Encoder.Encode(s[..CutAt]))
                      .Append("…\"</span> <span class=\"Json-count\">").Append(s.Length).Append(" characters</span></summary><span class=\"v-string\">\"")
                      .Append(Encoder.Encode(s)).Append("\"</span></details>");
                }

                return;
            }

            case JsonValueKind.Number:
                sb.Append("<span class=\"v-number\">").Append(Encoder.Encode(value.GetRawText())).Append("</span>");
                return;

            case JsonValueKind.True:
            case JsonValueKind.False:
                sb.Append("<span class=\"v-bool\">").Append(value.GetRawText()).Append("</span>");
                return;

            default:
                sb.Append("<span class=\"v-null\">null</span>");
                return;
        }
    }
}

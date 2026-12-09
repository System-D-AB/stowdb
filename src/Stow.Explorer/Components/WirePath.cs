using System;

namespace Stow.Explorer.Components;

/// <summary>The request a pane sends to StowDB, shown as sent (spec 007-0 design § 5a). Never an <c>href</c>.</summary>
public sealed record WirePath(string Method, string Path, string? Body = null, string? Curl = null, string? EditFormId = null, bool Open = false, bool Standalone = false)
{
    public string BodyOneLine => Body is null ? "" : string.Join(" ", Body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static string CurlFor(string serverUrl, string method, string path, string? body)
    {
        var url = serverUrl.TrimEnd('/') + path;
        var sb = new System.Text.StringBuilder($"curl -X {method} '{url}' -H 'Authorization: Bearer <token>'");
        if (body is not null)
        {
            // A single quote inside the body ends the shell string, so each becomes '\'' (no string.Replace: Vaxel's analyser mistakes it for a patch call).
            sb.Append(" -H 'Content-Type: application/json' --data '").Append(string.Join("'\\''", body.Split('\''))).Append('\'');
        }

        return sb.ToString();
    }
}

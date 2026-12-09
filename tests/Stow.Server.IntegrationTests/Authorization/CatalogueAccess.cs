using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Stow.Server.IntegrationTests.Authorization;

/// <summary>Spec 231: the protocol catalogue's rows with their <c>Auth</c> column, the contract the server enforces.</summary>
internal static class CatalogueAccess
{
    public sealed record Row(string Method, string Path, string Auth)
    {
        /// <summary>Spec 004 R1.5: <c>read</c>, <c>write</c> or <c>node</c>.</summary>
        public string Class { get; init; } = "";

        public string Key => $"{Method} {Normalise(Path)}";
    }

    public static IReadOnlyList<Row> Read()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Stow.slnx")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        var markdown = File.ReadAllText(Path.Combine(dir!, "engineering", "STOW-PROTOCOL.md"));
        const string begin = "<!-- BEGIN ENDPOINT CATALOGUE -->";
        const string end = "<!-- END ENDPOINT CATALOGUE -->";
        var from = markdown.IndexOf(begin, StringComparison.Ordinal) + begin.Length;
        var to = markdown.IndexOf(end, StringComparison.Ordinal);
        var rows = new List<Row>();
        foreach (var line in markdown[from..to].Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('|') || trimmed.StartsWith("|---", StringComparison.Ordinal))
            {
                continue;
            }

            var cells = trimmed.Trim('|').Split('|');
            if (cells.Length < 3)
            {
                continue;
            }

            var method = cells[0].Trim().Trim('`', ' ');
            var path = cells[1].Trim().Trim('`', ' ');
            if (method.Equals("Method", StringComparison.OrdinalIgnoreCase) || !path.StartsWith('/'))
            {
                continue;
            }

            rows.Add(new Row(method.ToUpperInvariant(), path, cells[2].Trim().Trim('`', ' ').ToLowerInvariant())
            {
                Class = cells.Length > 3 ? cells[3].Trim().ToLowerInvariant() : "",
            });
        }

        return rows;
    }

    public static string Normalise(string path) => "/" + Regex.Replace(path, @"\{[^}]*\}", "{}").Trim('/');
}

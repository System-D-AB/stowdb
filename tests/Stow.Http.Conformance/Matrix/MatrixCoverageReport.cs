using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Stow.Http.Conformance.Matrix;

public sealed record BoxMatrixStats(
    string Box,
    int TotalShapes,
    int Correct,
    int RefusedAdvertised,
    int RefusedUnadvertised,
    int Wrong,
    int Server5xx);

public static class MatrixCoverageReport
{
    public static void EmitReport(
        IReadOnlyList<BoxMatrixStats> stats,
        IReadOnlyList<ClassificationResult> allResults,
        string outputPath = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# HTTP Query Matrix Coverage Report");
        sb.AppendLine();
        sb.AppendLine($"> Generated at: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();
        sb.AppendLine("| box | shapes | correct | refused(adv) | refused(unadv) | wrong | 5xx |");
        sb.AppendLine("|---|---|---|---|---|---|---|");

        foreach (var s in stats)
        {
            sb.AppendLine($"| `{s.Box}` | {s.TotalShapes} | {s.Correct} | {s.RefusedAdvertised} | {s.RefusedUnadvertised} | {s.Wrong} | {s.Server5xx} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Unadvertised Refusals (Checked-in List)");
        sb.AppendLine();
        sb.AppendLine("| shape | status | code | remedy |");
        sb.AppendLine("|---|---|---|---|");

        var unadvertisedRefusals = allResults
            .Where(r => r.Outcome == MatrixOutcome.RefusedUnadvertised)
            .OrderBy(r => r.Shape.StableId)
            .ToList();

        foreach (var r in unadvertisedRefusals)
        {
            sb.AppendLine($"| `{r.Shape.StableId}` | {r.StatusCode} | `{r.ErrorCode}` | {r.Remedy} |");
        }

        var reportText = sb.ToString();

        if (string.IsNullOrEmpty(outputPath))
        {
            var baseDir = AppContext.BaseDirectory;
            var dir = new DirectoryInfo(baseDir);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
            {
                dir = dir.Parent;
            }

            if (dir != null)
            {
                var artifactDir = Path.Combine(dir.FullName, "artifacts", "conformance", "http");
                Directory.CreateDirectory(artifactDir);
                outputPath = Path.Combine(artifactDir, "http-matrix-coverage.md");
            }
        }

        if (!string.IsNullOrEmpty(outputPath))
        {
            try
            {
                File.WriteAllText(outputPath, reportText);
            }
            catch
            {
                // Best effort artifact generation
            }
        }
    }
}

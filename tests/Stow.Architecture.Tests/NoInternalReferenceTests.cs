using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Stow.Architecture.Tests;

/// <summary>
/// 229 R16.3. Crystal moved into the public tree from a local-only folder. Its code and tests may cite decision and
/// spec numbers and the public tech documents (<c>engineering/tech/algebra.md</c>, <c>crystal-engine.md</c>), but
/// never a path inside the local-only folder or a document that lives only there: a reader of the public repository
/// cannot follow it, and a test that reads it fails on every clone.
/// </summary>
public sealed class NoInternalReferenceTests
{
    // Spelled in pieces so this file does not match itself.
    private static readonly Regex[] Forbidden =
    [
        new(@"engineering[/\\]" + "internal", RegexOptions.IgnoreCase),
        new("\"engineering\"" + @"\s*,\s*" + "\"internal\"", RegexOptions.IgnoreCase),
        new("SPECIFI" + "CATION"),
        new("divergences" + @"\.json", RegexOptions.IgnoreCase),
        new("lab-" + "fixture", RegexOptions.IgnoreCase),
        new("Crystal" + @"\.slnx"),
    ];

    [Fact]
    public void Crystal_code_and_tests_name_no_internal_path_or_document()
    {
        var repo = RepoRoot();
        var roots = new[]
        {
            Path.Combine(repo, "src"),
            Path.Combine(repo, "tests"),
        };

        var offenders = new List<string>();
        foreach (var file in roots.SelectMany(SourceFiles))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (Forbidden.Any(pattern => pattern.IsMatch(lines[i])))
                {
                    offenders.Add($"{Path.GetRelativePath(repo, file)}:{i + 1}  {lines[i].Trim()}");
                }
            }
        }

        offenders.Should().BeEmpty("public Crystal files cite decisions and public documents only. Found:\n"
            + string.Join("\n", offenders));
    }

    /// <summary>Demonstrates the patterns catch what they are for, so the test above is not vacuous.</summary>
    [Theory]
    [InlineData("see engineering/" + "internal/crystal/SPEC.md")]
    [InlineData("Path.Combine(root, \"engineering\", \"" + "internal\")")]
    [InlineData("/// SPECIFI" + "CATION § 3.3")]
    [InlineData("var d = \"divergences" + ".json\";")]
    public void The_patterns_catch_internal_references(string line)
    {
        Forbidden.Any(pattern => pattern.IsMatch(line)).Should().BeTrue();
    }

    private static IEnumerable<string> SourceFiles(string root) =>
        Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                           || path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                           || path.EndsWith(".props", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                           && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test must locate the repository root");
        return dir!.FullName;
    }
}

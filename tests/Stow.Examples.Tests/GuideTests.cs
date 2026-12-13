using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Client;
using Stow.Client.Admin;
using Xunit;

namespace Stow.Examples.Tests;

/// <summary>
/// Spec 018 R5: the guide shows the code that runs. Every block in a page marked with an example is, character for
/// character, the <c>show</c> region of that example's file; every example appears in the guide; and no C# or
/// TypeScript appears in the guide unmarked. The StowDB.Client package's readme is held to the same rules (spec 020
/// R3.2). An example's file may have several <c>show</c> regions (a model and the calls on it); its block is them in
/// order, a blank line between.
/// </summary>
public sealed partial class GuideTests
{
    /// <summary><c>&lt;!-- example: name --&gt;</c> … <c>&lt;!-- /example --&gt;</c>, around one or two fenced blocks.</summary>
    [GeneratedRegex(@"<!-- example: (?<name>[a-z0-9/\-]+) -->(?<body>.*?)<!-- /example -->", RegexOptions.Singleline)]
    private static partial Regex Marked();

    [GeneratedRegex(@"^```(?<lang>[a-z]+)\r?\n(?<code>.*?)^```", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Fenced();

    [GeneratedRegex(@"^[ \t]*// #region show\r?\n(?<code>.*?)^[ \t]*// #endregion", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex ShowRegion();

    private static IEnumerable<(string Page, string Name, string Lang, string Code)> MarkedBlocks() =>
        GuidePages().SelectMany(page => Marked().Matches(File.ReadAllText(page)).SelectMany(m =>
            Fenced().Matches(m.Groups["body"].Value).Select(f =>
                (Path.GetFileName(page), m.Groups["name"].Value, f.Groups["lang"].Value, f.Groups["code"].Value))));

    private static IEnumerable<string> GuidePages() =>
        (Directory.Exists(Repo.Guide) ? Directory.EnumerateFiles(Repo.Guide, "*.md").OrderBy(p => p, StringComparer.Ordinal).AsEnumerable() : [])
        .Append(Repo.PackageReadme);

    /// <summary>The <c>show</c> region of an example in a language; null when the example has no file in it.</summary>
    private static string? Show(string name, string lang)
    {
        string? file = lang switch
        {
            "csharp" => Directory.EnumerateFiles(Repo.DotNet, "*.cs", SearchOption.AllDirectories)
                .FirstOrDefault(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                     && File.ReadAllText(f).Contains($"[Example(\"{name}\")]", StringComparison.Ordinal)),
            "ts" => Path.Combine(Repo.Node, name + ".ts") is var ts && File.Exists(ts) ? ts : null,
            _ => null,
        };
        if (file is null)
        {
            return null;
        }

        var regions = ShowRegion().Matches(File.ReadAllText(file));
        return regions.Count > 0
            ? string.Join("\n\n", regions.Select(r => Dedent(r.Groups["code"].Value)))
            : throw new InvalidOperationException($"{file} has no '// #region show'.");
    }

    /// <summary>The lines with their common indentation removed, and line endings as LF.</summary>
    private static string Dedent(string code)
    {
        var lines = code.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var indent = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        return string.Join("\n", lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
    }

    [Fact]
    public void Every_marked_block_is_its_examples_code()
    {
        var blocks = MarkedBlocks().ToList();
        blocks.Should().NotBeEmpty("the guide shows examples");
        foreach (var (page, name, lang, code) in blocks)
        {
            var show = Show(name, lang);
            show.Should().NotBeNull($"{page} marks '{name}' in {lang}, and that example has a file in {lang}");
            Dedent(code).Should().Be(show, $"{page}: the {lang} block of '{name}' is the code that runs");
        }
    }

    [Fact]
    public void Every_example_appears_in_the_guide()
    {
        var shown = MarkedBlocks().Select(b => (b.Name, b.Lang)).ToHashSet();
        var missing = Examples.All().Select(e => (e.Name, Lang: "csharp"))
            .Concat(Repo.TypeScriptExamples().Select(n => (Name: n, Lang: "ts")))
            .Where(e => !shown.Contains(e))
            .Select(e => $"{e.Name} ({e.Lang})")
            .ToList();
        missing.Should().BeEmpty("an example the guide does not show teaches no one");
    }

    [Fact]
    public void No_code_appears_in_the_guide_unmarked()
    {
        var unmarked = new List<string>();
        foreach (var page in GuidePages())
        {
            var outside = Marked().Replace(File.ReadAllText(page), "");
            unmarked.AddRange(Fenced().Matches(outside)
                .Where(f => f.Groups["lang"].Value is "csharp" or "cs" or "ts" or "typescript" or "js" or "javascript")
                .Select(f => $"{Path.GetFileName(page)}: an unmarked {f.Groups["lang"].Value} block"));
        }

        unmarked.Should().BeEmpty("C# and TypeScript in the guide come from an example that runs (R5.2)");
    }
}

/// <summary>
/// The C# model declares the indexes <c>examples/data/shop.json</c> lists, so the two languages run on the same
/// indexes: the C# scene declares from the model, the TypeScript scene from the file.
/// </summary>
[Collection("examples")]
public sealed class ShopModelTests(ExampleServer server)
{
    [Fact]
    public async Task The_model_declares_the_indexes_the_file_lists()
    {
        _ = server;
        await using var scene = await Scene.CreateAsync("model-agreement");
        using var file = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(Repo.Root, "examples", "data", "shop.json")));

        foreach (var box in file.RootElement.GetProperty("boxes").EnumerateObject())
        {
            var declared = (await scene.Shop.Box<object>(box.Name).ListIndexesAsync()).ValueOrThrow()
                .Select(Describe).OrderBy(d => d, StringComparer.Ordinal).ToList();
            var listed = box.Value.GetProperty("indexes").EnumerateArray()
                .Select(Describe).OrderBy(d => d, StringComparer.Ordinal).ToList();
            declared.Should().Equal(listed, $"the model and shop.json declare the same indexes on '{box.Name}'");
        }
    }

    private static string Describe(IndexInfo index) =>
        $"{index.Name} {(index.Kind == IndexKind.Range ? "range" : "equality")} unique={index.IsUnique} ignoreCase={index.FieldDetails.Any(f => f.IgnoreCase)} " +
        $"{(index.Direction ?? "ascending").ToLowerInvariant()} " +
        string.Join(",", index.FieldDetails.OrderBy(f => f.Position).Select(f => $"{f.Path}:{f.DeclaredType}"));

    private static string Describe(JsonElement index)
    {
        static string Text(JsonElement e, string name, string fallback) =>
            e.TryGetProperty(name, out var v) ? v.GetString()! : fallback;
        static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.GetBoolean();
        var direction = Text(index, "direction", "asc") is "desc" ? "descending" : "ascending";
        return $"{Text(index, "name", "")} {Text(index, "kind", "equality")} unique={Flag(index, "unique")} ignoreCase={Flag(index, "ignoreCase")} " +
               $"{direction} " +
               string.Join(",", index.GetProperty("fields").EnumerateArray().Select(f => $"{f.GetProperty("path").GetString()}:{f.GetProperty("type").GetString()}"));
    }
}

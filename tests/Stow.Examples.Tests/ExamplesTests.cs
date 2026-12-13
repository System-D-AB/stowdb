using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Stow.Examples.Tests;

/// <summary>
/// Spec 018 R6: every example of the guide, in C# and in TypeScript, runs against a real server and checks its own
/// answer. The examples run one at a time; each makes its own database.
/// </summary>
[Collection("examples")]
public sealed class ExamplesTests(ExampleServer server, ITestOutputHelper log)
{
    /// <summary>The minimum Node with type stripping (spec 018 R4.2).</summary>
    private static readonly Version MinimumNode = new(22, 6);

    /// <summary>
    /// The examples in one language only, each with its reason (design § 5). A name here must exist in the language it
    /// is listed for, so the list cannot go stale.
    /// </summary>
    private static readonly Dictionary<string, string> CSharpOnly = new()
    {
        ["indexes/declare-from-model"] = "TypeScript types do not exist at run time",
        ["package/first-steps"] = "the StowDB.Client package's readme, for .NET users (spec 020)",
    };

    private static readonly Dictionary<string, string> TypeScriptOnly = new()
    {
        ["queries/text-where"] = "the .NET client builds where from expressions, and has no text form (V79)",
        ["writes/numbers-a-double-cannot-hold"] = "C#'s decimal does not have the trap",
        ["indexes/array-of-objects"] = "the .NET client has no expression for a field inside a list of objects (a finding of spec 018)",
        ["queries/exists"] = "the .NET client has no expression for exists (a finding of spec 018)",
        ["queries/missing"] = "the .NET client has no expression for exists false (a finding of spec 018)",
        ["writes/idempotency-key"] = "the .NET client sends an idempotency key with every write by itself",
        ["refusals/shape-refused"] = "the .NET client refuses a negation before sending it (STOW002, at build time)",
        ["refusals/invalid-parameter"] = "its example is a text where, which the .NET client has no form for",
        ["refusals/payload-too-large"] = "the .NET client splits a large batch into allowed sizes by itself",
        ["refusals/unique-value-required"] = "a C# string property always holds a value; the refusal is for a document with none",
    };

    public static IEnumerable<object[]> CSharpExamples() => Examples.All().Select(e => new object[] { e.Name });

    public static IEnumerable<object[]> TypeScriptExamples() => Repo.TypeScriptExamples().Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(CSharpExamples))]
    public async Task Every_CSharp_example_answers_as_it_expects(string name)
    {
        var (_, type) = Examples.All().Single(e => e.Name == name);
        var output = new StringWriter();
        try
        {
            await Examples.RunAsync(name, type, output, CancellationToken.None);
        }
        finally
        {
            log.WriteLine(output.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(TypeScriptExamples))]
    public async Task Every_TypeScript_example_answers_as_it_expects(string name)
    {
        var node = await NodeVersionAsync();
        var args = new List<string>();
        if (node < new Version(23, 6))
        {
            args.Add("--experimental-strip-types");
            args.Add("--no-warnings");
        }

        args.Add(name + ".ts");
        var run = await Ran.RunAsync("node", args, Repo.Node, server.Environment);
        log.WriteLine(run.ToString());
        run.Exit.Should().Be(0, run.ToString());
    }

    [Fact]
    public async Task The_TypeScript_examples_type_check()
    {
        await NodeVersionAsync();
        var tsc = Path.Combine(Repo.Node, "node_modules", "typescript", "bin", "tsc");
        if (!File.Exists(tsc))
        {
            // The pinned compiler, from the committed lockfile. npm is a script on Windows, so it is run through the shell.
            var install = OperatingSystem.IsWindows()
                ? await Ran.RunAsync("cmd.exe", ["/c", "npm", "ci", "--no-audit", "--no-fund"], Repo.Node, timeout: TimeSpan.FromMinutes(5))
                : await Ran.RunAsync("npm", ["ci", "--no-audit", "--no-fund"], Repo.Node, timeout: TimeSpan.FromMinutes(5));
            install.Exit.Should().Be(0, install.ToString());
        }

        var check = await Ran.RunAsync("node", [tsc, "--noEmit", "-p", "."], Repo.Node);
        check.Exit.Should().Be(0, check.ToString());
    }

    [Fact]
    public void Both_languages_cover_the_same_examples()
    {
        var csharp = Examples.All().Select(e => e.Name).ToHashSet();
        var typescript = Repo.TypeScriptExamples().ToHashSet();

        csharp.Should().NotBeEmpty();
        csharp.Except(typescript).Except(CSharpOnly.Keys).Should().BeEmpty("every C# example has a TypeScript twin, or a reason it has none");
        typescript.Except(csharp).Except(TypeScriptOnly.Keys).Should().BeEmpty("every TypeScript example has a C# twin, or a reason it has none");
        CSharpOnly.Keys.Where(name => !csharp.Contains(name) || typescript.Contains(name)).Should().BeEmpty("a C#-only example exists in C# alone");
        TypeScriptOnly.Keys.Where(name => !typescript.Contains(name) || csharp.Contains(name)).Should().BeEmpty("a TypeScript-only example exists in TypeScript alone");
    }

    [Fact]
    public async Task Node_is_present()
    {
        (await NodeVersionAsync()).Should().BeGreaterThanOrEqualTo(MinimumNode);
    }

    /// <summary>Node's version; a missing or older Node fails the test, naming what is needed (spec 018 R6.3).</summary>
    private static async Task<Version> NodeVersionAsync()
    {
        Ran run;
        try
        {
            run = await Ran.RunAsync("node", ["--version"], Repo.Root);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException($"Node.js {MinimumNode} or later is needed to run the guide's TypeScript examples, and 'node' was not found.");
        }

        var match = Regex.Match(run.Output, @"v(\d+)\.(\d+)");
        var version = match.Success ? new Version(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : new Version(0, 0);
        if (version < MinimumNode)
        {
            throw new InvalidOperationException($"Node.js {MinimumNode} or later is needed to run the guide's TypeScript examples; this machine has {run.Output.Trim()}.");
        }

        return version;
    }
}

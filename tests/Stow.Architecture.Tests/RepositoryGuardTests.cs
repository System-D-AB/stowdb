using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace Stow.Architecture.Tests;

/// <summary>
/// The repository's shape, held by allowlists: what is allowed is named here, so anything else fails by name. A guard
/// written as a list of forbidden names protects only against the names someone thought of.
/// </summary>
public sealed class RepositoryGuardTests
{
    /// <summary>The approved packages. Adding one is a decision: it is added here and to Directory.Packages.props.</summary>
    private static readonly string[] ApprovedPackages =
    [
        "FluentAssertions", "FsCheck", "FsCheck.Xunit", "Microsoft.AspNetCore.OpenApi",
        "Microsoft.CodeAnalysis.Analyzers", "Microsoft.CodeAnalysis.CSharp",
        "Microsoft.CodeAnalysis.CSharp.Analyzer.Testing.XUnit", "Microsoft.CodeAnalysis.CSharp.CodeFix.Testing.XUnit",
        "Microsoft.CodeAnalysis.CSharp.Workspaces", "Microsoft.Extensions.DependencyInjection.Abstractions",
        "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Hosting.Abstractions", "Microsoft.Extensions.Http",
        "Microsoft.Extensions.Options", "Microsoft.NET.Test.Sdk", "NSubstitute",
        "SystemD.Crystal", "Vaxel.Analyzers", "Vaxel.AspNetCore", "xunit", "xunit.runner.visualstudio",

        // Spec 002 design § 1: the server executable's two service lifetimes and its rolling file logs.
        "Microsoft.Extensions.Hosting.Systemd", "Microsoft.Extensions.Hosting.WindowsServices",
        "Serilog.Extensions.Hosting", "Serilog.Sinks.Console", "Serilog.Sinks.File",
    ];

    /// <summary>The storage projects: the only ones the public projects may not reach.</summary>
    private static readonly string[] StorageProjects =
    [
        "Stow.Algebra", "Stow.Algebra.Reference", "Stow.Planning", "Stow.Execution", "Stow.Layout",
        "Stow.Storage.Kernel", "Stow.Storage.Crystal",
    ];

    [Fact]
    public void Every_project_and_namespace_starts_with_Stow()
    {
        var repo = RepoRoot();
        ProjectFiles(repo).Select(Path.GetFileNameWithoutExtension)
            .Where(name => !name!.StartsWith("Stow.", StringComparison.Ordinal))
            .Should().BeEmpty("every project is StowDB's and says so");

        var namespaces = SourceFiles(repo, "src", "tests", "samples")
            .SelectMany(file => File.ReadLines(file)
                .Select(line => Regex.Match(line, @"^\s*namespace\s+([\w.]+)"))
                .Where(match => match.Success)
                .Select(match => $"{Path.GetRelativePath(repo, file)}: {match.Groups[1].Value}"))
            .Where(entry => !Regex.IsMatch(entry, @": Stow(\.|$)"))
            .ToList();
        namespaces.Should().BeEmpty("every namespace starts with Stow");
    }

    [Fact]
    public void Packages_are_the_approved_set()
    {
        var repo = RepoRoot();
        var central = XDocument.Load(Path.Combine(repo, "Directory.Packages.props"))
            .Descendants("PackageVersion").Select(e => (string)e.Attribute("Include")!).OrderBy(n => n, StringComparer.Ordinal);
        central.Should().Equal(ApprovedPackages.OrderBy(n => n, StringComparer.Ordinal),
            "Directory.Packages.props holds exactly the approved packages");

        var unapproved = ProjectFiles(repo)
            .SelectMany(csproj => XDocument.Load(csproj).Descendants("PackageReference")
                .Select(e => (Project: Path.GetFileName(csproj), Package: (string)e.Attribute("Include")!)))
            .Where(r => !ApprovedPackages.Contains(r.Package))
            .Select(r => $"{r.Project}: {r.Package}");
        unapproved.Should().BeEmpty("a project references only approved packages");
    }

    /// <summary>
    /// Playbook § 7: no file carries the mark of the tool that produced it. A trailer or a "generated with" line is
    /// refused wherever it appears; the patterns are built from parts, so this file does not match itself.
    /// </summary>
    [Fact]
    public void No_file_carries_a_tools_mark()
    {
        var repo = RepoRoot();
        var marks = new Regex(
            string.Join("|", "Co-" + "Authored-By:", "Generated (with|by) " + "\\[", "\U0001F916"),
            RegexOptions.IgnoreCase);
        var extensions = new[] { ".cs", ".md", ".json", ".props", ".csproj", ".slnx", ".ps1", ".sh", ".bat", ".config", ".yml", ".yaml", ".cshtml", ".css", ".js", ".html", ".service" };
        var offenders = Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories)
            .Where(path => extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Where(path => !IsBuildOutput(path)
                && !path.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}artifacts{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => File.ReadLines(path).Select((line, n) => (path, line, n)))
            .Where(l => marks.IsMatch(l.line))
            .Select(l => $"{Path.GetRelativePath(repo, l.path)}:{l.n + 1}")
            .ToList();
        offenders.Should().BeEmpty("no file carries a co-author trailer or a tool's 'generated with' line (playbook § 7)");
    }

    /// <summary>
    /// Every package comes from nuget.org, for everyone. A feed on one machine's disk builds there and nowhere else, and
    /// two builds of one version (a local one and the published one) can differ.
    /// </summary>
    [Fact]
    public void Packages_come_from_nuget_org_only()
    {
        var config = XDocument.Load(Path.Combine(RepoRoot(), "NuGet.config"));
        var sources = config.Descendants("packageSources").Single();
        sources.Elements("clear").Should().ContainSingle("the machine's own feeds must not take part in a restore");
        sources.Elements("add").Select(e => (string)e.Attribute("value")!)
            .Should().Equal(["https://api.nuget.org/v3/index.json"], "nuget.org is the only package source");
    }

    /// <summary>The approved npm packages (spec 018): development tools only. Adding one is a decision, made here.</summary>
    private static readonly string[] ApprovedNpmPackages = ["typescript"];

    /// <summary>
    /// Spec 018: a <c>package.json</c> holds only approved packages, each pinned to an exact version, as development
    /// dependencies; nothing runs on a package at run time, and its lockfile is committed beside it.
    /// </summary>
    [Fact]
    public void Npm_packages_are_the_approved_set_pinned_and_for_development_only()
    {
        var repo = RepoRoot();
        var manifests = Directory.EnumerateFiles(repo, "package.json", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path) && !path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        manifests.Should().NotBeEmpty("the guide's TypeScript examples have one");
        foreach (var manifest in manifests)
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
            var name = Path.GetRelativePath(repo, manifest);
            json.RootElement.TryGetProperty("dependencies", out _).Should().BeFalse($"{name} has no run-time dependency");
            if (json.RootElement.TryGetProperty("devDependencies", out var dev))
            {
                foreach (var package in dev.EnumerateObject())
                {
                    ApprovedNpmPackages.Should().Contain(package.Name, $"{name} uses only approved npm packages");
                    package.Value.GetString().Should().MatchRegex(@"^\d+\.\d+\.\d+$", $"{name} pins {package.Name} to an exact version");
                }
            }

            File.Exists(Path.Combine(Path.GetDirectoryName(manifest)!, "package-lock.json")).Should().BeTrue($"{name} has its lockfile beside it");
        }
    }

    /// <summary>
    /// Spec 020 R2.2: StowDB.Client's dependencies. Adding one is a decision, made here; the package test holds the
    /// packed package to the same list.
    /// </summary>
    private static readonly string[] ClientPackageDependencies =
    [
        "Microsoft.Extensions.DependencyInjection.Abstractions", "Microsoft.Extensions.Hosting.Abstractions",
        "Microsoft.Extensions.Http", "Microsoft.Extensions.Options",
    ];

    /// <summary>
    /// Spec 020 R1.2 and R2: the .NET client is one package, independent of the server. <c>Stow.Client</c> references
    /// no project but the analyzer, and that only to pack it; the analyzer references no project and keeps Roslyn
    /// private; the client's packages are the named list; and no other project is a package.
    /// </summary>
    [Fact]
    public void The_client_package_stands_alone()
    {
        var repo = RepoRoot();
        var client = XDocument.Load(Path.Combine(repo, "src", "Stow.Client", "Stow.Client.csproj"));
        var analyzer = XDocument.Load(Path.Combine(repo, "src", "Stow.Analyzers", "Stow.Analyzers.csproj"));

        client.Descendants("ProjectReference")
            .Select(r => $"{Path.GetFileName((string)r.Attribute("Include")!)} ReferenceOutputAssembly={(string?)r.Attribute("ReferenceOutputAssembly")} PrivateAssets={(string?)r.Attribute("PrivateAssets")}")
            .Should().Equal(["Stow.Analyzers.csproj ReferenceOutputAssembly=false PrivateAssets=all"],
                "the client references no StowDB project; the analyzer is built to be packed, not referenced");
        analyzer.Descendants("ProjectReference").Should().BeEmpty("the analyzer references no StowDB project");

        client.Descendants("PackageReference").Select(r => (string)r.Attribute("Include")!).Order(StringComparer.Ordinal)
            .Should().Equal(ClientPackageDependencies, "the client's dependencies are the named list");
        analyzer.Descendants("PackageReference").Where(r => (string?)r.Attribute("PrivateAssets") != "all")
            .Select(r => (string)r.Attribute("Include")!)
            .Should().BeEmpty("Roslyn is private to the analyzer, never a dependency of the package");

        XDocument.Load(Path.Combine(repo, "Directory.Build.props")).Descendants("IsPackable").Select(e => e.Value)
            .Should().Equal(["false"], "no project is a package unless it says so");
        ProjectFiles(repo)
            .Where(csproj => XDocument.Load(csproj).Descendants("IsPackable").Any(e => e.Value.Trim() == "true"))
            .Select(Path.GetFileName)
            .Should().Equal(["Stow.Client.csproj"], "StowDB.Client is the one package");
    }

    [Theory]
    [InlineData("Stow.Engine")]
    [InlineData("Stow.Server")]
    [InlineData("Stow.Client")]
    [InlineData("Stow.Explorer")]
    [InlineData("Stow.Analyzers")]
    [InlineData("Stow.Hosting")]
    public void Public_projects_reach_no_storage_project(string project)
    {
        var repo = RepoRoot();
        var csproj = ProjectFiles(repo).Single(path => Path.GetFileNameWithoutExtension(path) == project);
        XDocument.Load(csproj).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension((string)e.Attribute("Include")!))
            .Where(StorageProjects.Contains)
            .Should().BeEmpty($"{project} sees storage only through IStowEngine");
        XDocument.Load(csproj).Descendants("PackageReference")
            .Select(e => (string)e.Attribute("Include")!)
            .Should().NotContain("SystemD.Crystal", $"{project} never references the storage kernel");
    }

    [Fact]
    public void Engine_references_nothing_but_the_framework()
    {
        var csproj = ProjectFiles(RepoRoot()).Single(path => Path.GetFileNameWithoutExtension(path) == "Stow.Engine");
        var doc = XDocument.Load(csproj);
        doc.Descendants("ProjectReference").Should().BeEmpty("IStowEngine's contract names no other project's types");
        doc.Descendants("PackageReference").Should().BeEmpty("IStowEngine's contract names no package's types");
    }

    /// <summary>Spec 008 R3.2: the engine contract is the server side's. These are the projects that may reference it.</summary>
    private static readonly string[] EngineReferencers =
    [
        "Stow.Server", "Stow.Storage.Crystal", "Stow.Server.Local", "Stow.Server.Tests", "Stow.Server.IntegrationTests",

        // Spec 006: the tools work offline on the engine's own records (BackupSet and the rest), as the server does.
        "Stow.Tools",

        // Spec 002 A1: the server's options name the engine contract's own values (DurabilityMode, AggregateLimits).
        "Stow.Hosting",
    ];

    /// <summary>
    /// Spec 002 A1: what the server executable and the tools share takes no web host. If <c>Stow.Hosting</c> gained
    /// ASP.NET Core, or the tools reached the server library, <c>stowdb</c> would carry a web server to read a file.
    /// </summary>
    [Fact]
    public void The_shared_hosting_library_and_the_tools_take_no_web_host()
    {
        var repo = RepoRoot();
        foreach (var project in new[] { "Stow.Hosting", "Stow.Tools" })
        {
            var csproj = XDocument.Load(ProjectFiles(repo).Single(path => Path.GetFileNameWithoutExtension(path) == project));
            ((string)csproj.Root!.Attribute("Sdk")!).Should().Be("Microsoft.NET.Sdk", $"{project} is not a web project");
            csproj.Descendants("FrameworkReference").Should().BeEmpty($"{project} takes no shared framework beyond the base one");
            csproj.Descendants("PackageReference").Should().BeEmpty($"{project} needs no package to read a configuration file");
        }

        ProjectReferences("Stow.Hosting").Should().Equal(["Stow.Engine"], "the shared library depends on the engine contract and nothing else");
        ProjectReferences("Stow.Tools").Should().BeEquivalentTo(
            ["Stow.Engine", "Stow.Hosting", "Stow.Storage.Crystal", "Stow.Client"],
            "the tools reach a running server through the client, never through the server library");
        ProjectReferences("Stow.Server").Should().Contain("Stow.Hosting", "the server takes its options from the shared library");
    }

    /// <summary>
    /// Spec 002 R1.1, R11.2: the server library has no entry point; the executables are the server (<c>stowdbs</c>),
    /// the tools (<c>stowdb</c>) and the development host (<c>stowdb-local</c>), and no two share a command name.
    /// </summary>
    [Fact]
    public void Each_executable_has_its_own_command_name()
    {
        var repo = RepoRoot();
        string Value(string project, string element) =>
            XDocument.Load(ProjectFiles(repo).Single(path => Path.GetFileNameWithoutExtension(path) == project))
                .Descendants(element).Select(e => e.Value).SingleOrDefault() ?? "";

        Value("Stow.Server.Host", "AssemblyName").Should().Be("stowdbs");
        Value("Stow.Tools", "AssemblyName").Should().Be("stowdb");
        Value("Stow.Server.Local", "ToolCommandName").Should().Be("stowdb-local", "V21 names the development tool; stowdb is the tools executable alone");
        Value("Stow.Server", "OutputType").Should().Be("Library");
    }

    [Fact]
    public void No_shared_abstractions_project_remains()
    {
        var repo = RepoRoot();
        ProjectFiles(repo).Select(Path.GetFileNameWithoutExtension)
            .Should().NotContain("Stow.Abstractions", "the client and the server own their types; the wire is the only contract (spec 008)");
        SourceFiles(repo, "src", "tests", "samples")
            .Where(file => File.ReadLines(file).Any(line => Regex.IsMatch(line, @"^\s*(namespace|using)\s+Stow\.Abstractions\b")))
            .Select(file => Path.GetRelativePath(repo, file))
            .Should().BeEmpty("no source file uses the retired Stow.Abstractions namespace");
    }

    [Fact]
    public void Client_references_no_StowDB_project()
    {
        // The analyzer is built to be packed inside the client's package (spec 020 R2.1): the client's assembly does
        // not reference it, and it is no dependency. The_client_package_stands_alone holds that reference's form.
        ProjectReferences("Stow.Client").Except(["Stow.Analyzers"]).Should().BeEmpty(
            "an application referencing Stow.Client takes in nothing else of StowDB's (spec 008 R2.1)");
    }

    [Fact]
    public void Engine_is_referenced_only_by_the_server_side()
    {
        ProjectFiles(RepoRoot())
            .Where(csproj => ProjectReferences(Path.GetFileNameWithoutExtension(csproj)!).Contains("Stow.Engine"))
            .Select(Path.GetFileNameWithoutExtension)
            .Except(EngineReferencers)
            .Should().BeEmpty("only the server side references the engine contract (spec 008 R3.2)");
    }

    [Fact]
    public void Explorer_references_the_client_only()
    {
        ProjectReferences("Stow.Explorer").Should().Equal(["Stow.Client"],
            "the Explorer is an application on the .NET client like any other (spec 008, V22)");
    }

    [Fact]
    public void Client_side_code_never_names_the_engine()
    {
        var repo = RepoRoot();
        var clientSide = SourceFiles(repo, Path.Combine("src", "Stow.Client"), Path.Combine("src", "Stow.Explorer"), "samples")
            .Concat(Directory.EnumerateFiles(Path.Combine(repo, "src", "Stow.Explorer"), "*.cshtml", SearchOption.AllDirectories));
        clientSide
            .Where(file => File.ReadLines(file).Any(line => Regex.IsMatch(line.Split("//")[0], @"^\s*@?using\s+Stow\.Engine\b|\bStow\.Engine\.")))
            .Select(file => Path.GetRelativePath(repo, file))
            .Should().BeEmpty("client-side code uses the client's own types, never the engine's (spec 008 R7.1)");
    }

    /// <summary>
    /// Spec 012 R2.2: a sample asks everything of StowDB through the client's typed API. No raw HTTP, no transport, no
    /// hand-built JSON: a sample shows the way an application is meant to work.
    /// </summary>
    [Fact]
    public void Samples_use_only_the_clients_typed_api()
    {
        var repo = RepoRoot();
        SourceFiles(repo, "samples")
            .SelectMany(file => File.ReadLines(file).Select((line, n) => (file, line: line.Split("//")[0], n)))
            .Where(l => Regex.IsMatch(l.line, @"\bHttpClient\b|\bStowHttpTransport\b|\.Transport\b|\bJsonDocument\b|\bJsonElement\b"))
            .Select(l => $"{Path.GetRelativePath(repo, l.file)}:{l.n + 1}: {l.line.Trim()}")
            .Should().BeEmpty("a sample talks to StowDB through Stow.Client's typed API only (spec 012 R2.2)");
    }

    private static List<string> ProjectReferences(string project)
    {
        var csproj = ProjectFiles(RepoRoot()).Single(path => Path.GetFileNameWithoutExtension(path) == project);
        return XDocument.Load(csproj).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(((string)e.Attribute("Include")!).Replace('\\', Path.DirectorySeparatorChar)))
            .ToList();
    }

    /// <summary>
    /// Playbook § 6, rule 1: no blocking wait on async work anywhere in <c>src</c>. Two places may, and say so: a
    /// <c>Dispose()</c> that bridges to <c>DisposeAsync()</c>, and bootstrap, marked by a comment on the line or the two
    /// before it.
    /// </summary>
    [Fact]
    public void Blocking_waits_appear_only_in_a_dispose_bridge_or_marked_bootstrap()
    {
        var repo = RepoRoot();
        var blocking = new Regex(@"\.GetAwaiter\(\)\.GetResult\(\)|\.Wait\(\)|(?<!\w)\.Result\b|\bTask\.Run\(");
        var offenders = new List<string>();
        foreach (var file in SourceFiles(repo, "src"))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var code = lines[i].Split("//")[0];
                if (!blocking.IsMatch(code))
                {
                    continue;
                }

                var context = string.Join('\n', lines.Skip(Math.Max(0, i - 2)).Take(Math.Min(3, i + 1)));
                var bootstrap = context.Contains("BOOTSTRAP", StringComparison.Ordinal);
                var disposeBridge = code.Contains("DisposeAsync()", StringComparison.Ordinal)
                    && lines.Take(i).Reverse().Take(4).Any(l => l.Contains("void Dispose()", StringComparison.Ordinal));
                if (!bootstrap && !disposeBridge)
                {
                    offenders.Add($"{Path.GetRelativePath(repo, file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        offenders.Should().BeEmpty("a blocking wait is allowed only in a Dispose bridge or marked bootstrap");
    }

    private static IEnumerable<string> ProjectFiles(string repo) =>
        new[] { "src", "tests", "samples" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(repo, folder), "*.csproj", SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path));

    private static IEnumerable<string> SourceFiles(string repo, params string[] folders) =>
        folders.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(repo, folder), "*.cs", SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path));

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Stow.slnx not found above the test output.");
    }
}

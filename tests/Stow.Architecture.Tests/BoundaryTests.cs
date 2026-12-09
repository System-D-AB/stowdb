using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Stow.Algebra;
using Stow.Execution;
using Stow.Planning;
using Stow.Layout;
using Stow.Storage.Kernel;
using FluentAssertions;
using Xunit;

namespace Stow.Architecture.Tests;

/// <summary>
/// Dependency direction, enforced on the built assemblies and on project files. StowDB's core (the algebra, its
/// reference evaluator, the planner, the executor, the layout and the kernel leaf) depends on nothing above it;
/// SystemD.Crystal is reached only through the kernel leaf and the engine adapter (V62).
/// </summary>
public sealed class BoundaryTests
{
    /// <summary>Among the core assemblies, only the kernel leaf references SystemD.Crystal, and it must, or the
    /// confinement is vacuous.</summary>
    [Fact]
    public void Only_the_kernel_leaf_among_the_core_references_SystemD_Crystal()
    {
        foreach (var assembly in CoreAssemblies())
        {
            var crystal = ReferencedNames(assembly).Where(name => name.Equals("SystemD.Crystal", StringComparison.Ordinal)).ToList();
            if (assembly.GetName().Name == "Stow.Storage.Kernel")
            {
                crystal.Should().NotBeEmpty("the kernel leaf must actually reference SystemD.Crystal");
            }
            else
            {
                crystal.Should().BeEmpty($"{assembly.GetName().Name} must reach SystemD.Crystal through the kernel leaf");
            }
        }
    }

    /// <summary>SystemD.Crystal is referenced by exactly the kernel leaf and the engine adapter.</summary>
    [Fact]
    public void Only_the_storage_projects_reference_SystemD_Crystal()
    {
        ProjectFiles(FindRepoRoot())
            .Where(csproj => PackageIds(csproj).Any(id => id.Equals("SystemD.Crystal", StringComparison.OrdinalIgnoreCase)))
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Should().Equal(["Stow.Storage.Crystal.csproj", "Stow.Storage.Kernel.csproj"]);
    }

    [Fact]
    public void Algebra_references_nothing_but_the_bcl()
    {
        ReferencedNames(typeof(AlgebraQuery).Assembly)
            .Where(name => !IsBcl(name))
            .Should().BeEmpty("Stow.Algebra is the shared vocabulary and must not depend on anything");
    }

    /// <summary>
    /// The reference evaluator is the algebra's definition in code (algebra.md § 6). If it referenced the extractor,
    /// the planner or the executor it would agree with their defects by construction.
    /// </summary>
    [Fact]
    public void The_reference_evaluator_references_only_the_algebra()
    {
        var csproj = ProjectFiles(FindRepoRoot()).Single(f => Path.GetFileName(f) == "Stow.Algebra.Reference.csproj");
        ProjectReferenceIncludes(csproj)
            .Select(Path.GetFileNameWithoutExtension)
            .Should().Equal(["Stow.Algebra"], "the definition must not share code with what it judges");
    }

    /// <summary>
    /// The core never references the server, the wire or the client; the adapter <c>Stow.Storage.Crystal</c> is the
    /// only project that joins the core to <c>IStowEngine</c>; and only the composition roots (the server executable
    /// <c>Stow.Server.Host</c>, the development host <c>Stow.Server.Local</c>, and the tools, <c>Stow.Tools</c>) and
    /// tests reference the adapter.
    /// </summary>
    [Fact]
    public void The_core_and_the_server_meet_only_in_the_adapter()
    {
        foreach (var assembly in CoreAssemblies())
        {
            ReferencedNames(assembly)
                .Where(name => name.StartsWith("Stow.", StringComparison.Ordinal) && !CoreProjects.Contains(name))
                .Should().BeEmpty($"{assembly.GetName().Name} must not reference the server, the wire or the client");
        }

        var repo = FindRepoRoot();
        foreach (var csproj in ProjectFiles(repo))
        {
            var file = Path.GetFileName(csproj);
            var project = Path.GetFileNameWithoutExtension(file);
            var references = ProjectReferenceIncludes(csproj).Select(Path.GetFileName).ToList();
            var isTest = csproj.Contains($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

            if (CoreProjects.Contains(project))
            {
                references.Where(name => !CoreProjects.Contains(Path.GetFileNameWithoutExtension(name!)))
                    .Should().BeEmpty($"{file} is StowDB's core and references only the core");
            }
            else if (file != "Stow.Storage.Crystal.csproj" && !isTest)
            {
                references.Where(name => CoreProjects.Contains(Path.GetFileNameWithoutExtension(name!)))
                    .Should().BeEmpty($"{file} must reach the core through Stow.Storage.Crystal");
            }

            if (references.Contains("Stow.Storage.Crystal.csproj") && !isTest)
            {
                // Spec 006 design § 3: the tools executable is a composition root too; it opens the engine to work offline.
                // Spec 002 design § 1: the server executable is the production composition root.
                file.Should().BeOneOf(["Stow.Server.Host.csproj", "Stow.Server.Local.csproj", "Stow.Tools.csproj"], "only a composition root constructs the engine");
            }
        }

        var solution = File.ReadAllText(Path.Combine(repo, "Stow.slnx"));
        foreach (var csproj in ProjectFiles(repo).Where(path => CoreProjects.Contains(Path.GetFileNameWithoutExtension(path))))
        {
            solution.Should().Contain(Path.GetFileName(csproj), "every core project builds in Stow.slnx");
        }
    }

    /// <summary>StowDB's core: the algebra, its reference evaluator, the planner, the executor, the layout and the kernel leaf.</summary>
    private static readonly HashSet<string> CoreProjects = new(StringComparer.Ordinal)
    {
        "Stow.Algebra", "Stow.Algebra.Reference", "Stow.Planning", "Stow.Execution", "Stow.Layout", "Stow.Storage.Kernel",
    };

    private static Assembly[] CoreAssemblies() =>
    [
        typeof(AlgebraQuery).Assembly,
        typeof(IOrderedStore).Assembly,
        typeof(KernelDatabase).Assembly,
        typeof(AlgebraPlanner).Assembly,
        typeof(QueryExecutor).Assembly,
    ];

    private static IEnumerable<string> ReferencedNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(name => name.Name ?? "")
            .Where(name => name.Length > 0);

    private static bool IsBcl(string name) =>
        name.Equals("System", StringComparison.Ordinal)
        || name.StartsWith("System.", StringComparison.Ordinal)
        || name.Equals("netstandard", StringComparison.Ordinal)
        || name.Equals("mscorlib", StringComparison.Ordinal);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find Stow.slnx walking up from " + AppContext.BaseDirectory);
    }

    private static IEnumerable<string> ProjectFiles(string repo) =>
        new[] { "src", "tests", "samples" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(repo, folder), "*.csproj", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                           && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> ProjectReferenceIncludes(string csproj) =>
        XDocument.Load(csproj)
            .Descendants()
            .Where(element => element.Name.LocalName == "ProjectReference")
            .Select(element => (string?)element.Attribute("Include") ?? "");

    private static IEnumerable<string> PackageIds(string csproj) =>
        XDocument.Load(csproj)
            .Descendants()
            .Where(element => element.Name.LocalName == "PackageReference")
            .Select(element => (string?)element.Attribute("Include") ?? "");
}

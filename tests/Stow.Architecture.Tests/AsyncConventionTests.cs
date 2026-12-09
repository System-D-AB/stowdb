using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Stow.Architecture.Tests;

/// <summary>
/// Playbook § 6 over the kernel leaf and the executor: SystemD.Crystal is synchronous native work, so the store and the
/// executor never block on async work and never fan storage work out with <c>Task.WhenAll</c>. The rule over all of
/// <c>src</c> is <see cref="RepositoryGuardTests"/>.
/// </summary>
public sealed class AsyncConventionTests
{
    [Fact]
    public void Kernel_store_does_not_block_on_async_or_fan_out_with_WhenAll()
    {
        var offenders = new List<string>();
        foreach (var (path, lines) in SourceFiles())
        {
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var blocking =
                    Regex.IsMatch(line, @"\.GetAwaiter\(\)\.GetResult\(\)")
                    || Regex.IsMatch(line, @"\.Wait\(\)")
                    || Regex.IsMatch(line, @"\bTask\.Run\(")
                    || Regex.IsMatch(line, @"\bTask\.WhenAll\(")
                    || Regex.IsMatch(line, @"(?<!\w)\.Result\b");
                if (!blocking)
                {
                    continue;
                }

                offenders.Add($"{Path.GetFileName(path)}:{i + 1}  {line.Trim()}");
            }
        }

        offenders.Should().BeEmpty(
            "SystemD.Crystal blocks inline. Task.Run and Task.WhenAll do not add threads. Found:\n"
            + string.Join("\n", offenders));
    }

    [Fact]
    public void The_async_facts_are_written_on_the_store()
    {
        var source = File.ReadAllText(Path.Combine(SourceRoot(), "BoxStore.cs"));
        source.Should().Contain("It buys no threads");
        source.Should().Contain("Never Task.WhenAll over store work expecting parallelism");
        source.Should().Contain("exactly 32x one query");
    }

    [Fact]
    public void The_executor_does_not_fan_out_store_work_with_WhenAll()
    {
        var offenders = new List<string>();
        var root = Path.Combine(RepoRoot(), "src", "Stow.Execution");
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var blocking =
                    Regex.IsMatch(line, @"\.GetAwaiter\(\)\.GetResult\(\)")
                    || Regex.IsMatch(line, @"\.Wait\(\)")
                    || Regex.IsMatch(line, @"\bTask\.Run\(")
                    || Regex.IsMatch(line, @"\bTask\.WhenAll\(")
                    || Regex.IsMatch(line, @"(?<!\w)\.Result\b");
                if (blocking)
                {
                    offenders.Add($"{Path.GetFileName(path)}:{i + 1}  {line.Trim()}");
                }
            }
        }

        offenders.Should().BeEmpty(
            "the executor reaches Crystal through the store. Task.WhenAll does not add threads. Found:\n"
            + string.Join("\n", offenders));

        var executor = File.ReadAllText(Path.Combine(root, "QueryExecutor.cs"));
        executor.Should().Contain("It buys no threads");
        executor.Should().Contain("Never Task.WhenAll over store work expecting parallelism");
        executor.Should().Contain("exactly 32x one query");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test must locate the repository root");
        return Path.Combine(dir!.FullName, "src", "Stow.Storage.Kernel");
    }

    private static IEnumerable<(string Path, string[] Lines)> SourceFiles() =>
        Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                           && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Select(path => (path, File.ReadAllLines(path)));
}

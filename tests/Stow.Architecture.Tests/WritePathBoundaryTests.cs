using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using Xunit;

namespace Stow.Architecture.Tests;

/// <summary>
/// 218 R1.1 / R1.6 / R2.4. The extractor is the only constructor of index entries,
/// fixtures are the only callers of the obsolete loader, and the commit sequence
/// is not the storage's own sequence.
/// </summary>
public sealed class WritePathBoundaryTests
{
    [Fact]
    public void Index_entries_are_constructed_only_in_the_extractor()
    {
        var hits = SourceFiles()
            .Where(file => File.ReadAllText(file).Contains("new IndexEntry(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        hits.Should().Equal("DocumentExtractor.cs");
    }

    [Fact]
    public void Src_does_not_call_the_obsolete_entry_loader()
    {
        var hits = SourceFiles()
            .Where(file => File.ReadAllText(file).Contains(".LoadAsync(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        hits.Should().BeEmpty();
    }

    [Fact]
    public void The_commit_sequence_is_StowDBs_own()
    {
        var hits = SourceFiles()
            .Where(file => File.ReadAllText(file).Contains("GetLatestSequenceNumber", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        hits.Should().BeEmpty();
    }

    /// <summary>
    /// 235 R4, R6.4. A write that asks for Sync commits Strict, and the sequence reservation always does, whatever the
    /// store's default durability: a reserved block must be on disk before any number in it is handed out. Recovering
    /// a torn WAL tail is SystemD.Crystal's, proven by its own kill tests per durability mode.
    /// </summary>
    [Fact]
    public void Synced_writes_and_sequence_reservations_commit_strict()
    {
        var database = File.ReadAllText(SourceFiles().Single(file => file.EndsWith("KernelDatabase.cs", StringComparison.Ordinal)));
        database.Should().Contain("batch.Commit(DurabilityMode.Strict)");
        var sequence = File.ReadAllText(SourceFiles().Single(file => file.EndsWith("SequenceBlock.cs", StringComparison.Ordinal)));
        sequence.Should().Contain("batch.Commit(DurabilityMode.Strict)");
    }

    private static string[] SourceFiles()
    {
        var core = new[] { "Stow.Algebra", "Stow.Algebra.Reference", "Stow.Planning", "Stow.Execution", "Stow.Layout", "Stow.Storage.Kernel" };
        return core.SelectMany(project => Directory.GetFiles(Path.Combine(RepoRoot(), "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Stow.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Stow.slnx was not found above " + AppContext.BaseDirectory);
    }
}

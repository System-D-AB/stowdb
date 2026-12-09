using System.Collections.Generic;
using Stow.Explorer.Services;

namespace Stow.Explorer.Shell;

/// <summary>What the shell's regions render from: the tree, the tabs, the status facts and the caller.</summary>
public sealed class ShellModel
{
    public required string ServerUrl { get; init; }
    public required WhoAmIResponse? Who { get; init; }
    public required TreeModel Tree { get; init; }
    public required TabsModel Tabs { get; init; }
    public required string Address { get; init; }
    public string Title { get; init; } = "StowDB Explorer";

    /// <summary>The breadcrumb: server, database, stow_box, as far as the address goes.</summary>
    public string? Db { get; init; }
    public string? Box { get; init; }

    /// <summary>Spec 007-0 R6.6: only what the last response said. Empty means nothing is shown.</summary>
    public IReadOnlyList<string> StatusFacts { get; init; } = [];

    public bool IsLocal => ServerUrl.Contains("127.0.0.1") || ServerUrl.Contains("localhost") || ServerUrl.Contains("::1");
}

public sealed class TreeModel
{
    public required string ServerUrl { get; init; }
    public List<TreeDatabase> Databases { get; init; } = new();
    public string? SelectedDb { get; init; }
    public string? SelectedBox { get; init; }
    public bool ServerSelected { get; init; }
    public string? Filter { get; init; }
    public bool PrincipalsSelected { get; init; }
    public bool OperationsSelected { get; init; }
}

public sealed class TreeDatabase
{
    public required string Name { get; init; }
    public bool IsInternal { get; init; }
    /// <summary>Loaded for the expanded database only; null means collapsed (children load on first expand).</summary>
    public List<BoxItem>? Boxes { get; init; }
    public bool Expanded => Boxes is not null;
}

public sealed class TabsModel
{
    public List<TabView> Tabs { get; init; } = new();
}

public sealed record TabView(OpenTab Tab, bool Selected, int Ordinal, string Title, string Subtitle);

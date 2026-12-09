using System.Collections.Generic;

namespace Stow.Explorer.Shell;

/// <summary>
/// Spec 007-0 design § 5: the client's ephemeral UI state, sent with every agent request as advisory input. Nothing
/// here is authority (R2.6): the database and stow_box of a request come from the address, never from a tab.
/// </summary>
public sealed record ShellSignals
{
    /// <summary>The open tabs, persisted per browser (<c>vx-persist="tabs"</c>).</summary>
    public List<OpenTab> Tabs { get; init; } = new();

    /// <summary>The index of the selected tab in <see cref="Tabs"/>; "open here" replaces it (R6.3).</summary>
    public int Selected { get; init; }

    /// <summary><c>auto</c>, <c>light</c> or <c>dark</c>; persisted.</summary>
    public string Theme { get; init; } = "auto";

    /// <summary>The tree's width in pixels, set by the resize island; persisted.</summary>
    public int TreeWidth { get; init; } = 280;

    /// <summary>Whether the navigation tree drawer is open below 1280 px (<c>vx-class:tree-open="treeOpen"</c>).</summary>
    public bool TreeOpen { get; init; }

    /// <summary>The text typed into an open guarded-delete dialog (<c>vx-bind="confirmText"</c>); checked again on the server.</summary>
    public string ConfirmText { get; init; } = "";

    /// <summary>True once the editor's text was changed and not yet saved; the selected tab shows a mark (007-0 D3).</summary>
    public bool DraftDirty { get; init; }

    /// <summary>True while a query request is in flight (<c>vx-indicator="querying"</c> on the query form); Run disables and the results dim.</summary>
    public bool Querying { get; init; }
}

/// <summary>
/// One open tab: a database, optionally a stow_box, and the Explorer address it last showed (never a wire path,
/// R1.7). The server tab is <c>Db = null</c>.
/// </summary>
public sealed record OpenTab(string? Db, string? Box, string Url)
{
    /// <summary>The tab's identity: one tab per (database, stow_box) unless duplicated.</summary>
    public string Key => $"{Db}/{Box}";

    public bool Is(string? db, string? box) =>
        string.Equals(Db, db, System.StringComparison.Ordinal) && string.Equals(Box, box, System.StringComparison.Ordinal);
}

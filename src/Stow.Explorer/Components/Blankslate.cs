namespace Stow.Explorer.Components;

/// <summary>An empty state (spec 007-0 R4.2, Feedback).</summary>
public sealed record Blankslate(string Title, string Body, string? ActionHref = null, string? ActionText = null);

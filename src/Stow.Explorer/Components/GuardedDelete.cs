using System.Collections.Generic;

namespace Stow.Explorer.Components;

/// <summary>A drop confirmed by typing the name (spec 007 R8.1, R8.2; 007-0 R4.2).</summary>
public sealed record GuardedDelete(
    string DialogId,
    string Title,
    string Consequence,
    string Name,
    string Action,
    string ConfirmLabel,
    IReadOnlyList<(string Name, string Value)> Hidden);

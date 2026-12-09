namespace Stow.Explorer.Shell;

/// <summary>
/// Spec 007-0 R6.1: the shell's patch targets. Each is present on every signed-in page, each is a <c>vx-region</c>,
/// and every <c>Patch</c> names them through these constants so a renamed region cannot be missed.
/// </summary>
public static class Regions
{
    public const string Tree = "tree";
    public const string Tabs = "tabs";
    public const string Pane = "pane";
    public const string Notices = "notices";
    public const string Status = "status";

    public static string Target(string id) => "#" + id;
}

using System;

namespace Stow.Engine;

/// <summary>
/// The rules for a database name, shared by every engine. A name is validated where databases are
/// created and opened, so the rule lives beside <see cref="ReservedNames"/> rather than in one engine.
/// </summary>
public static class DatabaseNameRules
{
    /// <summary>The instance database. It exists on every server and cannot be created, dropped or used for stow_boxes.</summary>
    public const string System = "-sys-";

    public const int MaxLength = 63;

    public static bool IsSystem(string name) =>
        string.Equals(name, System, StringComparison.OrdinalIgnoreCase);

    /// <summary>Validates a name a caller asks to create, drop or open.</summary>
    public static void ValidateUserDatabaseName(string name)
    {
        if (IsSystem(name))
        {
            throw new SystemDatabaseProtectedException("created");
        }

        ValidateStem(name);
    }

    public static void ValidateStem(string name)
    {
        if (!ReservedNames.IsAllowed(name, out var reason))
        {
            throw new InvalidNameException(name ?? "", reason);
        }

        if (name.Length > MaxLength)
        {
            throw new InvalidNameException(name, $"A database name may be at most {MaxLength} characters.");
        }

        if (name.IndexOf('.') >= 0)
        {
            throw new InvalidNameException(name, "A database name may not contain '.'.");
        }
    }
}

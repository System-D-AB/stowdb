namespace Stow.Tools;

/// <summary>
/// Spec 006 R6.2: 002's register (R1.7) and two of the tools' own. A scheduler alerts on anything but 0.
/// </summary>
public static class ExitCodes
{
    public const int Success = 0;

    /// <summary>Unexpected, an unknown verb, a server that could not be reached, or a cancelled verb.</summary>
    public const int Unexpected = 1;

    /// <summary>The command line is wrong or incomplete, or what it names does not exist or is refused by name.</summary>
    public const int ConfigurationInvalid = 2;

    /// <summary>The data directory holds no store, or a store or set of a format this build does not read.</summary>
    public const int DataDirectoryUnusable = 3;

    /// <summary>The token is refused, or lacks the admin role.</summary>
    public const int PrivilegeInsufficient = 4;

    /// <summary>A verify found damage, or a restore's check refused what it restored.</summary>
    public const int DamageFound = 7;

    /// <summary>A backup is running, or the backup root or the data directory is held by another process.</summary>
    public const int Busy = 8;
}

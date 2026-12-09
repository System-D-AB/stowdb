// Origin: Highway, src/Highway.Client.Hosting/ExitCodes.cs (spec 002 design § 2). Values 0 to 6 are kept: scripts
// and service managers rely on the numbers.
namespace Stow.Hosting;

/// <summary>
/// The exit codes of <c>stowdbs</c> (spec 002 R1.7). The tools use the same register and add two of their own
/// (spec 006 R6.2). The message printed with a code always names the cause.
/// </summary>
public static class ExitCodes
{
    /// <summary>Ran and stopped cleanly; a verb succeeded.</summary>
    public const int Success = 0;

    /// <summary>Unexpected failure, or a command line that names an unknown argument.</summary>
    public const int Unexpected = 1;

    /// <summary>The configuration is invalid; the message names the key.</summary>
    public const int ConfigurationInvalid = 2;

    /// <summary>The data directory is unusable: held by another process, of another storage format, or refused by its path.</summary>
    public const int DataDirectoryUnusable = 3;

    /// <summary>A service verb was run without the privilege it needs.</summary>
    public const int PrivilegeInsufficient = 4;

    /// <summary>The service is not in the state the verb needs: installed already, or not installed.</summary>
    public const int ServiceStateConflict = 5;

    /// <summary>The verb is not supported on this platform.</summary>
    public const int PlatformUnsupported = 6;
}

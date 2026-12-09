using System;
using System.Collections;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Stow.Hosting;
using Stow.Server.Auth;

namespace Stow.Server.Host;

/// <summary>
/// The first admin token (spec 002 R6, design § 5). On its first start against a store with no admin credential, the
/// server makes one and writes its token <b>once</b> to <c>admin.token</c> beside its configuration file, readable
/// only by the account the server runs as and Administrators. Afterwards the file is only read by people: the server
/// never needs it again, and deleting it does not revoke the token.
/// </summary>
internal static class FirstAdminToken
{
    public const string FileName = "admin.token";

    /// <summary>Set before the first start, it supplies the token instead of one being generated (R6.2).</summary>
    public const string Variable = "STOWDB_ADMIN_TOKEN";

    /// <summary>
    /// Makes the first admin credential when <paramref name="catalog"/> holds none, and returns the file its token was
    /// written to; null when an admin credential exists already, in which case nothing is read or written.
    /// </summary>
    public static string? Ensure(IAuthCatalog catalog, string directory, IDictionary environment)
    {
        if (catalog.HasAnyAdminCredential())
        {
            return null;   // R6.2: the variable is ignored once an admin credential exists
        }

        string token, id, secret;
        if (environment[Variable] is string supplied && !string.IsNullOrWhiteSpace(supplied))
        {
            token = supplied.Trim();
            if (!TokenHasher.TryParseToken(token, out id, out secret))
            {
                throw new ConfigurationException(
                    $"{Variable} is not a StowDB token. A token is written stow_<id>_<secret>; unset the variable to have the server generate one.");
            }
        }
        else
        {
            (token, id, secret) = TokenHasher.GenerateToken("admin");
        }

        // The file first: a credential whose token was never written down could not be used by anyone.
        var path = Path.Combine(directory, FileName);
        try
        {
            Directory.CreateDirectory(directory);
            Write(path, token);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ConfigurationException(
                $"The first admin token could not be written to '{path}': {e.Message} " +
                "The server keeps it beside its configuration file; make that folder writable by the account the server runs as.");
        }

        try
        {
            var salt = TokenHasher.GenerateSalt();
            catalog.SaveCredential(new CredentialRecord
            {
                Id = id,
                Kind = PrincipalKind.User,
                Salt = salt,
                Hash = TokenHasher.HashSecret(secret, salt),
                Grants = new() { ["*"] = StowRole.Admin },
                CreatedAt = DateTimeOffset.UtcNow,
            });
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        return path;
    }

    /// <summary>Writes <paramref name="token"/> to a new file that only the running account and Administrators can read.</summary>
    internal static void Write(string path, string token)
    {
        // A file left from an earlier store keeps its old permissions if it is opened; it is replaced instead.
        File.Delete(path);
        var bytes = Encoding.UTF8.GetBytes(token + Environment.NewLine);
        if (OperatingSystem.IsWindows())
        {
            WriteWindows(path, bytes);
            return;
        }

        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,   // 0600
        });
        stream.Write(bytes);
    }

    /// <summary>An ACL of two entries, the running identity and BUILTIN\Administrators, with inheritance removed.</summary>
    [SupportedOSPlatform("windows")]
    private static void WriteWindows(string path, byte[] bytes)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using (var identity = WindowsIdentity.GetCurrent())
        {
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));

        using var stream = new FileInfo(path).Create(
            FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, bufferSize: 4096, FileOptions.None, security);
        stream.Write(bytes);
    }
}

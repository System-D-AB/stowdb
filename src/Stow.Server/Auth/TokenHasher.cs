using System;
using System.Security.Cryptography;

namespace Stow.Server.Auth;

/// <summary>
/// Cryptographic token hasher and generator (R3.2, B1, B3).
/// <para>
/// V57 (spec 231): new and changed secrets are PBKDF2-HMAC-SHA512, 210 000 iterations, per-credential salt. Until
/// 2026-10-08 this class said PBKDF2 and computed one HMAC-SHA512; records made then carry
/// <see cref="LegacyScheme"/>, are verified that way once, and are rehashed on that successful use. The scheme is data
/// on each credential, never assumed. Comparison is constant time.
/// </para>
/// </summary>
public static class TokenHasher
{
    /// <summary>One HMAC-SHA512 of the secret under the salt: what every record was hashed with before V57.</summary>
    public const string LegacyScheme = "hmac-sha512";

    /// <summary>The current scheme: PBKDF2-HMAC-SHA512 with its iteration count in the name.</summary>
    public const string CurrentScheme = "pbkdf2-sha512-210000";

    public const int Iterations = 210_000;
    private const int SaltSize = 16;
    private const int HashSize = 64;

    /// <summary>
    /// Generates a new random cryptographic salt.
    /// </summary>
    public static byte[] GenerateSalt()
    {
        return RandomNumberGenerator.GetBytes(SaltSize);
    }

    /// <summary>
    /// Generates a secure random bearer token and its credential id.
    /// Format: stow_{id}_{secret}
    /// </summary>
    public static (string Token, string Id, string Secret) GenerateToken(string id = null)
    {
        var credentialId = string.IsNullOrWhiteSpace(id)
            ? Guid.NewGuid().ToString("N")[..12]
            : id.Trim();

        var secretBytes = RandomNumberGenerator.GetBytes(32);
        var secret = Convert.ToBase64String(secretBytes)
            .Replace("+", "-")
            .Replace("/", "_")
            .TrimEnd('=');

        var token = $"stow_{credentialId}_{secret}";
        return (token, credentialId, secret);
    }

    /// <summary>Hashes a secret with the current scheme, <see cref="CurrentScheme"/> (V57).</summary>
    public static byte[] HashSecret(string secret, byte[] salt)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(salt);

        return Rfc2898DeriveBytes.Pbkdf2(
            System.Text.Encoding.UTF8.GetBytes(secret), salt, Iterations, HashAlgorithmName.SHA512, HashSize);
    }

    /// <summary>The pre-V57 hash, kept only to verify records made with it until they are rehashed.</summary>
    public static byte[] HashSecretLegacy(string secret, byte[] salt)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(salt);

        return HMACSHA512.HashData(salt, System.Text.Encoding.UTF8.GetBytes(secret));
    }

    /// <summary>Verifies a secret hashed with the current scheme, in constant time (R3.5).</summary>
    public static bool VerifySecret(string secret, byte[] salt, byte[] expectedHash) =>
        VerifySecret(secret, salt, expectedHash, CurrentScheme);

    /// <summary>Verifies a secret under the scheme its record carries, in constant time.</summary>
    public static bool VerifySecret(string secret, byte[] salt, byte[] expectedHash, string scheme)
    {
        if (string.IsNullOrEmpty(secret) || salt == null || expectedHash == null)
            return false;

        var computedHash = string.Equals(scheme, LegacyScheme, StringComparison.Ordinal)
            ? HashSecretLegacy(secret, salt)
            : HashSecret(secret, salt);
        return CryptographicOperations.FixedTimeEquals(computedHash, expectedHash);
    }

    /// <summary>
    /// Parses a bearer token of form stow_{id}_{secret}.
    /// Returns true if well-formed.
    /// </summary>
    public static bool TryParseToken(string token, out string id, out string secret)
    {
        id = null;
        secret = null;

        if (string.IsNullOrWhiteSpace(token))
            return false;

        token = token.Trim();
        if (!token.StartsWith("stow_", StringComparison.OrdinalIgnoreCase))
            return false;

        var remainder = token.Substring(5);
        var firstUnderscore = remainder.IndexOf('_');
        if (firstUnderscore <= 0 || firstUnderscore >= remainder.Length - 1)
            return false;

        id = remainder.Substring(0, firstUnderscore);
        secret = remainder.Substring(firstUnderscore + 1);
        return true;
    }
}

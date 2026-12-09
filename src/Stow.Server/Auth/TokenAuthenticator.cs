using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Stow.Server.Observability;

namespace Stow.Server.Auth;

/// <summary>
/// Result of token authentication.
/// </summary>
public readonly struct AuthResult
{
    public bool IsSuccess { get; }
    public Principal Principal { get; }
    public string FailureReason { get; }

    private AuthResult(bool success, Principal principal, string reason)
    {
        IsSuccess = success;
        Principal = principal;
        FailureReason = reason;
    }

    public static AuthResult Success(Principal principal) =>
        new(true, principal, null);

    public static AuthResult Failure(string reason = "Invalid or expired authentication credentials.") =>
        new(false, null, reason);
}

/// <summary>
/// Authenticator for Bearer tokens against the catalog (R3, B2, B3, B6).
/// Performs constant-time comparison, uniform failure response, and never logs tokens.
/// <para>
/// V57 (spec 231): a token verified once is remembered in <see cref="VerifiedTokenCache"/>, so only its first use pays
/// the slow hash; the principal, with its grants, is always the catalogue's current record. A credential still on the
/// old hash scheme is rehashed on its next successful use, through <see cref="AuthenticateRequestAsync"/>.
/// </para>
/// </summary>
public sealed class TokenAuthenticator
{
    private readonly IAuthCatalog _catalog;
    private readonly VerifiedTokenCache _cache;
    private static readonly byte[] DummySalt = new byte[16];
    private static readonly byte[] DummyHash = new byte[64];

    public TokenAuthenticator(IAuthCatalog catalog, VerifiedTokenCache cache = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _cache = cache ?? new VerifiedTokenCache();
    }

    public VerifiedTokenCache Cache => _cache;

    /// <summary>
    /// Authenticates an opaque bearer token.
    /// Returns uniform failure result if the token is invalid, malformed, or revoked.
    /// </summary>
    public AuthResult Authenticate(string bearerToken) => Verify(bearerToken, out _);

    /// <summary>
    /// Authenticates, and upgrades a credential still on the old hash scheme (V57): the secret just verified is hashed
    /// with the current scheme and saved over the latest copy of the record, so a grant made meanwhile is kept.
    /// </summary>
    public async Task<AuthResult> AuthenticateRequestAsync(HttpContext context, ILogger logger = null)
    {
        var token = BearerOf(context);
        (string CredentialId, string Secret)? upgrade = null;
        var result = token is null ? AuthResult.Failure() : Verify(token, out upgrade);
        if (!result.IsSuccess)
        {
            Fail(context, logger, token is null);
            return result;
        }

        if (upgrade is { } pending)
        {
            var latest = _catalog.GetCredential(pending.CredentialId);
            if (latest is not null && string.Equals(latest.HashScheme, TokenHasher.LegacyScheme, StringComparison.Ordinal))
            {
                var salt = TokenHasher.GenerateSalt();
                var hash = TokenHasher.HashSecret(pending.Secret, salt);
                await _catalog.SaveCredentialAsync(new CredentialRecord
                {
                    Id = latest.Id,
                    Kind = latest.Kind,
                    Salt = salt,
                    Hash = hash,
                    HashScheme = TokenHasher.CurrentScheme,
                    Grants = latest.Grants,
                    CreatedAt = latest.CreatedAt,
                }, context.RequestAborted).ConfigureAwait(false);
                _cache.Add(VerifiedTokenCache.KeyOf(token), latest.Id, VerifiedTokenCache.FingerprintOf(hash));
            }
        }

        return result;
    }

    /// <summary>
    /// Extracts and authenticates bearer token from HTTP request context. Does not upgrade old hashes; the access
    /// middleware's <see cref="AuthenticateRequestAsync"/> does.
    /// </summary>
    public AuthResult AuthenticateRequest(HttpContext context, ILogger logger = null)
    {
        var token = BearerOf(context);
        var result = token is null ? AuthResult.Failure() : Verify(token, out _);
        if (!result.IsSuccess)
        {
            Fail(context, logger, token is null);
        }

        return result;
    }

    private AuthResult Verify(string bearerToken, out (string CredentialId, string Secret)? upgrade)
    {
        upgrade = null;
        if (string.IsNullOrWhiteSpace(bearerToken))
        {
            // Execute dummy computation to mitigate timing differential
            TokenHasher.VerifySecret("dummy", DummySalt, DummyHash);
            return AuthResult.Failure();
        }

        // A token that verified before, against the credential's current hash: no slow hash (V57).
        var key = VerifiedTokenCache.KeyOf(bearerToken);
        var cachedId = _cache.PeekCredential(key);
        if (cachedId is not null)
        {
            var cached = _catalog.GetCredential(cachedId);
            if (cached is not null && _cache.TryGet(key, VerifiedTokenCache.FingerprintOf(cached.Hash), out _))
            {
                return AuthResult.Success(cached.ToPrincipal());
            }
        }

        if (!TokenHasher.TryParseToken(bearerToken, out var id, out var secret))
        {
            TokenHasher.VerifySecret("dummy", DummySalt, DummyHash);
            return AuthResult.Failure();
        }

        var cred = _catalog.GetCredential(id);
        if (cred == null)
        {
            // Dummy computation so non-existent tokens take same verification time as existing tokens
            TokenHasher.VerifySecret(secret, DummySalt, DummyHash);
            return AuthResult.Failure();
        }

        if (!TokenHasher.VerifySecret(secret, cred.Salt, cred.Hash, cred.HashScheme))
        {
            return AuthResult.Failure();
        }

        _cache.Add(key, cred.Id, VerifiedTokenCache.FingerprintOf(cred.Hash));
        if (string.Equals(cred.HashScheme, TokenHasher.LegacyScheme, StringComparison.Ordinal))
        {
            upgrade = (cred.Id, secret);
        }

        return AuthResult.Success(cred.ToPrincipal());
    }

    private static string BearerOf(HttpContext context)
    {
        var authHeader = context.Request.Headers.Authorization.ToString();
        return string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? null
            : authHeader.Substring(7).Trim();
    }

    private static void Fail(HttpContext context, ILogger logger, bool missingHeader)
    {
        Counters.Increment(CounterKey.AuthFailures);

        // R3.2, R7.5, B6: Log remote IP ONLY — NEVER log or format the token.
        logger?.LogWarning(
            missingHeader
                ? "Authentication failed for source IP: {RemoteIp} - Missing Bearer header."
                : "Authentication failed for source IP: {RemoteIp} - Invalid credentials.",
            context.Connection.RemoteIpAddress);
    }
}

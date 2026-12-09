using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Stow.Server.Auth;
using Xunit;

namespace Stow.Server.Tests;

/// <summary>Spec 231 R9 (V57): PBKDF2 for new secrets, old hashes upgraded on use, and the verified-token cache.</summary>
public sealed class SecretHashingAndCacheTests
{
    private static (AuthCatalog Catalog, TokenAuthenticator Authenticator) Server()
    {
        var catalog = new AuthCatalog();
        return (catalog, new TokenAuthenticator(catalog));
    }

    private static CredentialRecord Credential(string id, string secret, bool legacy = false)
    {
        var salt = TokenHasher.GenerateSalt();
        return new CredentialRecord
        {
            Id = id,
            Salt = salt,
            Hash = legacy ? TokenHasher.HashSecretLegacy(secret, salt) : TokenHasher.HashSecret(secret, salt),
            HashScheme = legacy ? TokenHasher.LegacyScheme : TokenHasher.CurrentScheme,
            Grants = new() { ["shop"] = StowRole.Reader },
        };
    }

    private static HttpContext Request(string token)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + token;
        return context;
    }

    [Fact]
    public void New_secrets_are_PBKDF2_SHA512_210000()
    {
        var salt = TokenHasher.GenerateSalt();
        var expected = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            System.Text.Encoding.UTF8.GetBytes("s3cret"), salt, 210_000, System.Security.Cryptography.HashAlgorithmName.SHA512, 64);
        TokenHasher.HashSecret("s3cret", salt).Should().Equal(expected);
        new CredentialRecord().HashScheme.Should().Be(TokenHasher.CurrentScheme);
        TokenHasher.CurrentScheme.Should().Contain("210000");
    }

    [Fact]
    public async Task An_old_hash_verifies_once_is_upgraded_and_the_token_keeps_working()
    {
        var (catalog, authenticator) = Server();
        catalog.SaveCredential(Credential("old", "pw", legacy: true));

        var first = await authenticator.AuthenticateRequestAsync(Request("stow_old_pw"));
        first.IsSuccess.Should().BeTrue();
        var upgraded = catalog.GetCredential("old");
        upgraded.HashScheme.Should().Be(TokenHasher.CurrentScheme);
        TokenHasher.VerifySecret("pw", upgraded.Salt, upgraded.Hash).Should().BeTrue();
        upgraded.Grants.Should().ContainKey("shop", "the upgrade keeps the grants");

        var fresh = new TokenAuthenticator(catalog);
        (await fresh.AuthenticateRequestAsync(Request("stow_old_pw"))).IsSuccess.Should().BeTrue("the same token, now on the new hash");
        (await fresh.AuthenticateRequestAsync(Request("stow_old_wrong"))).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void A_verified_token_is_remembered_and_skips_the_slow_hash()
    {
        var (catalog, authenticator) = Server();
        catalog.SaveCredential(Credential("u", "pw"));

        var slow = Stopwatch.StartNew();
        authenticator.Authenticate("stow_u_pw").IsSuccess.Should().BeTrue();
        slow.Stop();
        authenticator.Cache.Count.Should().Be(1);

        var fast = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            authenticator.Authenticate("stow_u_pw").IsSuccess.Should().BeTrue();
        }

        fast.Stop();
        fast.Elapsed.Should().BeLessThan(slow.Elapsed, "100 cached verifications cost less than one PBKDF2");
    }

    [Fact]
    public void Grants_are_read_fresh_and_a_changed_secret_or_a_deleted_user_misses()
    {
        var (catalog, authenticator) = Server();
        catalog.SaveCredential(Credential("u", "pw"));
        authenticator.Authenticate("stow_u_pw").Principal.GetRole("shop").Should().Be(StowRole.Reader);

        var current = catalog.GetCredential("u");
        current.Grants = new() { ["shop"] = StowRole.Writer };
        authenticator.Authenticate("stow_u_pw").Principal.GetRole("shop").Should().Be(StowRole.Writer, "grants are never cached");

        catalog.SaveCredential(Credential("u", "new-pw"));
        authenticator.Authenticate("stow_u_pw").IsSuccess.Should().BeFalse("the old secret's cache entry no longer matches the stored hash");
        authenticator.Authenticate("stow_u_new-pw").IsSuccess.Should().BeTrue();

        catalog.DeleteCredential("u");
        authenticator.Authenticate("stow_u_new-pw").IsSuccess.Should().BeFalse("a deleted user is gone at once");
    }

    [Fact]
    public void Failures_are_never_cached_and_the_cache_is_bounded()
    {
        var (catalog, authenticator) = Server();
        catalog.SaveCredential(Credential("u", "pw"));
        authenticator.Authenticate("stow_u_wrong").IsSuccess.Should().BeFalse();
        authenticator.Authenticate("stow_nobody_pw").IsSuccess.Should().BeFalse();
        authenticator.Cache.Count.Should().Be(0);

        var cache = new VerifiedTokenCache(capacity: 2);
        cache.Add("a", "1", "f");
        cache.Add("b", "2", "f");
        cache.TryGet("a", "f", out _).Should().BeTrue();
        cache.Add("c", "3", "f");
        cache.Count.Should().Be(2);
        cache.TryGet("b", "f", out _).Should().BeFalse("the least recently used entry was evicted");
        cache.TryGet("a", "f", out _).Should().BeTrue();
    }
}

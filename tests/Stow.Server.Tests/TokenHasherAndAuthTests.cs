using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Stow.Server.Auth;
using Stow.Server.Observability;
using Xunit;


namespace Stow.Server.Tests;

public class TokenHasherAndAuthTests
{
    private sealed class InMemoryAuthCatalog : IAuthCatalog
    {
        private readonly Dictionary<string, CredentialRecord> _records = new(StringComparer.Ordinal);

        public CredentialRecord GetCredential(string id) =>
            _records.TryGetValue(id, out var r) ? r : null;

        public void SaveCredential(CredentialRecord credential) =>
            _records[credential.Id] = credential;

        public bool DeleteCredential(string id) =>
            _records.Remove(id);

        public bool HasAnyAdminCredential() =>
            _records.Values.Any(r => r.ToPrincipal().IsAdmin);

        public IReadOnlyList<CredentialRecord> ListCredentials() =>
            _records.Values.ToList();
    }

    [Fact]
    public void TokenHasher_HashAndVerify_DeterministicAndAccurate()
    {
        var (token, id, secret) = TokenHasher.GenerateToken("test-user");
        token.Should().StartWith("stow_test-user_");
        id.Should().Be("test-user");

        var salt = TokenHasher.GenerateSalt();
        var hash = TokenHasher.HashSecret(secret, salt);

        TokenHasher.VerifySecret(secret, salt, hash).Should().BeTrue();
        TokenHasher.VerifySecret("wrong-secret", salt, hash).Should().BeFalse();
    }

    [Fact]
    public void TokenAuthenticator_ValidToken_ReturnsPrincipal()
    {
        var catalog = new InMemoryAuthCatalog();
        var (token, id, secret) = TokenHasher.GenerateToken("alice");
        var salt = TokenHasher.GenerateSalt();
        var hash = TokenHasher.HashSecret(secret, salt);

        catalog.SaveCredential(new CredentialRecord
        {
            Id = id,
            Kind = PrincipalKind.User,
            Salt = salt,
            Hash = hash,
            Grants = new Dictionary<string, StowRole> { ["crm"] = StowRole.Writer }
        });

        var authenticator = new TokenAuthenticator(catalog);
        var result = authenticator.Authenticate(token);

        result.IsSuccess.Should().BeTrue();
        result.Principal.Should().NotBeNull();
        result.Principal.Name.Should().Be("alice");
        result.Principal.Kind.Should().Be(PrincipalKind.User);
        result.Principal.GetRole("crm").Should().Be(StowRole.Writer);
    }

    [Fact]
    public void TokenAuthenticator_RevokedCredential_ImmediatelyFails()
    {
        var catalog = new InMemoryAuthCatalog();
        var (token, id, secret) = TokenHasher.GenerateToken("bob");
        var salt = TokenHasher.GenerateSalt();
        var hash = TokenHasher.HashSecret(secret, salt);

        catalog.SaveCredential(new CredentialRecord
        {
            Id = id,
            Kind = PrincipalKind.User,
            Salt = salt,
            Hash = hash,
            Grants = new Dictionary<string, StowRole> { ["orders"] = StowRole.Reader }
        });

        var authenticator = new TokenAuthenticator(catalog);
        authenticator.Authenticate(token).IsSuccess.Should().BeTrue();

        // Immediate revocation: delete the record (R3.3, B4)
        catalog.DeleteCredential(id);

        var revokedResult = authenticator.Authenticate(token);
        revokedResult.IsSuccess.Should().BeFalse();
        revokedResult.Principal.Should().BeNull();
        revokedResult.FailureReason.Should().Be("Invalid or expired authentication credentials.");
    }

    [Fact]
    public void TokenAuthenticator_UnknownVsRevoked_UniformFailureResponse()
    {
        var catalog = new InMemoryAuthCatalog();
        var authenticator = new TokenAuthenticator(catalog);

        var unknownResult = authenticator.Authenticate("stow_nonexistent_secret12345");
        var malformedResult = authenticator.Authenticate("bad-token");

        unknownResult.IsSuccess.Should().BeFalse();
        malformedResult.IsSuccess.Should().BeFalse();

        // R3.5, B3: Uniform response
        unknownResult.FailureReason.Should().Be(malformedResult.FailureReason);
        unknownResult.FailureReason.Should().Be("Invalid or expired authentication credentials.");
    }

    [Fact]
    public void TokenAuthenticator_NodeCredential_PreservesNodeKind()
    {
        var catalog = new InMemoryAuthCatalog();
        var (token, id, secret) = TokenHasher.GenerateToken("replica-node-1");
        var salt = TokenHasher.GenerateSalt();
        var hash = TokenHasher.HashSecret(secret, salt);

        catalog.SaveCredential(new CredentialRecord
        {
            Id = id,
            Kind = PrincipalKind.Node, // R3.4, B5
            Salt = salt,
            Hash = hash,
            Grants = new Dictionary<string, StowRole> { ["*"] = StowRole.Admin }
        });

        var authenticator = new TokenAuthenticator(catalog);
        var result = authenticator.Authenticate(token);

        result.IsSuccess.Should().BeTrue();
        result.Principal.Kind.Should().Be(PrincipalKind.Node);
    }

    [Fact]
    public void TokenAuthenticator_AuthFailure_NeverLogsToken()
    {
        var catalog = new InMemoryAuthCatalog();
        var authenticator = new TokenAuthenticator(catalog);
        var logger = Substitute.For<ILogger>();

        var context = new DefaultHttpContext();
        var secretRawToken = "stow_sensitiveuser_SuperSecretToken123456789";
        context.Request.Headers.Authorization = $"Bearer {secretRawToken}";
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.42");

        var result = authenticator.AuthenticateRequest(context, logger);
        result.IsSuccess.Should().BeFalse();

        // R3.2, R7.5, B6: Token must NEVER appear in logged messages or arguments
        logger.Received().Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Is<object>(v => !v.ToString().Contains(secretRawToken) && v.ToString().Contains("10.0.0.42")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception, string>>());
    }
}

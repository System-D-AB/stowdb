using System;
using FluentAssertions;
using Stow.Client;
using Xunit;

namespace Stow.Client.Tests.ErrorHandling;

public class StowResultTests
{
    [Fact]
    public void Success_ReturnsValue_AndDoesNotThrow()
    {
        var result = StowResult<string>.Success("hello", revision: 42);

        result.IsSuccess.Should().BeTrue();
        result.IsFailure.Should().BeFalse();
        result.Value.Should().Be("hello");
        result.Revision.Should().Be(42);
        result.ValueOrThrow().Should().Be("hello");
    }

    [Fact]
    public void Failure_ThrowsStowDomainException_OnValueOrThrow()
    {
        var error = new StowErrorDetails("not_found", "Document was not found", "orders", "id", remedy: "Check ID", statusCode: 404);
        var result = StowResult<string>.Failure(error);

        result.IsSuccess.Should().BeFalse();
        result.IsFailure.Should().BeTrue();
        result.Value.Should().BeNull();
        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be("not_found");
        result.StatusCode.Should().Be(404);

        var act = () => result.ValueOrThrow();
        act.Should().Throw<StowDomainException>()
            .WithMessage("*[not_found]*Document was not found*")
            .Which.Error.Code.Should().Be("not_found");
    }

    [Fact]
    public void TryGetValue_ExtractsValue_WhenSuccess()
    {
        var result = StowResult<int>.Success(123);

        result.TryGetValue(out var val).Should().BeTrue();
        val.Should().Be(123);
    }

    [Fact]
    public void TryGetValue_ReturnsFalse_WhenFailure()
    {
        var result = StowResult<int>.Failure(new StowErrorDetails("conflict", "something failed"));

        result.TryGetValue(out var val).Should().BeFalse();
        val.Should().Be(0);
    }

    [Fact]
    public void Match_ExecutesCorrectBranch()
    {
        var success = StowResult<string>.Success("ok");
        var failure = StowResult<string>.Failure(new StowErrorDetails("conflict", "failed"));

        success.Match(v => $"Success: {v}", e => $"Error: {e.Message}")
            .Should().Be("Success: ok");

        failure.Match(v => $"Success: {v}", e => $"Error: {e.Message}")
            .Should().Be("Error: failed");
    }

    [Fact]
    public void NonGeneric_StowResult_ThrowsOnFailure()
    {
        var success = StowResult.Success();
        success.IsSuccess.Should().BeTrue();
        success.ThrowIfFailed();

        var failure = StowResult.Failure(new StowErrorDetails("conflict", "Version conflict", statusCode: 412));
        failure.IsFailure.Should().BeTrue();
        failure.StatusCode.Should().Be(412);

        var act = () => failure.ThrowIfFailed();
        act.Should().Throw<StowDomainException>()
            .Which.Error.Code.Should().Be("conflict");
    }
}

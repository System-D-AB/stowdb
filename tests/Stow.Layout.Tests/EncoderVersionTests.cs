using Stow.Layout.Encoding;
using FluentAssertions;
using Xunit;

namespace Stow.Layout.Tests;

public sealed class EncoderVersionTests
{
    [Fact]
    public void Matching_version_is_accepted()
    {
        var act = () => EncoderVersion.RequireMatch("articles", EncoderVersion.Current);
        act.Should().NotThrow();
    }

    /// <summary>
    /// Writes as v1 and reads as v2. The refusal names the index and the rebuild.
    /// The happy path is the other test.
    /// </summary>
    [Fact]
    public void A_version_mismatch_is_refused_by_name_with_the_rebuild()
    {
        var act = () => EncoderVersion.RequireMatch("articles", storedVersion: 1, runningVersion: 2);
        act.Should().Throw<EncoderMismatchException>()
            .WithMessage("index 'articles' was built with encoder v1, this build writes v2; rebuild required");
    }
}

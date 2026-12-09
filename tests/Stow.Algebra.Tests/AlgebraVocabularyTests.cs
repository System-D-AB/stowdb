using Stow.Algebra;
using FluentAssertions;
using Xunit;

namespace Stow.Algebra.Tests;

public sealed class AlgebraVocabularyTests
{
    [Fact]
    public void Contains_is_a_restriction_and_all_composes_restrictions()
    {
        Predicate contains = new ArrayContains("categories");
        var query = new AlgebraQuery(
            new Composition(CompositionKind.All, new[] { contains }),
            new SortKey("id", SortDirection.Ascending),
            Take: 50,
            After: null);

        query.Where.Should().BeOfType<Composition>()
            .Which.Kind.Should().Be(CompositionKind.All);
        query.Sort!.Direction.Should().Be(SortDirection.Ascending);
        query.Take.Should().Be(50);
    }
}

using System;
using FluentAssertions;
using Stow.Client;
using Stow.Client.Mapping;
using Xunit;
using BoxAttr = Stow.Client.BoxAttribute;

namespace Stow.Client.Tests.Mapping;

public class ModelMappingTests
{
    public class SimpleDoc
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = string.Empty;
    }

    [BoxAttr("custom_orders")]
    public class CustomDoc
    {
        public Guid Id { get; set; }
    }

    public class Category
    {
        public Guid Id { get; set; }
    }

    [Fact]
    public void ModelMetadata_ResolvesDefaultBox()
    {
        var meta = ModelMetadataCache<SimpleDoc>.Metadata;
        meta.DefaultBoxName.Should().Be("simpledocs");
        meta.IdAccessor.HasIdProperty.Should().BeTrue();
    }

    [Fact]
    public void ModelMetadata_PluralizesCorrectly()
    {
        var meta = ModelMetadataCache<Category>.Metadata;
        meta.DefaultBoxName.Should().Be("categories");
    }

    [Fact]
    public void ModelMetadata_RespectsAttributes()
    {
        var meta = ModelMetadataCache<CustomDoc>.Metadata;
        meta.DefaultBoxName.Should().Be("custom_orders");
    }
}

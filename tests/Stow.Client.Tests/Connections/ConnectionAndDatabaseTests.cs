using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Stow.Client.Tests.Correctness;
using Xunit;

namespace Stow.Client.Tests.Connections;

/// <summary>Spec 014: a connection is a server and a credential; a database is a cheap handle on it.</summary>
public sealed class ConnectionAndDatabaseTests
{
    public sealed class Note
    {
        public Guid Id { get; set; }
        public string Text { get; set; } = "";
    }

    private static StubServer Ok() => new((_, _) => StubServer.Json(HttpStatusCode.OK, """{"boxes":[]}"""));

    [Fact]
    public async Task Two_databases_on_one_client_share_its_connection()
    {
        var stub = Ok();
        using var client = stub.Client();

        var shop = client.GetDatabase("shop");
        var analytics = client.GetDatabase("analytics");
        await shop.ListBoxesAsync();
        await analytics.ListBoxesAsync();

        stub.Requests.Select(r => r.Path).Should().Equal("/v2/dbs/shop/boxes", "/v2/dbs/analytics/boxes");
        shop.Connection.Should().BeSameAs(client);
        analytics.Connection.Should().BeSameAs(client);
    }

    [Fact]
    public void The_same_name_gives_the_same_handle()
    {
        using var client = Ok().Client();
        client.GetDatabase("shop").Should().BeSameAs(client.GetDatabase("shop"));
        client.GetDatabase("shop").Should().NotBeSameAs(client.GetDatabase("other"));
    }

    [Fact]
    public void One_box_type_lives_in_two_databases()
    {
        using var client = Ok().Client();
        client.GetDatabase("a").Box<Note>().DatabaseName.Should().Be("a");
        client.GetDatabase("b").Box<Note>().DatabaseName.Should().Be("b");
    }

    [Fact]
    public async Task An_application_without_document_types_opens_a_box_as_JsonElement()
    {
        // The Explorer's stopgap until the client reads untyped documents (spec 014 design § 6).
        var stub = new StubServer((_, _) => StubServer.Json(HttpStatusCode.OK,
            """{"indexes":[{"name":"ix_a","kind":"Equality","state":"Ready","unique":false,"fields":[{"position":1,"path":"a","declaredType":"string"}]}]}"""));
        using var client = stub.Client();

        var indexes = (await client.GetDatabase("d").Box<System.Text.Json.JsonElement>("b").ListIndexesAsync()).ValueOrThrow();

        indexes.Should().ContainSingle().Which.Name.Should().Be("ix_a");
        stub.Requests.Single().Path.Should().Be("/v2/dbs/d/boxes/b/indexes");
    }

    [Fact]
    public async Task Disposing_the_client_ends_its_databases()
    {
        var client = new StowClient(new StowClientOptions { BaseUrl = "http://127.0.0.1:1/" });
        var shop = client.GetDatabase("shop");
        client.Dispose();

        var act = () => shop.ListBoxesAsync();
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public void Registrations_with_equal_settings_share_one_connection_and_a_different_token_does_not()
    {
        var services = new ServiceCollection();
        services.AddStowDatabase("shop", "Server=http://db1.test:5500;Database=shop;Token=a");
        services.AddStowDatabase("bi", "Server=http://db1.test:5500;Database=analytics;Token=a");
        services.AddStowDatabase("other", "Server=http://db1.test:5500;Database=shop;Token=b");
        using var provider = services.BuildServiceProvider();

        var shop = provider.GetRequiredKeyedService<IStowDatabase>("shop");
        var bi = provider.GetRequiredKeyedService<IStowDatabase>("bi");
        var other = provider.GetRequiredKeyedService<IStowDatabase>("other");

        shop.Name.Should().Be("shop");
        bi.Name.Should().Be("analytics");
        bi.Connection.Should().BeSameAs(shop.Connection);
        other.Connection.Should().NotBeSameAs(shop.Connection);
    }

    [Fact]
    public void One_unkeyed_database_and_no_second()
    {
        var services = new ServiceCollection();
        services.AddStowDatabase("Server=http://db1.test:5500;Database=shop");
        var act = () => services.AddStowDatabase("Server=http://db1.test:5500;Database=other");
        act.Should().Throw<InvalidOperationException>().WithMessage("*one*");

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStowDatabase>().Name.Should().Be("shop");
    }

    [Fact]
    public void A_server_client_shares_the_connection_of_a_database_with_equal_settings()
    {
        var services = new ServiceCollection();
        services.AddStowDatabase("shop", "Server=http://db1.test:5500;Database=shop;Token=a");
        services.AddStowClient("Server=http://db1.test:5500;Token=a");
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<StowClient>().Should().BeSameAs(provider.GetRequiredKeyedService<IStowDatabase>("shop").Connection);
    }

    [Fact]
    public async Task The_container_disposes_the_connections_it_made()
    {
        var services = new ServiceCollection();
        services.AddStowDatabase("shop", "Server=http://127.0.0.1:1;Database=shop");
        IStowDatabase shop;
        using (var provider = services.BuildServiceProvider())
        {
            shop = provider.GetRequiredKeyedService<IStowDatabase>("shop");
        }

        var act = () => shop.ListBoxesAsync();
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }
}

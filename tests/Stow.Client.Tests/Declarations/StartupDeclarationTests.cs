using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Stow.Client.Tests.Conventions;
using Xunit;

namespace Stow.Client.Tests.Declarations;

/// <summary>Spec 013 R12, R11.4: the opt-in startup step, per database registration.</summary>
[Collection(ConventionsCollection.Name)]
public sealed class StartupDeclarationTests(ConventionsFixture fixture)
{
    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private async Task<string> FreshDatabase()
    {
        var name = "boot" + Guid.NewGuid().ToString("N")[..10];
        (await fixture.Raw.PostAsync("/v2/dbs", Json($$"""{"name":"{{name}}"}"""))).EnsureSuccessStatusCode();
        return name;
    }

    private static IHost Build(string environment, Action<IServiceCollection> register)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        register(builder.Services);
        return builder.Build();
    }

    [Fact]
    public async Task A_registration_that_asks_declares_before_the_host_has_started()
    {
        var name = await FreshDatabase();
        using var host = Build("Production", s => s.AddStowDatabase("shop", fixture.ConnectionString(name)).Declare(typeof(DeclCustomer), typeof(DeclOrder)));

        await host.StartAsync();

        var db = host.Services.GetRequiredKeyedService<IStowDatabase>("shop");
        (await db.ListBoxesAsync()).ValueOrThrow().Select(b => b.Name).Should().BeEquivalentTo(["decl_customers", "decl_orders"]);
        (await db.Box<DeclOrder>().ListIndexesAsync()).ValueOrThrow().Should().OnlyContain(i => i.State == IndexState.Ready);
        await host.StopAsync();
    }

    [Fact]
    public async Task A_registration_that_does_not_ask_declares_nothing()
    {
        var name = await FreshDatabase();
        using var host = Build("Production", s => s.AddStowDatabase("shop", fixture.ConnectionString(name)));

        await host.StartAsync();

        (await host.Services.GetRequiredKeyedService<IStowDatabase>("shop").ListBoxesAsync()).ValueOrThrow().Should().BeEmpty();
        host.Services.GetServices<IHostedService>().Should().NotContain(h => h.GetType().Name == "StowDeclarationService");
        await host.StopAsync();
    }

    private async Task<string> DatabaseWithADifferingIndex()
    {
        var name = await FreshDatabase();
        (await fixture.Raw.PostAsync($"/v2/dbs/{name}/boxes", Json("""{"name":"decl_customers"}"""))).EnsureSuccessStatusCode();
        (await fixture.Raw.PostAsync($"/v2/dbs/{name}/boxes/decl_customers/indexes",
            Json("""{"name":"ix_tier","unique":true,"fields":[{"path":"tier","type":"string"}]}"""))).EnsureSuccessStatusCode();
        return name;
    }

    [Fact]
    public async Task A_difference_stops_a_production_start()
    {
        var name = await DatabaseWithADifferingIndex();
        using var host = Build("Production", s => s.AddStowDatabase("shop", fixture.ConnectionString(name)).Declare(typeof(DeclCustomer)));

        var act = () => host.StartAsync();

        (await act.Should().ThrowAsync<StowDeclarationException>()).WithMessage("*ix_tier*");
    }

    [Fact]
    public async Task A_difference_is_logged_and_the_start_goes_on_in_development_or_when_asked()
    {
        var name = await DatabaseWithADifferingIndex();
        using (var dev = Build("Development", s => s.AddStowDatabase("shop", fixture.ConnectionString(name)).Declare(typeof(DeclCustomer))))
        {
            await dev.StartAsync();
            await dev.StopAsync();
        }

        using var warned = Build("Production", s => s.AddStowDatabase("shop", fixture.ConnectionString(name))
            .Declare([typeof(DeclCustomer)], o => o.OnDiffers = DifferencePolicy.Warn));
        await warned.StartAsync();
        await warned.StopAsync();
    }

    [Fact]
    public async Task A_credential_without_owner_stops_the_start_naming_the_role()
    {
        var name = await FreshDatabase();
        var user = "rd" + Guid.NewGuid().ToString("N")[..8];
        (await fixture.Raw.PostAsync("/v2/_users", Json($$"""{"name":"{{user}}","secret":"s3cret"}"""))).EnsureSuccessStatusCode();
        (await fixture.Raw.PostAsync("/v2/_grants", Json($$"""{"id":"{{user}}","database":"{{name}}","role":"reader"}"""))).EnsureSuccessStatusCode();
        using var host = Build("Development", s => s.AddStowDatabase("shop", fixture.ConnectionString(name, $"stow_{user}_s3cret")).Declare(typeof(DeclCustomer)));

        var act = () => host.StartAsync();

        (await act.Should().ThrowAsync<StowDeclarationException>()).Which.Report.Items
            .Should().Contain(i => i.Outcome == DeclarationOutcome.Refused && i.Error!.Code == "forbidden");
    }

    [Fact]
    public async Task A_missing_database_stops_the_start_and_is_not_created()
    {
        var name = "nope" + Guid.NewGuid().ToString("N")[..8];
        using var host = Build("Development", s => s.AddStowDatabase("shop", fixture.ConnectionString(name)).Declare(typeof(DeclCustomer)));

        var act = () => host.StartAsync();

        (await act.Should().ThrowAsync<StowDeclarationException>()).WithMessage("*not_found*");
    }
}

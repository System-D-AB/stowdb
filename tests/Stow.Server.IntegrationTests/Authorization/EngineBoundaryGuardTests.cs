using Stow.Hosting;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Hosting;
using Stow.Storage.Crystal;
using Xunit;

namespace Stow.Server.IntegrationTests.Authorization;

/// <summary>
/// Spec 231 R8.2–R8.4: the enforcing layer stands on its own. A handler mapped only in this test is declared
/// <c>reader</c> on its <c>{db}</c>, so the middleware admits a reader of <c>shop</c>; the handler then opens
/// <c>other</c>, as a buggy handler might. The per-request engine refuses it, though the middleware let the request in.
/// </summary>
public sealed class EngineBoundaryGuardTests
{
    [Fact]
    public async Task A_handler_cannot_open_a_database_its_caller_holds_no_grant_on()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "stow-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        var engine = CrystalEngine.Open(dataDir);
        try
        {
            await engine.CreateDatabaseAsync("shop");
            await engine.CreateDatabaseAsync("other");
            var options = new StowServerOptions
            {
                DataDir = dataDir,
                Api = new EndpointOptions { Host = "127.0.0.1", Port = 0 },
                Explorer = new ExplorerOptions { Enabled = false, Host = "127.0.0.1", Port = 0 },
            };
            var (app, catalog, _) = StowServerApp.Build(options, engine);
            foreach (var (id, database, role) in new[] { ("root", "*", StowRole.Admin), ("reader", "shop", StowRole.Reader) })
            {
                var salt = TokenHasher.GenerateSalt();
                catalog.SaveCredential(new CredentialRecord
                {
                    Id = id,
                    Salt = salt,
                    Hash = TokenHasher.HashSecret("pw", salt),
                    Grants = new() { [database] = role },
                });
            }

            // The deliberately wrong handler: authorized for {db}, opens "other".
            app.MapGet("/v2/dbs/{db}/_crossing", async (HttpContext ctx) =>
            {
                var guard = ctx.RequestServices.GetRequiredService<IStowEngine>();
                await guard.OpenDatabaseAsync("other", ctx.RequestAborted);
                return Results.Ok();
            }).RequireAccess(StowAccess.Reader);

            await app.StartAsync();
            try
            {
                var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                using var reader = new HttpClient { BaseAddress = new Uri(address) };
                reader.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "stow_reader_pw");
                (await reader.GetAsync("/v2/dbs/shop/_crossing")).StatusCode.Should().Be(HttpStatusCode.NotFound,
                    "the middleware admitted the request for shop; the guard must still refuse other");

                using var root = new HttpClient { BaseAddress = new Uri(address) };
                root.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "stow_root_pw");
                (await root.GetAsync("/v2/dbs/shop/_crossing")).StatusCode.Should().Be(HttpStatusCode.OK,
                    "the server admin holds every database, so the test proves the guard and not a broken route");
            }
            finally
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
        }
        finally
        {
            await engine.DisposeAsync();
            try { Directory.Delete(dataDir, true); } catch (IOException) { }
        }
    }
}

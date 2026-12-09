namespace Stow.Examples.Users;

[Example("users/an-application-user")]
public sealed class AnApplicationUser : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var admin = scene.Client.Admin;
        var shop = scene.Shop.Name;
        var server = scene.Url;
        var userId = "shop-app-" + Guid.NewGuid().ToString("N")[..6];

        // #region show
        // An application runs as its own user, with a role on its own database, never with the admin token.
        var user = (await admin.CreatePrincipalAsync(userId, "a-long-random-secret", ct)).ValueOrThrow();
        (await admin.GrantRoleAsync(userId, shop, "writer", ct)).ValueOrThrow();

        await using var app = StowClient.FromConnectionString($"Server={server};Token={user.Token}");
        var orders = app.GetDatabase(shop).Box<Order>();
        var receipt = (await orders.InsertAsync(new Order { Status = "open", Total = 5m }, ct)).ValueOrThrow();
        // #endregion

        try
        {
            scene.Expect(receipt.Outcome.ToString(), "Inserted", "the application's write");
        }
        finally
        {
            await admin.RevokePrincipalAsync(userId, ct);
        }
    }
}

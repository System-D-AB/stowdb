namespace Stow.Examples.Users;

[Example("users/reader-cannot-write")]
public sealed class ReaderCannotWrite : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var admin = scene.Client.Admin;
        var shop = scene.Shop.Name;
        var server = scene.Url;
        var userId = "report-" + Guid.NewGuid().ToString("N")[..6];

        // #region show
        var user = (await admin.CreatePrincipalAsync(userId, "another-long-random-secret", ct)).ValueOrThrow();
        (await admin.GrantRoleAsync(userId, shop, "reader", ct)).ValueOrThrow();

        await using var reports = StowClient.FromConnectionString($"Server={server};Token={user.Token}");
        var orders = reports.GetDatabase(shop).Box<Order>();
        var count = await orders.Query().Where(o => o.Status == "open").CountAsync(ct);   // reading is allowed
        string? refused = null;
        try
        {
            await orders.InsertAsync(new Order { Status = "open", Total = 1m }, ct);
        }
        catch (StowForbiddenException e)
        {
            Console.WriteLine($"{count.Count} open orders; writing: {e.Error.Code}");
            refused = e.Error.Code;
        }
        // #endregion

        try
        {
            scene.Expect(refused, "forbidden", "a reader's write");
        }
        finally
        {
            await admin.RevokePrincipalAsync(userId, ct);
        }
    }
}

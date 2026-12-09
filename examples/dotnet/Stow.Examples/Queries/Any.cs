namespace Stow.Examples.Queries;

[Example("queries/any")]
public sealed class Any : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();

        // #region show
        var bigOrPaid = await orders.Query()
            .Where(o => o.Total >= 100m || o.Status == "paid")
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(bigOrPaid.Select(o => o.Total), [45m, 120m, 150m, 21.2m, 64m], "the orders of 100 or more, or paid");
    }
}

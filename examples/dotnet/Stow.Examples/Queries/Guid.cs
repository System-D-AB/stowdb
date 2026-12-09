namespace Stow.Examples.Queries;

[Example("queries/guid")]
public sealed class ByGuid : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();

        // #region show
        var ada = Guid.Parse("01920000000070008000000000000201");
        var adasOrders = await orders.Query()
            .Where(o => o.CustomerId == ada)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(adasOrders.Select(o => o.Total), [25m, 45m], "Ada's orders");
    }
}

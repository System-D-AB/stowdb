namespace Stow.Examples.Queries;

[Example("queries/in")]
public sealed class In : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();

        // #region show
        string[] notPaid = ["open", "shipped"];
        var unpaid = await orders.Query()
            .Where(o => notPaid.Contains(o.Status))
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(unpaid.Select(o => o.Total), [25m, 120m, 150m, 9.9m, 37.5m], "the open and shipped orders");
    }
}

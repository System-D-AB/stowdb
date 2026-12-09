namespace Stow.Examples.Queries;

[Example("queries/several-fields")]
public sealed class SeveralFields : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();
        var alan = Guid.Parse("01920000000070008000000000000202");

        // #region show
        var alansPaid = await orders.Query()
            .Where(o => o.Status == "paid" && o.CustomerId == alan)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(alansPaid.Select(o => o.Total), [64m], "Alan's paid orders");
    }
}

namespace Stow.Examples.Queries;

[Example("queries/all-and-any")]
public sealed class AllAndAny : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();
        var ada = Guid.Parse("01920000000070008000000000000201");

        // #region show
        var openAndBigOrAda = await orders.Query()
            .Where(o => o.Status == "open" && (o.Total >= 100m || o.CustomerId == ada))
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(openAndBigOrAda.Select(o => o.Total), [25m, 150m], "the open orders that are big, or Ada's");
    }
}

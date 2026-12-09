namespace Stow.Examples.Indexes;

[Example("indexes/compound")]
public sealed class Compound : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();

        // #region show
        // On Order: [Index("ix_status_newest", nameof(Status), nameof(PlacedAt), Direction = IndexDirection.Descending)]
        // One index over both fields answers "this status, newest first".
        var newestOpen = await orders.Query()
            .Where(o => o.Status == "open")
            .OrderByDescending(o => o.PlacedAt)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(newestOpen.Select(o => o.Total), [9.9m, 150m, 25m], "the open orders' totals, newest first");
    }
}

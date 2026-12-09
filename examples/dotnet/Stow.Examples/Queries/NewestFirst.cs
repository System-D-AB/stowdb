namespace Stow.Examples.Queries;

[Example("queries/newest-first")]
public sealed class NewestFirst : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();

        // #region show
        // Ids are UUIDv7, ordered by the time they were made: sorting by id descending is newest first, with no index.
        var latest = await orders.Query()
            .OrderByDescending(o => o.Id)
            .Take(3)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(latest.Select(o => o.Total), [37.5m, 64m, 9.9m], "the three newest orders");
    }
}

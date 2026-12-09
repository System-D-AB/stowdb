namespace Stow.Examples.Queries;

[Example("queries/range-on-a-timestamp")]
public sealed class RangeOnATimestamp : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var customers = scene.Shop.Box<Customer>();

        // #region show
        var since = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var recent = await customers.Query()
            .Where(c => c.JoinedAt >= since)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(recent.Select(c => c.Name), ["Grace Hopper", "Edsger Dijkstra", "Barbara Liskov"], "the customers who joined from March");
    }
}

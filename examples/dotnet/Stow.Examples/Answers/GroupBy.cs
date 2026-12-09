namespace Stow.Examples.Answers;

[Example("answers/group-by")]
public sealed class GroupBy : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();

        // #region show
        var byStatus = await orders.Query().GroupByAsync(o => o.Status, ct);
        foreach (var group in byStatus)
        {
            Console.WriteLine($"{group.Key}: {group.Count}");
        }
        // #endregion

        scene.ExpectList(byStatus.Select(g => $"{g.Key} {g.Count}"), ["open 3", "paid 3", "shipped 2"], "the orders by status");
    }
}

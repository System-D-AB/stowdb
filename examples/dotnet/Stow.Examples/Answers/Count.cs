namespace Stow.Examples.Answers;

[Example("answers/count")]
public sealed class Count : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var orders = scene.Shop.Box<Order>();

        // #region show
        var paid = await orders.Query().Where(o => o.Status == "paid").CountAsync(ct);
        Console.WriteLine($"{paid.Count} paid orders{(paid.IsExact ? "" : " or more")}");
        // #endregion

        scene.Expect(paid, new StowCount(3, IsExact: true), "the count");
    }
}

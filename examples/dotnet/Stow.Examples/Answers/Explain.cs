namespace Stow.Examples.Answers;

[Example("answers/explain")]
public sealed class Explain : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var plan = await products.Query()
            .Where(p => p.Price >= 50m)
            .ExplainAsync(ct);
        Console.WriteLine($"{plan.Index}: {plan.Strategy}, {plan.Plan}");
        // #endregion

        scene.Expect(plan.Index, "ix_price", "the index that answers it");
    }
}

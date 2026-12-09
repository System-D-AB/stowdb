namespace Stow.Examples.Queries;

[Example("queries/sort-by-a-field")]
public sealed class SortByAField : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var cheapest = await products.Query()
            .OrderBy(p => p.Price)
            .Take(3)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(cheapest.Select(p => p.Name), ["Pen", "Stapler", "Mug"], "the three cheapest products");
    }
}

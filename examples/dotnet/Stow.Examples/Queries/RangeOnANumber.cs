namespace Stow.Examples.Queries;

[Example("queries/range-on-a-number")]
public sealed class RangeOnANumber : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var affordable = await products.Query()
            .Where(p => p.Price >= 10m && p.Price < 50m)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(affordable.Select(p => p.Name), ["Mug", "Notebook", "Lamp", "Teapot"], "the products from 10 to under 50");
    }
}

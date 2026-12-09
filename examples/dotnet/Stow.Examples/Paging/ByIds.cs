namespace Stow.Examples.Paging;

[Example("paging/by-ids")]
public sealed class ByIds : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var picked = await products.Query()
            .ByIds("01920000000070008000000000000103", "01920000000070008000000000000105")
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(picked.Select(p => p.Name), ["Lamp", "Pen"], "the products by id");
    }
}

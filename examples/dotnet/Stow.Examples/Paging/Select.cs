namespace Stow.Examples.Paging;

[Example("paging/select")]
public sealed class Select : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        // Only the fields named are sent back; the others keep their default.
        var names = await products.Query()
            .Where(p => p.Category == "kitchen")
            .Select(p => p.Name, p => p.Price)
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(names.Select(p => $"{p.Name} {p.Price} [{p.Sku}]"), ["Mug 12.5 []", "Kettle 60 []", "Teapot 32 []"], "the kitchen products, two fields each");
    }
}

namespace Stow.Examples.Queries;

[Example("queries/equality")]
public sealed class Equality : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var office = await products.Query()
            .Where(p => p.Category == "office")
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(office.Select(p => p.Name), ["Notebook", "Pen", "Stapler"], "the office products");
    }
}

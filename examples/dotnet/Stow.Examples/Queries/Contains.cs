namespace Stow.Examples.Queries;

[Example("queries/contains")]
public sealed class Contains : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var eco = await products.Query()
            .Where(p => p.Tags.Contains("eco"))
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(eco.Select(p => p.Name), ["Notebook", "Pen"], "the products tagged eco");
    }
}

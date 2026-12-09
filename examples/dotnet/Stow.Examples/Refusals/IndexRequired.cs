namespace Stow.Examples.Refusals;

[Example("refusals/index-required")]
public sealed class IndexRequired : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();
        string? code = null;

        // #region show
        try
        {
            await products.Query().Where(p => p.Name == "Mug").ToListAsync(ct);
        }
        catch (StowDomainException e) when (e.Error.Code == "index_required")
        {
            Console.WriteLine(e.Error.Remedy);   // names the index to declare
            code = e.Error.Code;
        }
        // #endregion

        scene.Expect(code, "index_required", "a query on a field with no index");
    }
}

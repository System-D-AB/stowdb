namespace Stow.Examples.Documents;

[Example("documents/save-with-your-own-id")]
public sealed class SaveWithYourOwnId : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var id = Guid.CreateVersion7();
        var bowl = new Product { Id = id, Sku = "BWL-1", Name = "Bowl", Category = "kitchen", Price = 14m };

        (await products.SaveAsync(bowl, ct: ct)).ValueOrThrow();      // created
        bowl.Price = 12m;
        (await products.SaveAsync(bowl, ct: ct)).ValueOrThrow();      // replaced

        var saved = (await products.GetAsync(StowId.From(id), ct)).ValueOrThrow();
        // #endregion

        scene.Expect(saved.Price, 12m, "the price after the second save");
    }
}

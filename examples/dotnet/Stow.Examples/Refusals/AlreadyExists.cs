namespace Stow.Examples.Refusals;

[Example("refusals/already-exists")]
public sealed class AlreadyExists : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        // Insert never overwrites: a document whose id exists is refused. Save would replace it.
        var mug = new Product { Id = Guid.Parse("01920000000070008000000000000101"), Sku = "MUG-2", Name = "Mug" };
        var result = await products.InsertAsync(mug, ct);
        Console.WriteLine(result.Error?.Code);
        // #endregion

        scene.Expect(result.Error?.Code, "already_exists", "inserting an id that exists");
    }
}

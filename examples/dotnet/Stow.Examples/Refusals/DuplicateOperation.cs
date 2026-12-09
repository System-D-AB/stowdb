namespace Stow.Examples.Refusals;

[Example("refusals/duplicate-operation")]
public sealed class DuplicateOperation : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        // One batch may not write one id twice: the order of the two writes would be undefined.
        var id = Guid.CreateVersion7();
        var results = await products.SaveManyAsync(
        [
            new Product { Id = id, Sku = "X-1", Name = "First" },
            new Product { Id = id, Sku = "X-1", Name = "Second" },
        ], ct);
        Console.WriteLine(string.Join(", ", results.Select(r => r.Error?.Code)));
        // #endregion

        scene.ExpectList(results.Select(r => r.Error?.Code), ["duplicate_operation", "duplicate_operation"], "two writes of one id in one batch");
    }
}

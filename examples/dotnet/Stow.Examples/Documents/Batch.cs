namespace Stow.Examples.Documents;

[Example("documents/batch")]
public sealed class Batch : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var results = await products.InsertManyAsync(
        [
            new Product { Sku = "SPN-1", Name = "Spoon", Category = "kitchen", Price = 2m },
            new Product { Sku = "FRK-1", Name = "Fork", Category = "kitchen", Price = 2m },
            new Product { Sku = "MUG-1", Name = "Another mug", Category = "kitchen", Price = 9m },
        ], ct);

        foreach (var result in results)
        {
            Console.WriteLine(result.IsSuccess ? $"{result.Id}: created" : $"{result.Id}: {result.Error!.Code}");
        }
        // #endregion

        scene.ExpectList(results.Select(r => r.IsSuccess ? "created" : r.Error!.Code),
            ["created", "created", "duplicate_value"], "one result per document; a batch is not a transaction");
    }
}

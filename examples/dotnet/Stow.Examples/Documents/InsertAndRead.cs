namespace Stow.Examples.Documents;

[Example("documents/insert-and-read")]
public sealed class InsertAndRead : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var receipt = (await products.InsertAsync(
            new Product { Sku = "CUP-1", Name = "Cup", Category = "kitchen", Price = 7.5m, Tags = ["ceramic"] }, ct)).ValueOrThrow();

        var read = await products.GetAsync(receipt.Id, ct);
        var cup = read.ValueOrThrow();
        Console.WriteLine($"{receipt.Id}: {cup.Name}, revision {read.Revision}");
        // #endregion

        scene.Expect(cup.Name, "Cup", "the document read back");
        scene.Expect(read.Revision, 1L, "its revision");
        scene.Expect(receipt.Id.ToString().Length, 32, "the id's length, 32 hex characters");
    }
}

namespace Stow.Examples.Answers;

[Example("answers/min-and-max")]
public sealed class MinAndMax : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var cheapest = await products.Query().MinAsync(p => p.Price, ct);
        var dearest = await products.Query().MaxAsync(p => p.Price, ct);
        Console.WriteLine($"prices from {cheapest} to {dearest}");
        // #endregion

        scene.Expect((cheapest, dearest), (3.2m, 120m), "the lowest and highest price");
    }
}

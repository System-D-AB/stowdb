namespace Stow.Examples.Refusals;

[Example("refusals/not-found")]
public sealed class NotFound : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var shop = scene.Shop;

        // #region show
        var missing = await shop.Box<Product>("discontinued").GetAsync(StowId.New(), ct);
        Console.WriteLine($"{missing.Error!.Code}: {missing.Error.Message}");
        // #endregion

        scene.Expect(missing.Error.Code, "not_found", "a box that does not exist");
    }
}

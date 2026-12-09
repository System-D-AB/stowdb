namespace Stow.Examples.Refusals;

[Example("refusals/wrong-direction")]
public sealed class WrongDirection : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();
        string? code = null;

        // #region show
        // ix_price is ascending; a descending sort needs an index declared descending.
        try
        {
            await products.Query().OrderByDescending(p => p.Price).ToListAsync(ct);
        }
        catch (StowDomainException e) when (e.Error.Code == "wrong_direction")
        {
            Console.WriteLine(e.Error.Remedy);
            code = e.Error.Code;
        }
        // #endregion

        scene.Expect(code, "wrong_direction", "a descending sort on an ascending index");
    }
}

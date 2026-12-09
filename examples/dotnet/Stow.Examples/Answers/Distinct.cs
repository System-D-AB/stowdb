namespace Stow.Examples.Answers;

[Example("answers/distinct")]
public sealed class Distinct : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var categories = await products.Query().DistinctAsync(p => p.Category, ct);
        // #endregion

        scene.ExpectList(categories, ["home", "kitchen", "office"], "the categories");
    }
}

namespace Stow.Examples.Boxes;

[Example("boxes/drop")]
public sealed class Drop : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var shop = scene.Shop;

        // #region show
        (await shop.DropBoxAsync("orders", ct)).ValueOrThrow();
        var boxes = (await shop.ListBoxesAsync(ct)).ValueOrThrow();
        // #endregion

        scene.ExpectList(boxes.Select(b => b.Name).Order(), ["customers", "products"], "the boxes left");
    }
}

namespace Stow.Examples.Documents;

[Example("documents/patch")]
public sealed class Patch : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();
        var mug = StowId.Parse("01920000000070008000000000000101");

        // #region show
        (await products.PatchAsync(mug, p => p
            .Set(x => x.Price, 11m)
            .AddToSet(x => x.Tags, "sale"), ct: ct)).ValueOrThrow();

        var patched = (await products.GetAsync(mug, ct)).ValueOrThrow();
        // #endregion

        scene.Expect(patched.Price, 11m, "the new price");
        scene.ExpectList(patched.Tags, ["ceramic", "gift", "sale"], "the tags");
    }
}

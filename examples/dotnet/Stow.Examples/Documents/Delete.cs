namespace Stow.Examples.Documents;

[Example("documents/delete")]
public sealed class Delete : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();
        var stapler = StowId.Parse("01920000000070008000000000000108");

        // #region show
        (await products.DeleteAsync(stapler, ct: ct)).ValueOrThrow();

        var gone = await products.GetAsync(stapler, ct);
        Console.WriteLine(gone.Error?.Code);   // not_found
        // #endregion

        scene.Expect(gone.Error?.Code, "not_found", "reading it back");
    }
}

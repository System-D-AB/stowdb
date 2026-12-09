namespace Stow.Examples.Documents;

[Example("documents/update-with-revision")]
public sealed class UpdateWithRevision : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();
        var lamp = StowId.Parse("01920000000070008000000000000103");

        // #region show
        var read = await products.GetAsync(lamp, ct);
        var product = read.ValueOrThrow();
        product.Stock -= 1;

        // Saved only if nobody changed the lamp since it was read: the revision is the condition.
        var updated = (await products.UpdateAsync(product, expectedRevision: read.Revision, ct)).ValueOrThrow();
        Console.WriteLine($"revision {read.Revision} -> {updated.Revision}");
        // #endregion

        scene.Expect(updated.Revision, read.Revision!.Value + 1, "the revision after the update");
    }
}

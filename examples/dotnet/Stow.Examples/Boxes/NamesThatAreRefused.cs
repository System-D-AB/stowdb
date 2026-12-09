namespace Stow.Examples.Boxes;

[Example("boxes/names-that-are-refused")]
public sealed class NamesThatAreRefused : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var shop = scene.Shop;

        // #region show
        var result = await shop.CreateBoxAsync("_drafts", ct);
        if (result.IsFailure)
        {
            Console.WriteLine($"{result.Error!.Code}: {result.Error.Message}");
        }
        // #endregion

        scene.Expect(result.Error?.Code, "name_reserved", "a name beginning with '_'");
    }
}

namespace Stow.Examples.Boxes;

[Example("boxes/create-and-list")]
public sealed class CreateAndList : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var stow = scene.Client;
        var name = scene.Shop.Name + "-2";

        // #region show
        (await stow.Admin.CreateDatabaseAsync(name, ct)).ValueOrThrow();
        var inventory = stow.GetDatabase(name);

        (await inventory.CreateBoxAsync("suppliers", ct)).ValueOrThrow();
        (await inventory.CreateBoxAsync("deliveries", ct)).ValueOrThrow();

        var boxes = (await inventory.ListBoxesAsync(ct)).ValueOrThrow();
        // #endregion

        try
        {
            scene.ExpectList(boxes.Select(b => b.Name).Order(), ["deliveries", "suppliers"], "the boxes");
        }
        finally
        {
            await stow.Admin.DropDatabaseAsync(name, ct);
        }
    }
}

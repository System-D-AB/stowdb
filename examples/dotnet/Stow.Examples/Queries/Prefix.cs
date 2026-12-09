namespace Stow.Examples.Queries;

[Example("queries/prefix")]
public sealed class Prefix : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var customers = scene.Shop.Box<Customer>();

        // #region show
        var startingWithA = await customers.Query()
            .Where(c => c.Email.StartsWith("a"))
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(startingWithA.Select(c => c.Email), ["ada@example.com", "alan@example.com"], "the emails beginning with 'a'");
    }
}

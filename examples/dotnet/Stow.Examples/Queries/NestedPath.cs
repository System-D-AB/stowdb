namespace Stow.Examples.Queries;

[Example("queries/nested-path")]
public sealed class NestedPath : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var customers = scene.Shop.Box<Customer>();

        // #region show
        // On Address: [Indexed] public string City. Embedded in Customer as Home, the index is on home.city.
        var londoners = await customers.Query()
            .Where(c => c.Home.City == "London")
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(londoners.Select(c => c.Name), ["Ada Lovelace"], "the customers in London");
    }
}

namespace Stow.Examples.Indexes;

[Example("indexes/ignore-case")]
public sealed class IgnoreCase : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var customers = scene.Shop.Box<Customer>();

        // #region show
        // On Customer: [Indexed(Unique = true, IgnoreCase = true)] public string Email
        var found = await customers.Query()
            .Where(c => c.Email == "ADA@Example.COM")
            .ToListAsync(ct);
        // #endregion

        scene.ExpectList(found.Select(c => c.Name), ["Ada Lovelace"], "the customer, whatever the case");
    }
}

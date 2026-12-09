namespace Stow.Examples.Indexes;

[Example("indexes/queryable")]
public sealed class Queryable : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();

        // #region show
        var queryable = (await products.GetQueryableAsync(ct)).ValueOrThrow();
        foreach (var field in queryable.Fields)
        {
            Console.WriteLine($"{field.Path} ({field.Type}): {string.Join(", ", field.SupportedOperators)}");
        }
        // #endregion

        scene.ExpectList(queryable.Fields.Select(f => f.Path).Order(), ["category", "id", "price", "sku", "tags"], "the fields a query may name");
    }
}

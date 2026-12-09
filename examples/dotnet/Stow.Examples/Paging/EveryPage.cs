namespace Stow.Examples.Paging;

[Example("paging/every-page")]
public sealed class EveryPage : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();
        var pages = new List<int>();

        // #region show
        // Three products a page. Each page carries the token for the next; there is no page after the last.
        string? after = null;
        do
        {
            var query = products.Query().Take(3);
            var page = await (after is null ? query : query.After(after)).ToPageAsync(ct);
            Console.WriteLine(string.Join(", ", page.Items.Select(p => p.Name)));
            pages.Add(page.Items.Count);
            after = page.ContinuationToken;
        }
        while (after is not null);
        // #endregion

        scene.ExpectList(pages, [3, 3, 2], "the pages' sizes");
    }
}

namespace Stow.Examples.Indexes;

[Box("reviews")]
public sealed class Review
{
    public Guid Id { get; set; }
    public string Sku { get; set; } = "";

    [Indexed(Kind = IndexKind.Range)]
    public int Rating { get; set; }
}

[Example("indexes/single-field")]
public sealed class SingleField : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var shop = scene.Shop;

        // #region show
        // [Indexed(Kind = IndexKind.Range)] on Review.Rating declares the index; this creates the box and the index.
        await shop.DeclareAsync([typeof(Review)], new DeclareOptions { WaitUntilReady = true }, ct);

        var reviews = shop.Box<Review>();
        await reviews.InsertManyAsync(
        [
            new Review { Sku = "MUG-1", Rating = 5 },
            new Review { Sku = "MUG-1", Rating = 2 },
            new Review { Sku = "LAMP-1", Rating = 4 },
        ], ct);

        var good = await reviews.Query().Where(r => r.Rating >= 4).ToListAsync(ct);
        // #endregion

        scene.ExpectList(good.Select(r => r.Rating).Order(), [4, 5], "the ratings of 4 or more");
    }
}

namespace Stow.Examples.Indexes;

[Box("coupons")]
public sealed class Coupon
{
    public Guid Id { get; set; }

    [Indexed(Unique = true)]
    public string Code { get; set; } = "";

    public decimal Discount { get; set; }
}

[Example("indexes/unique")]
public sealed class Unique : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var shop = scene.Shop;
        await shop.DeclareAsync([typeof(Coupon)], new DeclareOptions { WaitUntilReady = true }, ct);
        var coupons = shop.Box<Coupon>();

        // #region show
        await coupons.InsertAsync(new Coupon { Code = "WINTER", Discount = 0.1m }, ct);
        var second = await coupons.InsertAsync(new Coupon { Code = "WINTER", Discount = 0.2m }, ct);

        Console.WriteLine($"{second.Error!.Code}: {second.Error.Message}");
        // #endregion

        scene.Expect(second.Error.Code, "duplicate_value", "a second coupon with the same code");
    }
}

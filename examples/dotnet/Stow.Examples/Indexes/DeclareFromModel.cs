namespace Stow.Examples.Indexes;

[Example("indexes/declare-from-model")]
public sealed class DeclareFromModel : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var shop = scene.Shop;

        // #region show
        // The model is the definition: run it again and again; what exists is reported Present.
        var report = await shop.DeclareAsync([typeof(Product), typeof(Customer), typeof(Order)], ct: ct);
        foreach (var item in report.Items)
        {
            Console.WriteLine(item);
        }

        report.ThrowIfNotInAgreement();
        // #endregion

        scene.ExpectList(report.Items.Select(i => i.Outcome.ToString()).Distinct(), ["Present"], "on a database that agrees with the model");
    }
}

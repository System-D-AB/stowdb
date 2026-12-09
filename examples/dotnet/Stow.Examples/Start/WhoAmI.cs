namespace Stow.Examples.Start;

[Example("start/whoami")]
public sealed class WhoAmI : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var stow = scene.Client;

        // #region show
        var me = (await stow.Admin.GetWhoAmIAsync(ct)).ValueOrThrow();
        Console.WriteLine($"{me.Id}: {string.Join(", ", me.Grants.Select(g => $"{g.Key} as {g.Value}"))}");
        // #endregion

        scene.Expect(me.Grants["*"], "admin", "the development token's role on every database");
    }
}

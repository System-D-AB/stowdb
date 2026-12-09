namespace Stow.Examples.Refusals;

[Example("refusals/unauthenticated")]
public sealed class Unauthenticated : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var server = scene.Url;

        // #region show
        await using var stranger = StowClient.FromConnectionString($"Server={server};Token=stow_nobody_wrongsecret");
        string? code = null;
        try
        {
            await stranger.Admin.GetWhoAmIAsync(ct);
        }
        catch (StowUnauthenticatedException e)
        {
            Console.WriteLine(e.Message);
            code = e.Error.Code;
        }
        // #endregion

        scene.Expect(code, "unauthenticated", "a token the server does not know");
    }
}

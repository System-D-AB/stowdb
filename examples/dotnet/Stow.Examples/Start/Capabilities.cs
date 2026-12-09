namespace Stow.Examples.Start;

[Example("start/capabilities")]
public sealed class Capabilities : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var stow = scene.Client;

        // #region show
        var server = (await stow.Admin.GetCapabilitiesAsync(ct)).ValueOrThrow();
        Console.WriteLine($"StowDB {server.Server}, protocol {server.Protocol}");
        // #endregion

        scene.Expect(server.Protocol, "v2", "the protocol");
    }
}

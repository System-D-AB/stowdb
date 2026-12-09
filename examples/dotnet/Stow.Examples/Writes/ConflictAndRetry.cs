namespace Stow.Examples.Writes;

[Example("writes/conflict-and-retry")]
public sealed class ConflictAndRetry : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var products = scene.Shop.Box<Product>();
        var kettle = StowId.Parse("01920000000070008000000000000104");
        var first = await products.GetAsync(kettle, ct);
        var second = await products.GetAsync(kettle, ct);

        // Two people read the kettle at the same revision. The first saves.
        var mine = first.ValueOrThrow();
        mine.Stock -= 1;
        (await products.UpdateAsync(mine, expectedRevision: first.Revision, ct)).ValueOrThrow();

        // #region show
        // The second save names the revision it read, which is no longer current: it is refused, not applied.
        var theirs = second.ValueOrThrow();
        theirs.Stock -= 2;
        var refused = await products.UpdateAsync(theirs, expectedRevision: second.Revision, ct);
        Console.WriteLine(refused.Error?.Code);   // conflict

        // Read again, apply the change to what is there now, and save with the new revision.
        var current = await products.GetAsync(kettle, ct);
        var latest = current.ValueOrThrow();
        latest.Stock -= 2;
        (await products.UpdateAsync(latest, expectedRevision: current.Revision, ct)).ValueOrThrow();
        // #endregion

        scene.Expect(refused.Error?.Code, "conflict", "the stale save");
        scene.Expect((await products.GetAsync(kettle, ct)).ValueOrThrow().Stock, 12, "the stock after both changes");
    }
}

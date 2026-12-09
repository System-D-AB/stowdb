namespace Stow.Examples.Paging;

[Box("files")]
public sealed class StoredFile
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Content { get; set; } = "";
}

[Example("paging/short-page-is-not-the-end")]
public sealed class ShortPageIsNotTheEnd : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        await scene.Shop.CreateBoxAsync("files", ct);
        var files = scene.Shop.Box<StoredFile>();
        var fourMegabytes = new string('x', 4 * 1024 * 1024);
        foreach (var name in new[] { "a", "b", "c" })
        {
            (await files.InsertAsync(new StoredFile { Name = name, Content = fourMegabytes }, ct)).ValueOrThrow();
        }

        // #region show
        // Three files of 4 MB. A page holds at most 10 MB of documents, so the first page holds two of them,
        // though up to 10 were asked for. The client follows the token, so ToListAsync returns all three.
        var all = await files.Query().Take(10).ToListAsync(ct);
        // #endregion

        scene.ExpectList(all.Select(f => f.Name), ["a", "b", "c"], "every file, across two pages");
    }
}

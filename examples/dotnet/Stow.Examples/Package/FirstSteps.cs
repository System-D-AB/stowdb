namespace Stow.Examples.Package;

// The example the StowDB.Client package's readme shows (spec 020 R3.2): its two show regions, the model and the calls,
// are the readme's one C# block.

// #region show
[Box("notes")]
public sealed class Note
{
    public Guid Id { get; set; }

    [Indexed] public string Author { get; set; } = "";
    public string Text { get; set; } = "";
}
// #endregion

[Example("package/first-steps")]
public sealed class FirstSteps : IExample
{
    public async Task RunAsync(Scene scene, CancellationToken ct)
    {
        var connectionString = $"Server={scene.Url};Token={scene.Token}";
        var database = scene.Shop.Name;

        // #region show
        await using var stow = StowClient.FromConnectionString(connectionString);
        var db = stow.GetDatabase(database);
        await db.DeclareAsync([typeof(Note)]);

        var notes = db.Box<Note>();
        await notes.InsertAsync(new Note { Author = "Ada", Text = "The engine weaves algebraic patterns." });

        var adas = await notes.Query()
            .Where(n => n.Author == "Ada")
            .ToListAsync();
        // #endregion

        scene.ExpectList(adas.Select(n => n.Text), ["The engine weaves algebraic patterns."], "Ada's notes");
    }
}

# StowDB.Client

The .NET client for [StowDB](https://github.com/System-D-AB/stowdb), the correct, concise document database for .NET.
StowDB keeps JSON documents in named boxes, answers only the queries its indexes can answer fast, and refuses the
rest by name, so a query that works today does not time out next year.

```bash
dotnet add package StowDB.Client --prerelease
```

The package carries the client and StowDB's analyzer: a query on a field with no index, or a query StowDB cannot
answer, is reported at build time.

## A first program

A class is a document; `[Indexed]` marks the fields you query. Declare the model once, then store and query with
ordinary C#. Here `connectionString` is the server and a token, for example
`Server=http://127.0.0.1:5500;Token=stow_admin_admin` for the development server, and `database` is a database that
exists (`stow.Admin.CreateDatabaseAsync` makes one).

<!-- example: package/first-steps -->
```csharp
[Box("notes")]
public sealed class Note
{
    public Guid Id { get; set; }

    [Indexed] public string Author { get; set; } = "";
    public string Text { get; set; } = "";
}

await using var stow = StowClient.FromConnectionString(connectionString);
var db = stow.GetDatabase(database);
await db.DeclareAsync([typeof(Note)]);

var notes = db.Box<Note>();
await notes.InsertAsync(new Note { Author = "Ada", Text = "The engine weaves algebraic patterns." });

var adas = await notes.Query()
    .Where(n => n.Author == "Ada")
    .ToListAsync();
```
<!-- /example -->

## Learn more

- [The guide](https://github.com/System-D-AB/stowdb/blob/main/docs/guide/README.md): every task, one a page, in C#
  and TypeScript.
- [The server](https://github.com/System-D-AB/stowdb/releases): the release archives for Windows, Linux and macOS.
- [The HTTP API](https://github.com/System-D-AB/stowdb/blob/main/engineering/STOW-PROTOCOL.md).

StowDB is licensed under Apache-2.0.

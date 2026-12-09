using Stow.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Stow.Engine;
using Stow.Server.Auth;
using Stow.Server.Hosting;

namespace Stow.Server.Protocol;

/// <summary>
/// Admin endpoints (v2-006 Group F — R8.1–R8.6, F1–F7).
/// </summary>
public static class AdminEndpoints
{
    /// <summary>The export reads each stow_box this many documents at a time, to its end (spec 017 R4.3).</summary>
    private const int ExportPageTake = 1000;

    public static void MapAdmin(this IEndpointRouteBuilder app)
    {
        // Databases (F1)
        app.MapGet("/v2/dbs", (Delegate)ListDatabases).WithName("AdminListDatabases").RequireAccess(StowAccess.Self);
        app.MapPost("/v2/dbs", (Delegate)CreateDatabase).WithName("CreateDatabase").RequireAccess(StowAccess.Admin);
        app.MapDelete("/v2/dbs/{db}", DropDatabase).WithName("DropDatabase").RequireAccess(StowAccess.Admin);

        // stow_boxes (F2)
        app.MapGet("/v2/dbs/{db}/boxes", ListBoxes).WithName("ListBoxes").RequireAccess(StowAccess.Reader);
        app.MapPost("/v2/dbs/{db}/boxes", CreateBox).WithName("CreateBox").RequireAccess(StowAccess.Owner);
        app.MapDelete("/v2/dbs/{db}/boxes/{box}", DropBox).WithName("DropBox").RequireAccess(StowAccess.Owner);
        app.MapPost("/v2/dbs/{db}/boxes/{box}/_rename", RenameBox).WithName("RenameBox").RequireAccess(StowAccess.Admin);

        // Indexes (F3, F4, F5)
        app.MapGet("/v2/dbs/{db}/boxes/{box}/indexes", ListIndexes).WithName("ListIndexes").RequireAccess(StowAccess.Reader);
        app.MapGet("/v2/dbs/{db}/boxes/{box}/indexes/{name}", GetIndex).WithName("GetIndex").RequireAccess(StowAccess.Reader);
        app.MapPost("/v2/dbs/{db}/boxes/{box}/indexes", CreateIndex).WithName("CreateIndex").RequireAccess(StowAccess.Owner);
        app.MapDelete("/v2/dbs/{db}/boxes/{box}/indexes/{name}", DropIndex).WithName("DropIndex").RequireAccess(StowAccess.Owner);

        // Users & Grants (F6)
        app.MapGet("/v2/_users", (Delegate)ListUsers).WithName("ListUsers").RequireAccess(StowAccess.Admin);
        app.MapPost("/v2/_users", (Delegate)CreateUser).WithName("CreateUser").RequireAccess(StowAccess.Admin);
        app.MapDelete("/v2/_users/{id}", DeleteUser).WithName("DeleteUser").RequireAccess(StowAccess.Admin);
        app.MapPost("/v2/_grants", (Delegate)GrantRole).WithName("GrantRole").RequireAccess(StowAccess.Admin);
        app.MapDelete("/v2/_grants/{id}/{db}", RevokeGrant).WithName("RevokeGrant").RequireAccess(StowAccess.Admin);

        // Logical backup (spec 005 keeps Tier 2 as it is). Physical backup is BackupEndpoints (MapBackups).
        app.MapGet("/v2/dbs/{db}/_export", ExportDatabase).WithName("ExportDatabase").RequireAccess(StowAccess.Reader);
        app.MapPost("/v2/dbs/{db}/_import", ImportDatabase).WithName("ImportDatabase").RequireAccess(StowAccess.Admin);
    }

    private static async Task<IResult> ListDatabases(HttpContext ctx)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();
        var dbs = await engine.ListDatabasesAsync(ctx.RequestAborted);

        return Results.Ok(new
        {
            databases = dbs.Select(d => new { name = d.Name, isInternal = DatabaseNameRules.IsSystem(d.Name) })
        });
    }

    private static async Task<IResult> CreateDatabase(HttpContext ctx)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        using var doc = JsonDocument.Parse(ms.ToArray());

        string name = doc.RootElement.GetProperty("name").GetString();
        ReservedNames.Validate(name, "Database name");

        await engine.CreateDatabaseAsync(name, ctx.RequestAborted);
        return Results.Created($"/v2/dbs/{name}", new { name, isInternal = false });
    }

    private static async Task<IResult> DropDatabase(HttpContext ctx, string db)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        await engine.DropDatabaseAsync(db, ctx.RequestAborted);
        var revoked = await RevokeGrantsForAsync(ctx, db);

        return Results.Ok(new { dropped = db, grantsRevoked = revoked.Count, principals = revoked });
    }

    private static async Task<List<string>> RevokeGrantsForAsync(HttpContext ctx, string database)
    {
        var authCatalog = ctx.RequestServices.GetRequiredService<IAuthCatalog>();
        var affected = new List<string>();

        foreach (var credential in authCatalog.ListCredentials())
        {
            if (credential.Grants == null || !credential.Grants.Keys
                    .Any(g => string.Equals(g, database, StringComparison.OrdinalIgnoreCase)))
                continue;

            // A copy is saved, so a failed write never leaves the in-memory credential ahead of the store.
            var grants = new Dictionary<string, StowRole>(credential.Grants, StringComparer.OrdinalIgnoreCase);
            foreach (var key in grants.Keys
                         .Where(g => string.Equals(g, database, StringComparison.OrdinalIgnoreCase))
                         .ToList())
            {
                grants.Remove(key);
            }

            await authCatalog.SaveCredentialAsync(WithGrants(credential, grants), ctx.RequestAborted);
            affected.Add(credential.Id);
        }

        return affected;
    }

    private static CredentialRecord WithGrants(CredentialRecord credential, Dictionary<string, StowRole> grants) => new()
    {
        Id = credential.Id,
        Kind = credential.Kind,
        Salt = credential.Salt,
        Hash = credential.Hash,
        HashScheme = credential.HashScheme,
        Grants = grants,
        CreatedAt = credential.CreatedAt,
    };

    private static async Task<IResult> ListBoxes(HttpContext ctx, string db)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var colls = await dbHandle.ListBoxesAsync(ctx.RequestAborted);

        return Results.Ok(new
        {
            boxes = colls.Select(c => new
            {
                name = c.Name,
                database = db,
            })
        });
    }

    private static async Task<IResult> CreateBox(HttpContext ctx, string db)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        using var doc = JsonDocument.Parse(ms.ToArray());

        string name = doc.RootElement.GetProperty("name").GetString();
        ReservedNames.Validate(name, "Box name");

        // Spec 010 R1.4: every id is a UUIDv7, so a stow_box is created with a name only. A field such as "idType" is
        // refused rather than ignored, so a caller relying on it learns at once.
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            if (property.Name != "name")
                throw new InvalidParameterException(
                    $"Unknown field '{property.Name}'. A stow_box is created with a name only: every document id is a UUIDv7.",
                    field: property.Name,
                    remedy: "Send {\"name\": \"...\"} only.");
        }

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var col = await dbHandle.CreateBoxAsync(name, ctx.RequestAborted);

        return Results.Created($"/v2/dbs/{db}/boxes/{name}", new { name = col.Name });
    }

    private static async Task<IResult> DropBox(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        await dbHandle.DropBoxAsync(box, ctx.RequestAborted);

        return Results.Ok(new { dropped = box });
    }

    private static async Task<IResult> RenameBox(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        using var doc = JsonDocument.Parse(ms.ToArray());

        string newName = doc.RootElement.GetProperty("newName").GetString();
        ReservedNames.Validate(newName, "Box name");

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        await dbHandle.RenameBoxAsync(box, newName, ctx.RequestAborted);

        return Results.Ok(new { from = box, to = newName });
    }

    private static async Task<IResult> ListIndexes(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var indexes = await dbHandle.ListIndexesAsync(box, ctx.RequestAborted);

        return Results.Ok(new { indexes = IndexWire.From(indexes) });
    }

    private static async Task<IResult> GetIndex(HttpContext ctx, string db, string box, string name)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var idx = await dbHandle.GetIndexAsync(box, name, ctx.RequestAborted);
        if (idx == null)
            return Results.NotFound(new StowError(StowErrorCodes.NotFound, $"Index '{name}' not found on box '{box}'."));

        return Results.Ok(IndexWire.From(idx));
    }

    private static async Task<IResult> CreateIndex(HttpContext ctx, string db, string box)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        using var doc = JsonDocument.Parse(ms.ToArray());

        // Spec 011 R3: one spelling for every key and value; anything else is refused by name.
        var decl = IndexDeclarationParser.Parse(doc.RootElement);
        var name = decl.Name;
        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var index = await dbHandle.DeclareIndexAsync(box, decl, ctx.RequestAborted);

        return Results.Created($"/v2/dbs/{db}/boxes/{box}/indexes/{name}", IndexWire.From(index));
    }

    private static async Task<IResult> DropIndex(HttpContext ctx, string db, string box, string name)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        await dbHandle.DropIndexAsync(box, name, ctx.RequestAborted);

        return Results.Ok(new { dropped = name });
    }

    private static IResult ListUsers(HttpContext ctx)
    {
        var principal = RequestPrincipal.Require(ctx);
        var authCatalog = ctx.RequestServices.GetRequiredService<IAuthCatalog>();

        var creds = authCatalog.ListCredentials();
        return Results.Ok(new
        {
            users = creds.Select(c => new
            {
                id = c.Id,
                kind = c.Kind.ToString().ToLowerInvariant(),
                createdAt = c.CreatedAt.ToString("O"),
                grants = c.Grants.ToDictionary(k => k.Key, v => v.Value.ToString().ToLowerInvariant())
            })
        });
    }

    private static async Task<IResult> CreateUser(HttpContext ctx)
    {
        var principal = RequestPrincipal.Require(ctx);
        var authCatalog = ctx.RequestServices.GetRequiredService<IAuthCatalog>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        using var doc = JsonDocument.Parse(ms.ToArray());

        string? name = null;
        if (doc.RootElement.TryGetProperty("id", out var idProp))
        {
            name = idProp.GetString();
        }
        else if (doc.RootElement.TryGetProperty("name", out var nameProp))
        {
            name = nameProp.GetString();
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return Results.BadRequest(new StowError(StowErrorCodes.InvalidParameter, "Field 'id' or 'name' is required."));
        }

        string secret = "";
        if (doc.RootElement.TryGetProperty("secret", out var secretProp) && !string.IsNullOrWhiteSpace(secretProp.GetString()))
        {
            secret = secretProp.GetString()!;
        }
        else
        {
            secret = Guid.NewGuid().ToString("N");
        }

        var salt = RandomNumberGenerator.GetBytes(32);
        var hash = TokenHasher.HashSecret(secret, salt);

        var cred = new CredentialRecord
        {
            Id = name.Trim(),
            Kind = PrincipalKind.User,
            Salt = salt,
            Hash = hash,
            // V56 (231 R4.2): a new user has no grants; it reaches nothing until an admin grants it a database.
            Grants = new Dictionary<string, StowRole>()
        };

        await authCatalog.SaveCredentialAsync(cred, ctx.RequestAborted);

        return Results.Created($"/v2/_users/{cred.Id}", new
        {
            id = cred.Id,
            token = $"stow_{cred.Id}_{secret}"
        });
    }

    private static async Task<IResult> DeleteUser(HttpContext ctx, string id)
    {
        var principal = RequestPrincipal.Require(ctx);
        var authCatalog = ctx.RequestServices.GetRequiredService<IAuthCatalog>();

        var existing = authCatalog.GetCredential(id);
        if (existing == null)
        {
            return Results.NotFound(new StowError(StowErrorCodes.NotFound, $"User '{id}' not found.", field: "id"));
        }

        if (IsLastServerAdmin(authCatalog, existing))
        {
            return LastAdminConflict(id);
        }

        await authCatalog.DeleteCredentialAsync(id, ctx.RequestAborted);
        return Results.Ok(new { deleted = id });
    }

    private static async Task<IResult> GrantRole(HttpContext ctx)
    {
        var principal = RequestPrincipal.Require(ctx);
        var authCatalog = ctx.RequestServices.GetRequiredService<IAuthCatalog>();

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        using var doc = JsonDocument.Parse(ms.ToArray());

        string? id = null;
        if (doc.RootElement.TryGetProperty("id", out var idProp)) id = idProp.GetString();
        else if (doc.RootElement.TryGetProperty("userId", out var uProp)) id = uProp.GetString();

        string? db = null;
        if (doc.RootElement.TryGetProperty("database", out var dbProp)) db = dbProp.GetString();

        string? roleStr = null;
        if (doc.RootElement.TryGetProperty("role", out var rProp)) roleStr = rProp.GetString();

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(db) || string.IsNullOrWhiteSpace(roleStr))
        {
            return Results.BadRequest(new StowError(StowErrorCodes.InvalidParameter, "Fields 'id' (or 'userId'), 'database', and 'role' are required."));
        }

        if (!Enum.TryParse<StowRole>(roleStr, true, out var role))
        {
            return Results.BadRequest(new StowError(
                StowErrorCodes.InvalidParameter,
                $"'{roleStr}' is not a valid role. Valid roles are: reader, writer, owner, admin."));
        }

        // 231 R4.3: admin is server-wide. It is granted on '*', and '*' grants nothing else.
        var serverWide = string.Equals(db, "*", StringComparison.Ordinal);
        if (serverWide != (role == StowRole.Admin))
        {
            return Results.BadRequest(new StowError(
                StowErrorCodes.InvalidParameter,
                serverWide
                    ? $"'*' is the server-wide grant and takes only the admin role, not '{roleStr}'."
                    : $"admin is server-wide: grant it on '*', not on database '{db}'. A database takes reader, writer or owner.",
                field: serverWide ? "role" : "database"));
        }

        if (!serverWide)
        {
            var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();
            var dbs = await engine.ListDatabasesAsync(ctx.RequestAborted);
            if (!dbs.Any(d => string.Equals(d.Name, db, StringComparison.OrdinalIgnoreCase)) &&
                !string.Equals(db, "default", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new StowError(
                    StowErrorCodes.InvalidParameter,
                    $"Database '{db}' does not exist.",
                    field: "database"));
            }
        }

        var cred = authCatalog.GetCredential(id);
        if (cred == null)
        {
            return Results.NotFound(new StowError(StowErrorCodes.NotFound, $"User '{id}' not found."));
        }

        // A copy is saved, so a failed write never leaves the in-memory credential ahead of the store.
        var grants = new Dictionary<string, StowRole>(
            cred.Grants ?? new Dictionary<string, StowRole>(), StringComparer.OrdinalIgnoreCase)
        {
            [db] = role,
        };
        cred = WithGrants(cred, grants);
        await authCatalog.SaveCredentialAsync(cred, ctx.RequestAborted);

        return Results.Ok(new
        {
            id = cred.Id,
            database = db,
            role = role.ToString().ToLowerInvariant()
        });
    }

    /// <summary>
    /// 231 R4.4: removes one grant. <c>*</c> revokes server admin, except from the last server admin, so the server is
    /// never left unmanageable. Takes effect on the next request (grants are read from the catalogue every time).
    /// </summary>
    private static async Task<IResult> RevokeGrant(HttpContext ctx, string id, string db)
    {
        var principal = RequestPrincipal.Require(ctx);
        var authCatalog = ctx.RequestServices.GetRequiredService<IAuthCatalog>();
        var cred = authCatalog.GetCredential(id);
        if (cred == null)
        {
            return Results.NotFound(new StowError(StowErrorCodes.NotFound, $"User '{id}' not found.", field: "id"));
        }

        var grants = new Dictionary<string, StowRole>(
            cred.Grants ?? new Dictionary<string, StowRole>(), StringComparer.OrdinalIgnoreCase);
        if (!grants.ContainsKey(db))
        {
            return Results.NotFound(new StowError(StowErrorCodes.NotFound, $"User '{id}' holds no grant on '{db}'.", field: "database"));
        }

        if (string.Equals(db, "*", StringComparison.Ordinal) && IsLastServerAdmin(authCatalog, cred))
        {
            return LastAdminConflict(id);
        }

        grants.Remove(db);
        await authCatalog.SaveCredentialAsync(WithGrants(cred, grants), ctx.RequestAborted);
        return Results.Ok(new { id, database = db, revoked = true });
    }

    private static bool IsLastServerAdmin(IAuthCatalog catalog, CredentialRecord credential) =>
        credential.ToPrincipal().IsAdmin
        && catalog.ListCredentials().Count(c => c.ToPrincipal().IsAdmin) <= 1;

    private static IResult LastAdminConflict(string id) =>
        Results.Conflict(new StowError(
            StowErrorCodes.Conflict,
            $"'{id}' is the last server admin; the server would have no administrator.",
            field: "id",
            remedy: "Grant admin on '*' to another user first."));

    private static async Task<IResult> ExportDatabase(HttpContext ctx, string db)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);
        var boxes = await dbHandle.ListBoxesAsync(ctx.RequestAborted);
        var maxPageBytes = ctx.RequestServices.GetService<StowServerOptions>()?.Query?.MaxPageBytes ?? new QueryOptions().MaxPageBytes;

        using var memoryStream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(memoryStream, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            var manifestEntry = archive.CreateEntry("manifest.json");
            using (var manifestStream = manifestEntry.Open())
            {
                var manifestObj = new
                {
                    database = db,
                    exportedAt = DateTime.UtcNow,
                    boxes = boxes.Select(c => new { name = c.Name })
                };
                await JsonSerializer.SerializeAsync(manifestStream, manifestObj, cancellationToken: ctx.RequestAborted);
            }

            foreach (var col in boxes)
            {
                var colEntry = archive.CreateEntry($"boxes/{col.Name}.json");
                using var colStream = colEntry.Open();
                using var colWriter = new Utf8JsonWriter(colStream);
                colWriter.WriteStartObject();
                colWriter.WriteString("name", col.Name);
                colWriter.WriteStartArray("documents");

                // Spec 017 R4.3: every document of the stow_box, a page at a time, until no page follows.
                string after = null;
                do
                {
                    var page = await dbHandle.ScanDocumentsAsync(col.Name, ExportPageTake, maxPageBytes, after, ctx.RequestAborted);
                    foreach (var item in page.Items)
                    {
                        colWriter.WriteRawValue(item.Body, skipInputValidation: true);
                    }

                    await colWriter.FlushAsync(ctx.RequestAborted);
                    after = page.ContinuationToken;
                }
                while (!string.IsNullOrEmpty(after));

                colWriter.WriteEndArray();
                colWriter.WriteEndObject();
                await colWriter.FlushAsync(ctx.RequestAborted);
            }
        }

        memoryStream.Position = 0;
        return Results.File(memoryStream.ToArray(), "application/vnd.stow.archive+zip", $"{db}.stow.zip");
    }

    private static async Task<IResult> ImportDatabase(HttpContext ctx, string db)
    {
        var principal = RequestPrincipal.Require(ctx);
        var engine = ctx.RequestServices.GetRequiredService<IStowEngine>();

        bool overwrite = ctx.Request.Query.TryGetValue("overwrite", out var ow) &&
                         bool.TryParse(ow, out var b) && b;

        using var ms = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(ms);
        var zipBytes = ms.ToArray();

        System.IO.Compression.ZipArchive archive;
        try
        {
            archive = new System.IO.Compression.ZipArchive(new MemoryStream(zipBytes), System.IO.Compression.ZipArchiveMode.Read);
            if (archive.Entries.Count == 0)
            {
                return Results.BadRequest(new StowError(StowErrorCodes.MalformedJson, "Invalid or empty archive."));
            }
        }
        catch
        {
            return Results.BadRequest(new StowError(StowErrorCodes.MalformedJson, "Invalid archive format."));
        }

        using (archive)
        {
            var existingDbs = await engine.ListDatabasesAsync(ctx.RequestAborted);
            bool dbExists = existingDbs.Any(d => string.Equals(d.Name, db, StringComparison.OrdinalIgnoreCase));

            if (dbExists)
            {
                if (!overwrite)
                {
                    return Results.Conflict(new StowError(StowErrorCodes.Conflict, $"Database '{db}' already exists. Pass ?overwrite=true to overwrite."));
                }
                await engine.DropDatabaseAsync(db, ctx.RequestAborted);
            }

            await engine.CreateDatabaseAsync(db, ctx.RequestAborted);
            var dbHandle = await engine.OpenDatabaseAsync(db, ctx.RequestAborted);

            foreach (var entry in archive.Entries.Where(e => e.FullName.StartsWith("boxes/") && e.FullName.EndsWith(".json")))
            {
                using var entryStream = entry.Open();
                using var doc = await JsonDocument.ParseAsync(entryStream, cancellationToken: ctx.RequestAborted);

                string colName = doc.RootElement.GetProperty("name").GetString()!;

                await dbHandle.CreateBoxAsync(colName, ctx.RequestAborted);

                if (doc.RootElement.TryGetProperty("documents", out var docsEl) && docsEl.ValueKind == JsonValueKind.Array)
                {
                    var ops = new List<StorageBatchOperation>();
                    foreach (var docItem in docsEl.EnumerateArray())
                    {
                        var rawJson = docItem.GetRawText();
                        // Ids are kept, and must be UUIDv7 like any other (spec 010 R6.2).
                        var docId = DocumentIdentity.Supplied(docItem) ?? StowId.New();
                        var docBytes = DocumentIdentity.EnsureId(Encoding.UTF8.GetBytes(rawJson), docId);
                        ops.Add(new StorageBatchOperation("save", docId.ToString(), Body: Encoding.UTF8.GetString(docBytes)));
                    }

                    if (ops.Count > 0)
                    {
                        await dbHandle.ExecuteBatchAsync(colName, new StorageBatchRequest(ops), ctx.RequestAborted);
                    }
                }
            }

            return Results.Ok(new { database = db, status = "restored" });
        }
    }
}

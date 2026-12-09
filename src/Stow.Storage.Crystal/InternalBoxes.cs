using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;
using CW = Stow.Layout.Writes;

namespace Stow.Storage.Crystal;

/// <summary>
/// The engine's own stow_boxes (V52, 235 R9): <c>-users-</c> in <c>-sys-</c>, and <c>-auth-</c> in every database.
/// They are ordinary stow_boxes (ordinary Crystal boxes, written through the same document writer as user documents), so
/// they are atomic and durable the same way. Names beginning with <c>-</c> are refused on every public path
/// (235 R12), so only the engine creates them.
/// </summary>
internal static class InternalBoxes
{
    public const string Users = "-users-";
    public const string UsersByName = "name";
    public const string Auth = "-auth-";

    private static readonly FieldSpec StringId = new(FieldType.String, Path: "id");

    /// <summary>Declares the stow_box (and the unique name index of <c>-users-</c>) once.</summary>
    public static async Task EnsureAsync(CrystalDatabase database, string box, CancellationToken cancellationToken)
    {
        if (database.Catalog.Snapshot().TryBox(box, out _))
        {
            return;
        }

        await database.CreateInternalBoxAsync(box, StringId, cancellationToken).ConfigureAwait(false);
        if (box == Users)
        {
            await database.DeclareInternalUniqueIndexAsync(
                box,
                UsersByName,
                new FieldSpec(FieldType.String, Path: "name"),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<byte[]?> GetAsync(CrystalDatabase database, string box, string id, CancellationToken cancellationToken)
    {
        var definition = database.Catalog.Snapshot().Box(box);
        var key = LayoutKeys.DocumentKey(definition.IdSpec, new TypedValue.StringValue(id));
        var store = database.Database.Store(definition.BoxId);
        var stored = await store.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (stored is null || stored.Length == 0)
        {
            return null;
        }

        var document = await DocumentCodec.MaterializeAsync(stored, store, key, cancellationToken).ConfigureAwait(false);
        return document.Body;
    }

    public static async IAsyncEnumerable<(string Id, byte[] Body)> ScanAsync(
        CrystalDatabase database,
        string box,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var definition = database.Catalog.Snapshot().Box(box);
        var store = database.Database.Store(definition.BoxId);
        await foreach (var row in store.ScanAsync(LayoutKeys.BoxRange(), forward: true, cancellationToken).ConfigureAwait(false))
        {
            var id = (TypedValue.StringValue)LayoutKeys.ReadDocumentKey(row.Key, definition.IdSpec);
            var document = await DocumentCodec.MaterializeAsync(row.Value, store, row.Key, cancellationToken).ConfigureAwait(false);
            yield return (id.Value, document.Body);
        }
    }

    public static Task PutAsync(CrystalDatabase database, string box, string id, string json, CancellationToken cancellationToken) =>
        database.Writer.SaveAsync(box, new CW.SaveDocumentRequest(id, json), cancellationToken);

    public static Task<bool> DeleteAsync(CrystalDatabase database, string box, string id, CancellationToken cancellationToken) =>
        database.Writer.DeleteAsync(box, id, null, cancellationToken);

    /// <summary>Writes a flat JSON object of string and null values. Internal records only.</summary>
    public static string Json(IEnumerable<(string Name, string? Value)> properties)
    {
        using var buffer = new System.IO.MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in properties)
            {
                if (value is null)
                {
                    writer.WriteNull(name);
                }
                else
                {
                    writer.WriteString(name, value);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}

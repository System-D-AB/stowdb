using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Encoding;
using Stow.Layout.Layout;

namespace Stow.Layout.Catalog;

/// <summary>
/// 235 R4 (V62) — StowDB's catalogue, one key per record in each database's Crystal box <c>-meta-</c>.
/// <code>
/// layout                       -&gt; the layout version (refused on open if this build does not read it)
/// version                      -&gt; the catalogue version, bumped by every catalogue change (plan validity, 239 R4)
/// next\0index                  -&gt; the next index id; ids are never reused
/// seq                          -&gt; the end of the reserved document-sequence block (8 bytes, big-endian)
/// col\0{boxId:x8}              -&gt; a stow_box: id type, string-id length, created, state
/// idx\0{indexId:x8}            -&gt; an index: its stow_box's Crystal box id, its name, fields, state — never rewritten but its state
/// alias\0{boxId:x8}\0{name}    -&gt; the index id a name resolves to (V13 repoint)
/// stat\0width\0{indexId:x8}    -&gt; mean entry bytes
/// stat\0count\0{boxId:x8}      -&gt; documents, last measured
/// </code>
/// <para>
/// <b>A stow_box's name is Crystal's</b>: the Crystal box name. Nothing here records it, so a rename is one Crystal call.
/// An index is stored under its name within its stow_box, and loaded as <c>{box}/{name}</c>, the form the
/// engine has always used internally.
/// </para>
/// <para>A change writes only its own keys, in the batch that carries it (R4.3). Nothing rewrites the catalogue.</para>
/// </summary>
public static class CatalogStore
{
    /// <summary>
    /// The layout this build writes and reads: keys relative to the Crystal box, in one Crystal box per stow_box (235).
    /// Version 4 (spec 010): every stow_box the API creates is keyed by a UUIDv7, so a store written by an earlier build,
    /// which may hold stow_boxes with long or string ids, is refused on open rather than read under the new rule.
    /// Version 5 (spec 011): a string index entry is never made from a number or a boolean, a timestamp is never read in
    /// a local zone, and guid is a declared type; a store written earlier may hold entries made by the old rules, so it
    /// is refused on open (V12, V71).
    /// </summary>
    public const int LayoutVersion = 5;

    public const string Live = "live";
    public const string Dropping = "dropping";

    private const string BoxPrefix = "col\u0000";
    private const string IndexPrefix = "idx\u0000";
    private const string AliasPrefix = "alias\u0000";
    private const string WidthPrefix = "stat\u0000width\u0000";
    private const string CountPrefix = "stat\u0000count\u0000";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static byte[] LayoutKey { get; } = Utf8("layout");

    public static byte[] VersionKey { get; } = Utf8("version");

    /// <summary>
    /// Spec 004 R5: the security stamp, written in the batch of every write to the database's <c>-users-</c> or
    /// <c>-auth-</c>, so a reader knows by one point read whether its credentials are current.
    /// </summary>
    public static byte[] SecurityKey { get; } = Utf8("security");

    /// <summary>Spec 004 R6.2: in <c>-sys-</c>, the cluster's read policy (JSON), so a new primary inherits it.</summary>
    public static byte[] ReadPolicyKey { get; } = Utf8("read-policy");

    public static byte[] NextIndexKey { get; } = Utf8("next\u0000index");

    /// <summary>The document-sequence reservation (235 R6.4), kept beside the catalogue it shares a Crystal box with.</summary>
    public static byte[] SequenceKey { get; } = Utf8("seq");

    public static byte[] BoxKey(int boxId) => Utf8(BoxPrefix + Hex(boxId));

    public static byte[] IndexKey(int indexId) => Utf8(IndexPrefix + Hex(indexId));

    public static byte[] AliasKey(int boxId, string name) => Utf8(AliasPrefix + Hex(boxId) + "\u0000" + name);

    public static byte[] WidthKey(int indexId) => Utf8(WidthPrefix + Hex(indexId));

    public static byte[] CountKey(int boxId) => Utf8(CountPrefix + Hex(boxId));

    // ---- staging: each stages its own keys into the caller's batch ----

    /// <summary>A new database's catalogue: the layout, version 1, index ids from 1.</summary>
    public static void StageNew(OrderedWrite write, int meta)
    {
        write.Put(meta, LayoutKey, Utf8(LayoutVersion.ToString(CultureInfo.InvariantCulture)));
        StageVersion(write, meta, 1);
        StageNextIndexId(write, meta, 1);
    }

    public static void StageVersion(OrderedWrite write, int meta, int version) =>
        write.Put(meta, VersionKey, Utf8(version.ToString(CultureInfo.InvariantCulture)));

    public static void StageNextIndexId(OrderedWrite write, int meta, int next) =>
        write.Put(meta, NextIndexKey, Utf8(next.ToString(CultureInfo.InvariantCulture)));

    public static void StageBox(OrderedWrite write, int meta, BoxRecord box) =>
        write.Put(meta, BoxKey(box.BoxId), Utf8(JsonSerializer.Serialize(new BoxDto(
            ToDto(box.IdSpec),
            box.CreatedUtc,
            box.StringIdLength,
            box.State), Json)));

    /// <summary>An index record, under its name within its stow_box (<paramref name="name"/> has no stow_box prefix).</summary>
    public static void StageIndex(OrderedWrite write, int meta, int boxId, string name, IndexDefinition index) =>
        write.Put(meta, IndexKey(index.IndexId), Utf8(JsonSerializer.Serialize(new IndexDto(
            name,
            index.IndexId,
            boxId,
            [.. index.Key.Select(ToDto)],
            [.. index.Covered.Select(ToDto)],
            index.IsArray,
            index.EncoderVersion,
            index.State.ToString(),
            index.Failure,
            index.IsUnique,
            index.Kind), Json)));

    public static void StageAlias(OrderedWrite write, int meta, int boxId, string name, int indexId) =>
        write.Put(meta, AliasKey(boxId, name), Utf8(indexId.ToString(CultureInfo.InvariantCulture)));

    public static void StageWidth(OrderedWrite write, int meta, int indexId, double meanEntryBytes) =>
        write.Put(meta, WidthKey(indexId), Utf8(meanEntryBytes.ToString("R", CultureInfo.InvariantCulture)));

    public static void StageCount(OrderedWrite write, int meta, int boxId, long documents) =>
        write.Put(meta, CountKey(boxId), Utf8(documents.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// An index's removal: its entries in the stow_box's Crystal box (one range delete) and its records, in one batch
    /// (235 R3.4).
    /// </summary>
    public static void StageIndexRemoval(OrderedWrite write, int meta, int boxId, int indexId, IEnumerable<string> aliases)
    {
        var entries = LayoutKeys.IndexRange(indexId);
        write.DeleteRange(boxId, entries.Lower!, entries.Upper!);
        write.Delete(meta, IndexKey(indexId));
        write.Delete(meta, WidthKey(indexId));
        foreach (var alias in aliases)
        {
            write.Delete(meta, AliasKey(boxId, alias));
        }
    }

    /// <summary>Every record of a stow_box whose Crystal box is gone: step 3 of a drop (235 R5.3).</summary>
    public static void StageBoxRecordsRemoval(OrderedWrite write, int meta, CatalogRecords records, int boxId)
    {
        write.Delete(meta, BoxKey(boxId));
        write.Delete(meta, CountKey(boxId));
        foreach (var index in records.Indexes.Values.Where(i => i.Box == boxId))
        {
            write.Delete(meta, IndexKey(index.IndexId));
            write.Delete(meta, WidthKey(index.IndexId));
        }

        foreach (var (box, name) in records.Aliases.Keys.Where(k => k.Box == boxId))
        {
            write.Delete(meta, AliasKey(box, name));
        }
    }

    // ---- reading ----

    /// <summary>
    /// Every record in <c>-meta-</c>, strictly: a record that does not parse is refused by name (R4.4). Returns
    /// <c>null</c> when the Crystal box holds no catalogue, which is how a caller tells a new database from a damaged one.
    /// </summary>
    public static async Task<CatalogRecords?> ReadAsync(IOrderedStore meta, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(meta);
        var records = new CatalogRecords();
        var found = false;
        await foreach (var row in meta.ScanAsync(new KeyRange([0x00], [0xFF]), forward: true, cancellationToken)
                           .ConfigureAwait(false))
        {
            var key = global::System.Text.Encoding.UTF8.GetString(row.Key);
            var value = global::System.Text.Encoding.UTF8.GetString(row.Value);
            try
            {
                found |= Read(records, key, value, row.Value);
            }
            catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException or OverflowException)
            {
                throw new CatalogConflictException($"catalogue record '{Printable(key)}' does not parse: {exception.Message}");
            }
        }

        if (!found)
        {
            return null;
        }

        if (records.LayoutVersion != LayoutVersion)
        {
            throw new CatalogConflictException(
                $"the catalogue was written with layout v{records.LayoutVersion}; this build reads v{LayoutVersion}. " +
                "This data was written by an earlier StowDB; start with an empty data directory (V62).");
        }

        return records;
    }

    /// <summary>
    /// The catalogue the planner reads, from the records and Crystal box names. Only live stow_boxes whose Crystal box
    /// exists appear; <paramref name="boxNames"/> is Crystal's list (Crystal box id to name).
    /// </summary>
    public static CatalogState ToState(CatalogRecords records, IReadOnlyDictionary<int, string> boxNames)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(boxNames);
        var boxes = new List<BoxDefinition>();
        foreach (var box in records.Boxes.Values)
        {
            if (box.State == Live && boxNames.TryGetValue(box.BoxId, out var name))
            {
                boxes.Add(new BoxDefinition(name, box.BoxId, box.IdSpec, box.CreatedUtc, box.StringIdLength));
            }
        }

        var live = boxes.ToDictionary(b => b.BoxId, b => b.Name);
        var retained = new List<IndexDefinition>();
        foreach (var index in records.Indexes.Values)
        {
            if (live.TryGetValue(index.Box, out var boxName))
            {
                retained.Add(ToDefinition(index, boxName));
            }
        }

        var aliases = new List<AliasBinding>();
        foreach (var ((box, name), indexId) in records.Aliases)
        {
            if (live.TryGetValue(box, out var boxName) && records.Indexes.ContainsKey(indexId))
            {
                aliases.Add(new AliasBinding(boxName + "/" + name, indexId));
            }
        }

        var widths = new List<WidthNote>();
        foreach (var (indexId, width) in records.Widths)
        {
            var alias = aliases.FirstOrDefault(a => a.IndexId == indexId);
            if (alias is not null)
            {
                widths.Add(new WidthNote(alias.Alias, width));
            }
        }

        var counts = new List<BoxCountNote>();
        foreach (var (boxId, documents) in records.Counts)
        {
            if (live.TryGetValue(boxId, out var boxName))
            {
                counts.Add(new BoxCountNote(boxName, documents));
            }
        }

        return new CatalogState(records.Version, records.NextIndexId, boxes, aliases, retained, [], widths, counts);
    }

    private static bool Read(CatalogRecords records, string key, string value, byte[] raw)
    {
        switch (key)
        {
            case "layout":
                records.LayoutVersion = int.Parse(value, CultureInfo.InvariantCulture);
                return true;
            case "version":
                records.Version = int.Parse(value, CultureInfo.InvariantCulture);
                return true;
            case "next\u0000index":
                records.NextIndexId = int.Parse(value, CultureInfo.InvariantCulture);
                return true;
            case "seq":
            case "security":
            case "read-policy":
                return true;
        }

        if (key.StartsWith(BoxPrefix, StringComparison.Ordinal))
        {
            var boxId = ParseHex(key[BoxPrefix.Length..]);
            var dto = JsonSerializer.Deserialize<BoxDto>(value, Json) ?? throw new FormatException("empty box record");
            records.Boxes[boxId] = new BoxRecord(boxId, FromDto(dto.Id), dto.CreatedUtc, dto.StringIdLength, dto.State);
            return true;
        }

        if (key.StartsWith(IndexPrefix, StringComparison.Ordinal))
        {
            var dto = JsonSerializer.Deserialize<IndexDto>(value, Json) ?? throw new FormatException("empty index record");
            records.Indexes[dto.IndexId] = new StoredIndex(
                dto.IndexId,
                dto.Box,
                dto.Name,
                IndexPaths.LegacyArrayField([.. dto.Key.Select(FromDto)], dto.IsArray),
                [.. dto.Covered.Select(FromDto)],
                dto.EncoderVersion,
                Enum.Parse<IndexState>(dto.State),
                dto.Failure,
                dto.IsUnique,
                dto.Kind);
            return true;
        }

        if (key.StartsWith(AliasPrefix, StringComparison.Ordinal))
        {
            var rest = key[AliasPrefix.Length..];
            var separator = rest.IndexOf('\u0000', StringComparison.Ordinal);
            if (separator < 0)
            {
                throw new FormatException("an alias record has no name");
            }

            records.Aliases[(ParseHex(rest[..separator]), rest[(separator + 1)..])] = int.Parse(value, CultureInfo.InvariantCulture);
            return true;
        }

        if (key.StartsWith(WidthPrefix, StringComparison.Ordinal))
        {
            records.Widths[ParseHex(key[WidthPrefix.Length..])] = double.Parse(value, CultureInfo.InvariantCulture);
            return true;
        }

        if (key.StartsWith(CountPrefix, StringComparison.Ordinal))
        {
            records.Counts[ParseHex(key[CountPrefix.Length..])] = long.Parse(value, CultureInfo.InvariantCulture);
            return true;
        }

        throw new FormatException($"a key this build does not write ({raw.Length} bytes)");
    }

    private static IndexDefinition ToDefinition(StoredIndex index, string boxName)
    {
        var isArray = index.Key.Any(field => field.IsArray);
        return new IndexDefinition(
            boxName + "/" + index.Name,
            index.IndexId,
            boxName,
            index.Key,
            index.Covered,
            isArray,
            index.EncoderVersion,
            index.State,
            index.Failure,
            index.IsUnique,
            index.Kind);
    }

    private static byte[] Utf8(string value) => global::System.Text.Encoding.UTF8.GetBytes(value);

    private static string Hex(int id) => checked((uint)id).ToString("x8", CultureInfo.InvariantCulture);

    private static int ParseHex(string hex) =>
        checked((int)uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    private static string Printable(string key) => key.Replace('\u0000', '|');

    private sealed record FieldDto(string? Path, string Type, string Direction, bool Fold, bool IsArray = false);

    private sealed record BoxDto(FieldDto Id, DateTime CreatedUtc, int? StringIdLength, string State);

    private sealed record IndexDto(
        string Name,
        int IndexId,
        int Box,
        FieldDto[] Key,
        FieldDto[] Covered,
        bool IsArray,
        int EncoderVersion,
        string State,
        string? Failure,
        bool IsUnique = false,
        string? Kind = null);

    // Enums are written as NAMES, never as ordinals: adding a FieldType would otherwise silently renumber every
    // stored spec.
    private static FieldDto ToDto(FieldSpec f) =>
        new(f.Path, f.Type.ToString(), f.Direction.ToString(), f.FoldInvariant, f.IsArray);

    private static FieldSpec FromDto(FieldDto d) => new(
        Enum.Parse<FieldType>(d.Type),
        Enum.Parse<SortDirection>(d.Direction),
        d.Fold,
        d.Path,
        d.IsArray);
}

/// <summary>A stow_box's record in <c>-meta-</c>. Its name is its Crystal box name.</summary>
public sealed record BoxRecord(
    int BoxId,
    FieldSpec IdSpec,
    DateTime CreatedUtc,
    int? StringIdLength,
    string State = CatalogStore.Live);

/// <summary>An index's record in <c>-meta-</c>: <see cref="Name"/> is its name within its stow_box.</summary>
public sealed record StoredIndex(
    int IndexId,
    int Box,
    string Name,
    IReadOnlyList<FieldSpec> Key,
    IReadOnlyList<FieldSpec> Covered,
    int EncoderVersion,
    IndexState State,
    string? Failure,
    bool IsUnique,
    string? Kind);

/// <summary>Every record of one database's catalogue, as stored. <see cref="CatalogStore.ToState"/> makes the planner's view.</summary>
public sealed class CatalogRecords
{
    public int LayoutVersion { get; set; }

    public int Version { get; set; }

    public int NextIndexId { get; set; } = 1;

    public Dictionary<int, BoxRecord> Boxes { get; } = new();

    public Dictionary<int, StoredIndex> Indexes { get; } = new();

    public Dictionary<(int Box, string Name), int> Aliases { get; } = new();

    public Dictionary<int, double> Widths { get; } = new();

    public Dictionary<int, long> Counts { get; } = new();
}

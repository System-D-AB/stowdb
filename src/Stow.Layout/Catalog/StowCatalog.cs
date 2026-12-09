using System;
using System.Collections.Generic;
using System.Linq;
using Stow.Layout.Encoding;

namespace Stow.Layout.Catalog;

/// <summary>A stow_box: a named, typed container of documents. Ids are catalog-internal.</summary>
/// <summary>
/// A stow_box. <paramref name="CreatedUtc"/> and <paramref name="StringIdLength"/> are what a stow_box
/// reports (229 C1); stow_boxes declared before them read back as <c>default</c> and <c>null</c>.
/// </summary>
public sealed record BoxDefinition(
    string Name,
    int BoxId,
    FieldSpec IdSpec,
    DateTime CreatedUtc = default,
    int? StringIdLength = null);

/// <summary>
/// A declared access path. <paramref name="Covered"/> is 207 C1: covered attributes ride
/// in the index entry's <b>value</b>, chosen by <b>declaration</b> — not by the planner,
/// which cannot create an entry that was never written, and not by a heuristic, because an
/// implicit rule that changes write cost is the opposite of a closed surface.
/// <para>
/// <paramref name="IsArray"/> changes cardinality, never shape: an array index writes one
/// entry per element, and those entries are byte-identical to a scalar index's.
/// </para>
/// </summary>
/// <summary>
/// Only <see cref="IndexState.Ready"/> is selectable. A building index is a
/// correct-looking path over an incomplete key range (208 R2).
/// </summary>
public enum IndexState
{
    Building,
    Ready,
    Failed,
}

public sealed record IndexDefinition(
    string Name,
    int IndexId,
    string Box,
    IReadOnlyList<FieldSpec> Key,
    IReadOnlyList<FieldSpec> Covered,
    bool IsArray,
    int EncoderVersion = Stow.Layout.Encoding.EncoderVersion.Current,
    IndexState State = IndexState.Ready,
    string? Failure = null,
    bool IsUnique = false,
    string? Kind = null);

/// <summary>
/// What 212's cost model reads (207 C2). Published as <b>data</b> rather than as a
/// convention, because 204.3 exists so cost can value covering — and a covering index the
/// cost model cannot see is a write cost with no read benefit.
/// </summary>
public sealed record PlanningFacts(
    string Index,
    string Box,
    IReadOnlyList<FieldSpec> Key,
    IReadOnlyList<FieldSpec> Covered,
    bool IsArray)
{
    /// <summary>True when the path answers the query without a document fetch.</summary>
    public bool CoversAll(IReadOnlyList<int> requestedCoveredOrdinals) =>
        requestedCoveredOrdinals.Count > 0
        && requestedCoveredOrdinals.All(ordinal => ordinal >= 0 && ordinal < Covered.Count);
}

/// <summary>
/// 207 R5.2 — V42's surface grows by declaration, retroactively, while a planner assumes a
/// fixed schema. <see cref="Version"/> is the plan validity token, following StowDB's
/// spec 043 (<c>catalog_version</c> + snapshot invalidation).
/// </summary>
public sealed class StowCatalog
{
    private readonly Dictionary<string, BoxDefinition> _boxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IndexDefinition> _indexes = new(StringComparer.Ordinal);
    private readonly Dictionary<int, IndexDefinition> _retained = new();
    private readonly HashSet<string> _dropped = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _widths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _boxCounts = new(StringComparer.Ordinal);
    private readonly HashSet<int> _droppedIds = new();
    private readonly object _gate = new();
    private int _nextId = 1;

    public int Version { get; private set; }

    public BoxDefinition DeclareBox(string name, FieldSpec idSpec) => DeclareBox(name, idSpec, default, null);

    public BoxDefinition DeclareBox(string name, FieldSpec idSpec, DateTime createdUtc, int? stringIdLength)
    {
        if (_boxes.ContainsKey(name))
        {
            throw new CatalogConflictException($"box '{name}' already exists");
        }

        var box = new BoxDefinition(name, _nextId++, idSpec, createdUtc, stringIdLength);
        _boxes.Add(name, box);
        Version++;
        return box;
    }

    /// <summary>
    /// Removes the stow_box and every index on it, and returns those indexes (current and retained) so the
    /// caller can delete their key ranges in the same batch as the catalogue write (229 C3).
    /// </summary>
    public IReadOnlyList<IndexDefinition> DropBox(string name)
    {
        if (!_boxes.Remove(name))
        {
            throw new CatalogConflictException($"box '{name}' does not exist");
        }

        var removed = new Dictionary<int, IndexDefinition>();
        foreach (var (alias, index) in _indexes.Where(pair => pair.Value.Box == name).ToList())
        {
            _indexes.Remove(alias);
            _dropped.Add(alias);
            _widths.Remove(alias);
            removed[index.IndexId] = index;
        }

        foreach (var (id, index) in _retained.Where(pair => pair.Value.Box == name).ToList())
        {
            _retained.Remove(id);
            removed[id] = index;
        }

        _boxCounts.Remove(name);
        Version++;
        return [.. removed.Values];
    }

    /// <summary>
    /// Renames the stow_box in the catalogue only. Keys carry <c>box_id</c> and <c>index_id</c>, never names,
    /// so no document or index entry moves (229 C3). Indexes refer to their stow_box by name and follow it.
    /// </summary>
    public void RenameBox(string from, string to)
    {
        if (!_boxes.TryGetValue(from, out var box))
        {
            throw new CatalogConflictException($"box '{from}' does not exist");
        }

        if (_boxes.ContainsKey(to))
        {
            throw new CatalogConflictException($"box '{to}' already exists");
        }

        _boxes.Remove(from);
        _boxes.Add(to, box with { Name = to });
        foreach (var (alias, index) in _indexes.Where(pair => pair.Value.Box == from).ToList())
        {
            _indexes[alias] = index with { Box = to };
        }

        foreach (var (id, index) in _retained.Where(pair => pair.Value.Box == from).ToList())
        {
            _retained[id] = index with { Box = to };
        }

        if (_boxCounts.Remove(from, out var count))
        {
            _boxCounts[to] = count;
        }

        Version++;
    }

    /// <summary>
    /// Additive, so 207 R5.4 holds: a plan built before this call is still <b>correct</b>
    /// afterwards — it reads indexes that still exist. It is merely unaware of the new one.
    /// Suboptimal is allowed; incorrect is not.
    /// </summary>
    public IndexDefinition DeclareIndex(
        string name,
        string box,
        IReadOnlyList<FieldSpec> key,
        IReadOnlyList<FieldSpec>? covered = null,
        bool isArray = false,
        IndexState state = IndexState.Ready,
        bool isUnique = false,
        string? kind = null)
    {
        if (!_boxes.ContainsKey(box))
        {
            throw new CatalogConflictException($"box '{box}' does not exist");
        }

        if (_indexes.ContainsKey(name) || _dropped.Contains(name))
        {
            throw new CatalogConflictException($"index '{name}' already exists");
        }

        if (key.Count == 0)
        {
            throw new CatalogConflictException($"index '{name}' declares no key fields");
        }

        var prepared = IndexPaths.Prepare(name, key, covered ?? [], isArray);
        if (isUnique && prepared.Covered.Count > 0)
        {
            throw new CatalogConflictException(
                $"index '{name}' is unique, so its value is the document id and it cannot cover other fields.");
        }

        var definition = new IndexDefinition(
            name,
            _nextId++,
            box,
            prepared.Key,
            prepared.Covered,
            prepared.IsArray,
            State: state,
            IsUnique: isUnique,
            Kind: kind);
        _indexes.Add(name, definition);
        _retained[definition.IndexId] = definition;
        Version++;
        return definition;
    }

    /// <summary>
    /// 208 R2. The loader publishes <see cref="IndexState.Ready"/> when it finishes.
    /// Until then the index is invisible to planning.
    /// </summary>
    public void SetState(string name, IndexState state, string? failure = null)
    {
        if (!_indexes.TryGetValue(name, out var current))
        {
            throw new CatalogConflictException($"index '{name}' does not exist");
        }

        var updated = current with { State = state, Failure = failure };
        _indexes[name] = updated;
        _retained[updated.IndexId] = updated;
        Version++;
    }

    /// <summary>
    /// V13. <paramref name="replacement"/> was built under its own id. After this
    /// call the alias resolves to that id, and the previous id stays readable
    /// until something drops its keys. A plan that already captured the old id
    /// is still the plan for those keys.
    /// </summary>
    public void Repoint(string alias, string replacement)
    {
        if (!_indexes.TryGetValue(alias, out var current))
        {
            throw new CatalogConflictException($"index '{alias}' does not exist");
        }

        if (!_indexes.TryGetValue(replacement, out var next))
        {
            throw new CatalogConflictException($"index '{replacement}' does not exist");
        }

        if (next.State != IndexState.Ready)
        {
            throw new CatalogConflictException($"index '{replacement}' is not ready");
        }

        if (!string.Equals(current.Box, next.Box, StringComparison.Ordinal))
        {
            throw new CatalogConflictException($"index '{replacement}' is not on box '{current.Box}'");
        }

        _retained[current.IndexId] = current;
        var swapped = next with { Name = alias };
        _indexes[alias] = swapped;
        _indexes.Remove(replacement);
        _retained[swapped.IndexId] = swapped;
        Version++;
    }

    /// <summary>An id a plan already holds. Absent after the process forgets it, not after a repoint.</summary>
    public IndexDefinition? RetainedIndex(int indexId) =>
        _retained.TryGetValue(indexId, out var index) ? index : null;

    /// <summary>
    /// 207 E4 — <b>a drop fences outstanding plans; it does not silently break them.</b>
    /// This is the one case where R5.4's guarantee cannot hold: a plan that reads this
    /// index can no longer be correct. So the index is remembered as dropped, and a
    /// snapshot taken before the drop <b>refuses by name</b> when asked for it
    /// (<see cref="CatalogSnapshot.RequireIndex"/>). The alternative — refusing the drop
    /// while plans exist — makes an administrative action wait on query traffic.
    /// <para>The id is never reused, because keys bearing it may survive until compaction.</para>
    /// </summary>
    public void DropIndex(string name)
    {
        if (!_indexes.Remove(name))
        {
            throw new CatalogConflictException($"index '{name}' does not exist");
        }

        _dropped.Add(name);
        Version++;
    }

    /// <summary>
    /// Mean bytes of one index entry, measured by a sample. It is an average: a string
    /// index whose values vary in length estimates worse than a long index. Not a
    /// per-write counter — 207 measured write amplification at 35.85x, so a maintained
    /// counter is paid 35 times over. Does not bump <see cref="Version"/>.
    /// </summary>
    public void SetMeanEntryWidth(string index, double meanBytes)
    {
        ArgumentNullException.ThrowIfNull(index);
        if (double.IsNaN(meanBytes) || double.IsInfinity(meanBytes) || meanBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(meanBytes));
        }

        _widths[index] = meanBytes;
    }

    public double? MeanEntryWidth(string index) =>
        _widths.TryGetValue(index, out var width) ? width : null;

    public IReadOnlyDictionary<string, double> MeanEntryWidths => _widths;

    /// <summary>Documents in the stow_box, for selectivity as a fraction. Observed, not maintained per write.</summary>
    public void SetBoxCardinality(string box, long documents)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (documents < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(documents));
        }

        _boxCounts[box] = documents;
    }

    public long? BoxCardinality(string box) =>
        _boxCounts.TryGetValue(box, out var count) ? count : null;

    public IReadOnlyDictionary<string, long> BoxCardinalities => _boxCounts;

    /// <summary>
    /// Everything needed to rebuild this catalogue, including <see cref="NextId"/>.
    /// <b>The sequence is part of the state, not a counter that restarts</b> (207 H2): a
    /// reused id after a restart would graft new entries onto an older index's keys, and the
    /// seeks would succeed.
    /// </summary>
    public CatalogState Export() => new(
        Version,
        _nextId,
        [.. _boxes.Values],
        [.. _indexes.Select(pair => new AliasBinding(pair.Key, pair.Value.IndexId))],
        [.. _retained.Values],
        [.. _dropped],
        [.. _widths.Select(pair => new WidthNote(pair.Key, pair.Value))],
        [.. _boxCounts.Select(pair => new BoxCountNote(pair.Key, pair.Value))]);

    public static StowCatalog Import(CatalogState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var catalog = new StowCatalog();
        catalog.Version = state.Version;
        catalog._nextId = state.NextId;
        foreach (var box in state.Boxes)
        {
            catalog._boxes.Add(box.Name, box);
        }

        foreach (var index in state.Retained)
        {
            catalog._retained[index.IndexId] = index;
        }

        // The alias binding is separate from the definition on purpose: a V13 repoint moves
        // the alias to a new id while the old id's record — and its keys — stay readable.
        foreach (var binding in state.Aliases)
        {
            catalog._indexes[binding.Alias] = catalog._retained[binding.IndexId] with { Name = binding.Alias };
        }

        foreach (var name in state.Dropped)
        {
            catalog._dropped.Add(name);
        }

        if (state.Widths != null)
        {
            foreach (var width in state.Widths)
            {
                catalog.SetMeanEntryWidth(width.Index, width.MeanEntryBytes);
            }
        }

        if (state.BoxCounts != null)
        {
            foreach (var count in state.BoxCounts)
            {
                catalog.SetBoxCardinality(count.Box, count.Documents);
            }
        }

        return catalog;
    }

    public int NextId => _nextId;

    public CatalogSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new(Version,
                new Dictionary<string, BoxDefinition>(_boxes, StringComparer.Ordinal),
                new Dictionary<string, IndexDefinition>(_indexes, StringComparer.Ordinal),
                new Dictionary<int, IndexDefinition>(_retained),
                new Dictionary<string, double>(_widths, StringComparer.Ordinal),
                new Dictionary<string, long>(_boxCounts, StringComparer.Ordinal),
                this);
        }
    }

    /// <summary>
    /// 235 R4: replaces this catalogue with <paramref name="state"/>, read back from <c>-meta-</c> after a change, in
    /// place, so every holder (the writer, the planner) sees it at once. An index id that was in the catalogue and
    /// is not in <paramref name="state"/> is remembered as dropped, so a plan made before still refuses by name.
    /// </summary>
    public void Load(CatalogState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var loaded = Import(state);
        lock (_gate)
        {
            foreach (var id in _retained.Keys)
            {
                if (!loaded._retained.ContainsKey(id))
                {
                    _droppedIds.Add(id);
                }
            }

            Version = loaded.Version;
            _nextId = loaded._nextId;
            Replace(_boxes, loaded._boxes);
            Replace(_indexes, loaded._indexes);
            Replace(_retained, loaded._retained);
            Replace(_widths, loaded._widths);
            Replace(_boxCounts, loaded._boxCounts);
            _dropped.Clear();
        }
    }

    private static void Replace<TKey, TValue>(Dictionary<TKey, TValue> target, Dictionary<TKey, TValue> source)
        where TKey : notnull
    {
        target.Clear();
        foreach (var (key, value) in source)
        {
            target[key] = value;
        }
    }

    internal bool IsDropped(string index) => _dropped.Contains(index);

    internal bool IsDroppedId(int indexId)
    {
        lock (_gate)
        {
            return _droppedIds.Contains(indexId);
        }
    }
}

/// <summary>
/// The catalog as one plan sees it. A plan holds a snapshot; the snapshot is the
/// <c>catalog_version</c> it was built at.
/// </summary>
public sealed class CatalogSnapshot
{
    private readonly Dictionary<string, BoxDefinition> _boxes;
    private readonly Dictionary<string, IndexDefinition> _indexes;
    private readonly Dictionary<int, IndexDefinition> _retained;
    private readonly Dictionary<string, double> _widths;
    private readonly Dictionary<string, long> _boxCounts;
    private readonly StowCatalog _owner;

    internal CatalogSnapshot(
        int version,
        Dictionary<string, BoxDefinition> boxes,
        Dictionary<string, IndexDefinition> indexes,
        Dictionary<int, IndexDefinition> retained,
        Dictionary<string, double> widths,
        Dictionary<string, long> boxCounts,
        StowCatalog owner)
    {
        Version = version;
        _boxes = boxes;
        _indexes = indexes;
        _retained = retained;
        _widths = widths;
        _boxCounts = boxCounts;
        _owner = owner;
    }

    public int Version { get; }

    public IReadOnlyCollection<IndexDefinition> Indexes => _indexes.Values;

    public IReadOnlyCollection<BoxDefinition> Boxes => _boxes.Values;

    public bool TryBox(string name, out BoxDefinition? box) => _boxes.TryGetValue(name, out box);

    public BoxDefinition Box(string name) =>
        _boxes.TryGetValue(name, out var box)
            ? box
            : throw new CatalogConflictException($"box '{name}' does not exist");

    public IEnumerable<IndexDefinition> IndexesOf(string box)
    {
        foreach (var index in _indexes.Values)
        {
            if (string.Equals(index.Box, box, StringComparison.Ordinal))
            {
                yield return index;
            }
        }
    }

    /// <summary>207 C2 — the covering declaration, as data a cost model can read.</summary>
    public IReadOnlyList<PlanningFacts> Facts() =>
        _indexes.Values
            .Where(i => i.State == IndexState.Ready)
            .Select(i => new PlanningFacts(i.Name, i.Box, i.Key, i.Covered, i.IsArray))
            .ToList();

    /// <summary>
    /// Reading an index through a snapshot taken before it was dropped is refused
    /// <b>by name</b>, with the remedy. Silence is the failure mode this product exists to
    /// avoid, and a stale plan reading a dropped index is exactly that failure.
    /// </summary>
    public IndexDefinition RequireIndex(string name)
    {
        if (_indexes.TryGetValue(name, out var index))
        {
            if (_owner.IsDropped(name) || _owner.IsDroppedId(index.IndexId))
            {
                throw new StalePlanException(
                    $"index '{name}' was dropped after this plan was built at catalog version {Version}; re-plan");
            }

            Stow.Layout.Encoding.EncoderVersion.RequireMatch(name, index.EncoderVersion);
            return index;
        }

        throw new CatalogConflictException($"index '{name}' does not exist");
    }

    public IndexDefinition? RetainedIndex(int indexId) =>
        _retained.TryGetValue(indexId, out var index) ? index : null;

    public double? MeanEntryWidth(string index) =>
        _widths.TryGetValue(index, out var width) ? width : null;

    public long? BoxCardinality(string box) =>
        _boxCounts.TryGetValue(box, out var count) ? count : null;
}

/// <summary>Which id an alias currently resolves to. Separate from the definition (V13).</summary>
public sealed record AliasBinding(string Alias, int IndexId);

/// <summary>The whole catalogue, in a form that can be written down and read back.</summary>
public sealed record WidthNote(string Index, double MeanEntryBytes);

public sealed record BoxCountNote(string Box, long Documents);

public sealed record CatalogState(
    int Version,
    int NextId,
    IReadOnlyList<BoxDefinition> Boxes,
    IReadOnlyList<AliasBinding> Aliases,
    IReadOnlyList<IndexDefinition> Retained,
    IReadOnlyList<string> Dropped,
    IReadOnlyList<WidthNote>? Widths = null,
    IReadOnlyList<BoxCountNote>? BoxCounts = null);

/// <summary>A declaration that contradicts the catalog.</summary>
public sealed class CatalogConflictException : Exception
{
    public CatalogConflictException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// The catalog moved under a cached plan in the one way that makes it incorrect rather
/// than merely suboptimal. Refused by name (207 E4).
/// </summary>
public sealed class StalePlanException : Exception
{
    public StalePlanException(string message)
        : base(message)
    {
    }
}

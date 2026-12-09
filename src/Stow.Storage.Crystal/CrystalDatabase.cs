using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Stow.Layout.Catalog;
using Stow.Planning;
using Stow.Execution;
using Stow.Layout.Encoding;
using Stow.Layout;
using Stow.Storage.Kernel;
using Stow.Layout.Layout;
using CW = Stow.Layout.Writes;
using AggregateOp = Stow.Algebra.AggregateOp;
using Stow.Engine;

namespace Stow.Storage.Crystal;

/// <summary>
/// One StowDB database on one SystemD.Crystal database (235, V62): one Crystal box per stow_box, StowDB's catalogue in the
/// Crystal box <c>-meta-</c>, one document writer.
/// <para>
/// <b>stow_box names are Crystal's</b> (the Crystal box names). <c>-meta-</c> holds everything else, keyed by Crystal box id. After
/// every catalogue change the catalogue is read back from <c>-meta-</c> and Crystal's list of Crystal boxes, and loaded in place
/// (235 R4.3), so the writer and the planner see it at once.
/// </para>
/// </summary>
public sealed class CrystalDatabase : IStowDatabase
{
    private readonly CrystalEngine _engine;
    private int _closed;

    private CrystalDatabase(CrystalEngine engine, string name, KernelDatabase database, CatalogRecords records, StowCatalog catalog)
    {
        _engine = engine;
        Name = name;
        Database = database;
        Records = records;
        Catalog = catalog;
        Writer = new DocumentWriter(database, catalog)
        {
            // Spec 004 R5.1: a change to users or grants carries a new security stamp in its own batch.
            AlsoStage = (write, box) =>
            {
                if (box is InternalBoxes.Users or InternalBoxes.Auth)
                {
                    write.Put(database.MetaId, CatalogStore.SecurityKey, System.Text.Encoding.UTF8.GetBytes(Guid.CreateVersion7().ToString("N")));
                }
            },
        };
    }

    public string Name { get; }

    internal KernelDatabase Database { get; }

    internal StowCatalog Catalog { get; }

    /// <summary>The catalogue's records as last read from <c>-meta-</c>. Changed only under <see cref="CatalogGate"/>.</summary>
    internal CatalogRecords Records { get; private set; }

    internal DocumentWriter Writer { get; }

    /// <summary>Serialises catalogue changes in this database. Reads take the snapshot without it.</summary>
    internal SemaphoreSlim CatalogGate { get; } = new(1, 1);

    internal bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>The longest string id a stow_box may declare, as StowDB has always allowed.</summary>
    public const int MaxStringIdLength = 255;

    /// <summary>
    /// Opens StowDB's view of a Crystal database: its Crystal box <c>-meta-</c> (made, with a new catalogue, when the
    /// database has none), the catalogue, and the repairs of 235 R5.4 for anything a crash interrupted. The repairs
    /// made are reported to <paramref name="repaired"/>.
    /// </summary>
    internal static async Task<CrystalDatabase> OpenAsync(
        CrystalEngine engine,
        string name,
        SystemD.Crystal.CrystalDatabase handle,
        Action<string> repaired,
        bool repair,
        CancellationToken cancellationToken)
    {
        var kernel = KernelDatabase.Open(handle, out var created);
        var meta = kernel.Store(kernel.MetaId);
        var records = await CatalogStore.ReadAsync(meta, cancellationToken).ConfigureAwait(false);
        if (records is null && !repair)
        {
            // Spec 003: on a node that is not primary the catalogue arrives by replication; none yet means none to read.
            throw new Stow.Engine.NotPrimaryException($"Database '{name}' has not been replicated to this node yet.");
        }

        if (records is null)
        {
            if (!created)
            {
                repaired($"Database '{name}' had a '-meta-' box with no catalogue (an interrupted create); a new catalogue was written.");
            }

            var write = new OrderedWrite { Sync = true };
            CatalogStore.StageNew(write, kernel.MetaId);
            await kernel.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
            records = await CatalogStore.ReadAsync(meta, cancellationToken).ConfigureAwait(false)
                ?? throw new CatalogConflictException($"database '{name}': a new catalogue was written and not read back");
        }

        if (repair && await RecoverAsync(name, kernel, records, repaired, cancellationToken).ConfigureAwait(false))
        {
            records = await CatalogStore.ReadAsync(meta, cancellationToken).ConfigureAwait(false)
                ?? throw new CatalogConflictException($"database '{name}': the catalogue vanished during recovery");
        }

        var catalog = new StowCatalog();
        catalog.Load(CatalogStore.ToState(records, kernel.BoxNames()));
        return new CrystalDatabase(engine, name, kernel, records, catalog);
    }

    /// <summary>
    /// 235 R5.4: finishes what a crash interrupted, from the records and Crystal's list of Crystal boxes. Returns whether anything
    /// was repaired.
    /// </summary>
    private static async Task<bool> RecoverAsync(
        string name,
        KernelDatabase kernel,
        CatalogRecords records,
        Action<string> repaired,
        CancellationToken cancellationToken)
    {
        var boxes = kernel.BoxNames();
        var write = new OrderedWrite { Sync = true };
        var any = false;
        foreach (var (boxId, boxName) in boxes)
        {
            if (boxId != kernel.MetaId && !records.Boxes.ContainsKey(boxId))
            {
                kernel.Handle.Boxes.Drop(kernel.Resolve(boxId));
                repaired($"Database '{name}': Crystal box '{boxName}' had no box record (an interrupted create) and was dropped.");
                any = true;
            }
        }

        foreach (var stowBox in records.Boxes.Values)
        {
            var live = boxes.TryGetValue(stowBox.BoxId, out var boxName);
            if (stowBox.State == CatalogStore.Dropping)
            {
                if (live)
                {
                    kernel.Handle.Boxes.Drop(kernel.Resolve(stowBox.BoxId));
                }

                CatalogStore.StageBoxRecordsRemoval(write, kernel.MetaId, records, stowBox.BoxId);
                repaired($"Database '{name}': the drop of box {boxName ?? stowBox.BoxId.ToString(System.Globalization.CultureInfo.InvariantCulture)} was finished.");
                any = true;
            }
            else if (!live)
            {
                throw new CatalogConflictException(
                    $"database '{name}': box {stowBox.BoxId} is recorded live but Crystal does not hold its Crystal box; the catalogue is damaged");
            }
        }

        foreach (var index in records.Indexes.Values)
        {
            if (!records.Boxes.ContainsKey(index.Box))
            {
                write.Delete(kernel.MetaId, CatalogStore.IndexKey(index.IndexId));
                write.Delete(kernel.MetaId, CatalogStore.WidthKey(index.IndexId));
                repaired($"Database '{name}': index record {index.IndexId} of a dropped box was removed.");
                any = true;
            }
        }

        if (write.Count > 0)
        {
            await kernel.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
        }

        kernel.Refresh();
        return any;
    }

    /// <summary>A value of <c>-meta-</c> as stored now, or null.</summary>
    internal async Task<string?> ReadMetaAsync(byte[] key, CancellationToken cancellationToken)
    {
        var value = await Database.Store(Database.MetaId).GetAsync(key, cancellationToken).ConfigureAwait(false);
        return value is null || value.Length == 0 ? null : System.Text.Encoding.UTF8.GetString(value);
    }

    internal async Task WriteMetaAsync(byte[] key, string value, CancellationToken cancellationToken)
    {
        var write = new OrderedWrite { Sync = true };
        write.Put(Database.MetaId, key, System.Text.Encoding.UTF8.GetBytes(value));
        await Database.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Spec 004 R4.2: on a node that is not primary, replication changes the catalogue beneath this view. One point read
    /// of <c>-meta-</c>'s version; when it moved, the catalogue is read again before the request plans.
    /// </summary>
    internal async Task EnsureCurrentAsync(CancellationToken cancellationToken)
    {
        if (await ReadMetaAsync(CatalogStore.VersionKey, cancellationToken).ConfigureAwait(false) is not { } stored
            || int.Parse(stored, System.Globalization.CultureInfo.InvariantCulture) == Records.Version)
        {
            return;
        }

        await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReloadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CatalogGate.Release();
        }
    }

    /// <summary>Re-reads the catalogue from <c>-meta-</c> and Crystal's list of Crystal boxes, and loads it in place. Under the gate.</summary>
    private async Task ReloadAsync(CancellationToken cancellationToken)
    {
        Database.Refresh();
        Records = await CatalogStore.ReadAsync(Database.Store(Database.MetaId), cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogConflictException($"database '{Name}': the catalogue is gone");
        Catalog.Load(CatalogStore.ToState(Records, Database.BoxNames()));
    }

    /// <summary>A catalogue change's batch: Strict, carrying the next catalogue version.</summary>
    private OrderedWrite CatalogueBatch()
    {
        var write = new OrderedWrite { Sync = true };
        CatalogStore.StageVersion(write, Database.MetaId, Records.Version + 1);
        return write;
    }

    public async Task<BoxInfo> CreateBoxAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (DatabaseNameRules.IsSystem(Name))
        {
            throw new SystemDatabaseProtectedException("used as a boxName store");
        }

        ValidateBoxName(name);

        await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var box = await CreateBoxCoreAsync(name, DocumentIdSpec, null, cancellationToken).ConfigureAwait(false);
            return ToInfo(box);
        }
        finally
        {
            CatalogGate.Release();
        }
    }

    /// <summary>An engine stow_box (<c>-users-</c>, <c>-auth-</c>): the same lifecycle, without the public name rules.</summary>
    internal async Task CreateInternalBoxAsync(string name, FieldSpec idSpec, CancellationToken cancellationToken)
    {
        await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Catalog.Snapshot().TryBox(name, out _))
            {
                await CreateBoxCoreAsync(name, idSpec, idSpec.Type == FieldType.String ? MaxStringIdLength : null, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            CatalogGate.Release();
        }
    }

    /// <summary>
    /// 235 R5.1: the Crystal box is created in Crystal, then its record is committed Strict. Until both are done the
    /// stow_box does not exist to callers; a crash between them leaves a Crystal box without a record, which the next open
    /// drops. Under the gate.
    /// </summary>
    private async Task<BoxDefinition> CreateBoxCoreAsync(string name, FieldSpec idSpec, int? stringIdLength, CancellationToken cancellationToken)
    {
        if (Catalog.Snapshot().TryBox(name, out _) || Database.Handle.Boxes.Find(name) is not null)
        {
            throw new BoxAlreadyExistsException(Name, name);
        }

        SystemD.Crystal.Box box;
        try
        {
            box = Database.Handle.Boxes.Create(name);
        }
        catch (SystemD.Crystal.BoxNameTakenException)
        {
            throw new BoxAlreadyExistsException(Name, name);
        }

        var write = CatalogueBatch();
        CatalogStore.StageBox(write, Database.MetaId, new BoxRecord(checked((int)box.Id), idSpec, DateTime.UtcNow, stringIdLength));
        await Database.ApplyAsync(write, cancellationToken).ConfigureAwait(false);
        await ReloadAsync(cancellationToken).ConfigureAwait(false);
        return Catalog.Snapshot().Box(name);
    }

    /// <summary>
    /// 235 R5.3: the record is marked <c>dropping</c> (refused as not found from here), the Crystal box is dropped in Crystal
    /// (its documents, index entries and bodies in one range delete), then the records are removed. A crash between
    /// the steps is finished by the next open.
    /// </summary>
    public async Task DropBoxAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var box = RequireBox(name);
            var record = Records.Boxes[box.BoxId];
            var dropping = CatalogueBatch();
            CatalogStore.StageBox(dropping, Database.MetaId, record with { State = CatalogStore.Dropping });
            await Database.ApplyAsync(dropping, cancellationToken).ConfigureAwait(false);

            Database.Handle.Boxes.Drop(Database.Resolve(box.BoxId));

            var removal = new OrderedWrite { Sync = true };
            CatalogStore.StageBoxRecordsRemoval(removal, Database.MetaId, Records, box.BoxId);
            await Database.ApplyAsync(removal, CancellationToken.None).ConfigureAwait(false);
            await ReloadAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            CatalogGate.Release();
        }
    }

    /// <summary>235 R5.2: one Crystal box rename. The Crystal box id, documents, indexes and statistics are untouched.</summary>
    public async Task RenameBoxAsync(string from, string to, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        ValidateBoxName(to);
        await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var box = RequireBox(from);
            if (Catalog.Snapshot().TryBox(to, out _) || Database.Handle.Boxes.Find(to) is not null)
            {
                throw new BoxAlreadyExistsException(Name, to);
            }

            try
            {
                Database.Handle.Boxes.Rename(Database.Resolve(box.BoxId), to);
            }
            catch (SystemD.Crystal.BoxNameTakenException)
            {
                throw new BoxAlreadyExistsException(Name, to);
            }

            await Database.ApplyAsync(CatalogueBatch(), cancellationToken).ConfigureAwait(false);
            await ReloadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CatalogGate.Release();
        }
    }

    public Task<BoxInfo> GetBoxAsync(string name, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ToInfo(RequireBox(name)));
    }

    /// <summary>User stow_boxes, ordered by code. The engine's own stow_boxes are never listed (V52).</summary>
    public Task<IReadOnlyList<BoxInfo>> ListBoxesAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        cancellationToken.ThrowIfCancellationRequested();
        var list = new List<BoxInfo>();
        foreach (var box in Catalog.Snapshot().Boxes)
        {
            if (!IsInternal(box.Name))
            {
                list.Add(ToInfo(box));
            }
        }

        list.Sort((a, b) => a.Code.CompareTo(b.Code));
        return Task.FromResult<IReadOnlyList<BoxInfo>>(list);
    }

    /// <summary>A user stow_box by name. An engine stow_box is not one, and is reported as missing.</summary>
    internal BoxDefinition RequireBox(string name)
    {
        if (IsInternal(name) || !Catalog.Snapshot().TryBox(name, out var box) || box is null)
        {
            throw new BoxNotFoundException(Name, name);
        }

        return box;
    }

    /// <summary>Names beginning with <c>_</c> or <c>-</c> are the protocol's and StowDB's own (235 R12).</summary>
    internal static bool IsInternal(string name) => name.Length > 0 && (name[0] == '_' || name[0] == '-');

    private static void ValidateBoxName(string name)
    {
        if (!ReservedNames.IsAllowed(name, out var reason))
        {
            throw new InvalidNameException(name ?? "", reason);
        }

        if (name.Length > DatabaseNameRules.MaxLength)
        {
            throw new InvalidNameException(name, $"A boxName name may be at most {DatabaseNameRules.MaxLength} characters.");
        }
    }

    /// <summary>
    /// Every stow_box the API creates keys its documents by a UUIDv7 (spec 010 R1.4, R1.5): 16 bytes, big-endian, so id
    /// order is creation order. The layout's key encoder is generic, and the server's own internal stow_boxes
    /// (<c>-users-</c>, <c>-auth-</c>) keep the specs they are created with; no API path reaches them (V52).
    /// </summary>
    private static readonly FieldSpec DocumentIdSpec = new(FieldType.Guid, Path: "id");

    private static BoxInfo ToInfo(BoxDefinition box) => new(box.BoxId, box.Name, box.CreatedUtc);

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(IsClosed, this);

    /// <summary>
    /// 229 R5. Validated by the shared rules, then by this stow_box's (duplicate name, one type and one fold
    /// mode per path), declared <c>Building</c>, built over every existing document, then <c>Ready</c>. On any
    /// refusal, or cancellation, the index and its entries are removed: nothing is left behind.
    /// <para>
    /// An index is held internally as <c>{boxName}/{name}</c>; only <c>name</c> is ever shown, and only it is
    /// stored (235 R4.1), so a stow_box rename carries its indexes.
    /// </para>
    /// </summary>
    public Task<IndexInfo> DeclareIndexAsync(string boxName, IndexDeclaration declaration, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            var validated = IndexDeclarationRules.Validate(declaration);
            await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (FindIndex(box, validated.Name, ignoreCase: false) is not null)
                {
                    throw new IndexAlreadyExistsException(boxName, validated.Name);
                }

                RequireConsistentPaths(box, validated);
                var keys = new List<FieldSpec>(validated.Fields.Count);
                foreach (var field in validated.Fields)
                {
                    keys.Add(new FieldSpec(
                        SlotTypeOf(field.DeclaredType),
                        (field.Direction ?? validated.Direction) == global::Stow.Engine.SortDirection.Descending
                            ? global::Stow.Layout.Encoding.SortDirection.Descending
                            : global::Stow.Layout.Encoding.SortDirection.Ascending,
                        FoldInvariant: IndexCollation.IsFoldInvariant(field.Collation),
                        Path: field.Path,
                        IsArray: field.IsArray || field.Path.Contains("[]", StringComparison.Ordinal)));
                }

                try
                {
                    var index = await DeclareIndexCoreAsync(box, validated.Name, keys, validated.Unique, validated.Kind.ToString(), cancellationToken)
                        .ConfigureAwait(false);
                    return ToIndexInfo(box, index);
                }
                catch (CW.IndexBuildRefusedException refused)
                {
                    if (refused.InnerException is CW.UniqueConstraintViolationException)
                    {
                        // The current engine's message, with the document named (V54.5).
                        throw new UniqueConstraintViolationException(
                            $"Declaration of unique index '{validated.Name}' failed: existing documents violate uniqueness for field(s) '{string.Join(", ", validated.Fields.Select(f => f.Path))}'. First duplicate: document '{refused.DocumentId}'.");
                    }

                    // A shape refusal is the current engine's answer to the declaration itself (039 D-15): the
                    // path does not fit the documents, and the remedy names the path that does.
                    var inner = ExceptionMap.Translate(refused.InnerException!);
                    if (inner is PathCrossesArrayException or NestedArrayNotSupportedException or MultipleArrayFieldsNotSupportedException)
                    {
                        throw inner;
                    }

                    // The refusal the document itself would get on save, naming the document (V54.5, V48).
                    throw new InvalidParameterException(
                        $"Declaration of index '{validated.Name}' failed at document '{refused.DocumentId}': {inner.Message}",
                        field: (inner as ArrayNullException)?.FieldPath ?? (inner as DocumentTypeException)?.Field
                            ?? (inner as UniqueValueRequiredException)?.FieldPath,
                        remedy: $"Fix document '{refused.DocumentId}', then declare the index again.");
                }
            }
            finally
            {
                CatalogGate.Release();
            }
        });

    /// <summary>An engine stow_box's unique index (<c>-users-</c> by name).</summary>
    internal async Task DeclareInternalUniqueIndexAsync(string boxName, string name, FieldSpec field, CancellationToken cancellationToken)
    {
        await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var box = Catalog.Snapshot().Box(boxName);
            if (FindIndex(box, name, ignoreCase: false) is null)
            {
                await DeclareIndexCoreAsync(box, name, [field], unique: true, nameof(IndexKind.Equality), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            CatalogGate.Release();
        }
    }

    /// <summary>
    /// The index record, its alias and the next index id in one Strict batch (<c>Building</c>); the build; then
    /// <c>Ready</c>. On any failure the index and its entries are removed in one batch, and the failure rethrown.
    /// Under the gate.
    /// </summary>
    private async Task<IndexDefinition> DeclareIndexCoreAsync(
        BoxDefinition box,
        string name,
        IReadOnlyList<FieldSpec> keys,
        bool unique,
        string kind,
        CancellationToken cancellationToken)
    {
        var indexId = Records.NextIndexId;
        if (indexId > short.MaxValue)
        {
            throw new InvalidParameterException($"This database has used all {short.MaxValue} index ids.", field: "name");
        }

        var internalName = IndexName(box.Name, name);
        var prepared = IndexPaths.Prepare(internalName, keys, [], indexIsArray: false);
        var definition = new IndexDefinition(
            internalName,
            indexId,
            box.Name,
            prepared.Key,
            prepared.Covered,
            prepared.IsArray,
            State: global::Stow.Layout.Catalog.IndexState.Building,
            IsUnique: unique,
            Kind: kind);

        var declare = CatalogueBatch();
        CatalogStore.StageIndex(declare, Database.MetaId, box.BoxId, name, definition);
        CatalogStore.StageAlias(declare, Database.MetaId, box.BoxId, name, indexId);
        CatalogStore.StageNextIndexId(declare, Database.MetaId, indexId + 1);
        await Database.ApplyAsync(declare, cancellationToken).ConfigureAwait(false);
        await ReloadAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await Writer.BuildIndexAsync(box.Name, internalName, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await RemoveIndexAsync(box, indexId).ConfigureAwait(false);
            throw;
        }

        var ready = CatalogueBatch();
        CatalogStore.StageIndex(ready, Database.MetaId, box.BoxId, name, definition with { State = global::Stow.Layout.Catalog.IndexState.Ready });
        await Database.ApplyAsync(ready, CancellationToken.None).ConfigureAwait(false);
        await ReloadAsync(CancellationToken.None).ConfigureAwait(false);
        return Catalog.Snapshot().RequireIndex(internalName);
    }

    /// <summary>235 R3.4: the index's entries go by one range delete in the same batch as its records.</summary>
    public Task DropIndexAsync(string boxName, string indexName, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            await CatalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var index = FindIndex(box, indexName, ignoreCase: true)
                    ?? throw new IndexNotFoundException(boxName, indexName);
                await RemoveIndexAsync(box, index.IndexId).ConfigureAwait(false);
            }
            finally
            {
                CatalogGate.Release();
            }
        });

    public Task<IndexInfo> GetIndexAsync(string boxName, string indexName, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        cancellationToken.ThrowIfCancellationRequested();
        var box = RequireBox(boxName);
        var index = FindIndex(box, indexName, ignoreCase: true) ?? throw new IndexNotFoundException(boxName, indexName);
        return Task.FromResult(ToIndexInfo(box, index));
    }

    public Task<IReadOnlyList<IndexInfo>> ListIndexesAsync(string boxName, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        cancellationToken.ThrowIfCancellationRequested();
        var box = RequireBox(boxName);
        var list = new List<IndexInfo>();
        foreach (var index in IndexesOf(box))
        {
            list.Add(ToIndexInfo(box, index));
        }

        list.Sort((a, b) => a.IndexId.CompareTo(b.IndexId));
        return Task.FromResult<IReadOnlyList<IndexInfo>>(list);
    }

    internal static string IndexName(string box, string name) => box + "/" + name;

    internal static string PublicIndexName(string internalName) =>
        internalName[(internalName.IndexOf('/', StringComparison.Ordinal) + 1)..];

    /// <summary>The stow_box's own indexes, in every state.</summary>
    internal IEnumerable<IndexDefinition> IndexesOf(BoxDefinition box) => IndexesOf(box, Catalog.Snapshot());

    private static IEnumerable<IndexDefinition> IndexesOf(BoxDefinition box, CatalogSnapshot catalog)
    {
        var prefix = box.Name + "/";
        foreach (var index in catalog.IndexesOf(box.Name))
        {
            if (index.Name.StartsWith(prefix, StringComparison.Ordinal))
            {
                yield return index;
            }
        }
    }

    private IndexDefinition? FindIndex(BoxDefinition box, string name, bool ignoreCase)
    {
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var index in IndexesOf(box))
        {
            if (string.Equals(PublicIndexName(index.Name), name, comparison))
            {
                return index;
            }
        }

        return null;
    }

    /// <summary>The current engine's per-stow_box rules: one declared type and one fold mode per path.</summary>
    private void RequireConsistentPaths(BoxDefinition box, IndexDeclaration declaration)
    {
        foreach (var field in declaration.Fields)
        {
            foreach (var existing in IndexesOf(box))
            {
                foreach (var key in existing.Key)
                {
                    if (!string.Equals(key.Path, field.Path, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var existingType = DeclaredTypeOf(key.Type);
                    if (!string.Equals(existingType, field.DeclaredType, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new MixedTypesException(field.Path, existingType, field.DeclaredType);
                    }

                    var existingCollation = key.FoldInvariant ? IndexCollation.FoldInvariant : IndexCollation.Binary;
                    if (!string.Equals(existingCollation, IndexCollation.Canonical(field.Collation), StringComparison.Ordinal))
                    {
                        throw new CollationMismatchException(
                            field.Path, PublicIndexName(existing.Name), existingCollation, IndexCollation.Canonical(field.Collation));
                    }
                }
            }
        }
    }

    /// <summary>The index's entries (one range delete in its stow_box's Crystal box) and its records, in one batch.</summary>
    private async Task RemoveIndexAsync(BoxDefinition box, int indexId)
    {
        var aliases = Records.Aliases
            .Where(pair => pair.Key.Box == box.BoxId && pair.Value == indexId)
            .Select(pair => pair.Key.Name)
            .ToList();
        var write = CatalogueBatch();
        CatalogStore.StageIndexRemoval(write, Database.MetaId, box.BoxId, indexId, aliases);
        await Database.ApplyAsync(write, CancellationToken.None).ConfigureAwait(false);
        await ReloadAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static FieldType SlotTypeOf(string declaredType) => declaredType switch
    {
        IndexFieldTypes.Number => FieldType.Decimal,
        IndexFieldTypes.Boolean => FieldType.Bool,
        IndexFieldTypes.Timestamp => FieldType.DateTime,
        IndexFieldTypes.Guid => FieldType.Guid,
        _ => FieldType.String,
    };

    internal static string DeclaredTypeOf(FieldType type) => type switch
    {
        FieldType.Decimal or FieldType.Double or FieldType.Int or FieldType.Long => IndexFieldTypes.Number,
        FieldType.Bool => IndexFieldTypes.Boolean,
        FieldType.DateTime => IndexFieldTypes.Timestamp,
        FieldType.Guid => IndexFieldTypes.Guid,
        _ => IndexFieldTypes.String,
    };

    private static IndexInfo ToIndexInfo(BoxDefinition box, IndexDefinition index)
    {
        var fields = new List<IndexFieldInfo>(index.Key.Count);
        for (var i = 0; i < index.Key.Count; i++)
        {
            var key = index.Key[i];
            fields.Add(new IndexFieldInfo(
                (short)(i + 1),
                key.Path ?? "",
                DeclaredTypeOf(key.Type),
                key.FoldInvariant ? IndexCollation.FoldInvariant : IndexCollation.Binary,
                "",
                key.IsArray));
        }

        return new IndexInfo(
            box.BoxId,
            (short)index.IndexId,
            PublicIndexName(index.Name),
            Enum.TryParse<IndexKind>(index.Kind, ignoreCase: true, out var kind) ? kind : IndexKind.Equality,
            index.State switch
            {
                global::Stow.Layout.Catalog.IndexState.Building => global::Stow.Engine.IndexState.Building,
                global::Stow.Layout.Catalog.IndexState.Failed => global::Stow.Engine.IndexState.Failed,
                _ => global::Stow.Engine.IndexState.Ready,
            },
            index.Key.Count > 0 && index.Key[0].Direction == global::Stow.Layout.Encoding.SortDirection.Descending
                ? global::Stow.Engine.SortDirection.Descending
                : global::Stow.Engine.SortDirection.Ascending,
            index.IsUnique,
            fields);
    }

    /// <summary>
    /// 229 R6.5. Translated (G1), planned by <see cref="AlgebraPlanner"/> with this database's own size
    /// estimates, and executed over one Crystal snapshot, so a page is one instant (V47). Items carry revision,
    /// sequence and timestamps from the stored value. The continuation names the last item's position in the
    /// query's order (algebra.md § 3, R12.6): its id in id order, (sort key, id) under a field sort.
    /// <para>
    /// Spec 017. The page is a non-empty prefix of the first <c>take</c>: it stops before the document that would take
    /// its bodies past <paramref name="maxPageBytes"/>. The plan is asked for one row more than <c>take</c>, so a
    /// continuation is returned only when another matching document follows.
    /// </para>
    /// </summary>
    public Task<QueryResult> ExecuteQueryAsync(string boxName, Query query, int maxPageBytes, CancellationToken cancellationToken = default) =>
        ExceptionMap.GuardQuery(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            var catalog = Catalog.Snapshot();   // one catalogue for translating, planning and executing (spec 013 R6.1)
            var lookAhead = query.Take is > 0 and < int.MaxValue ? query with { Take = query.Take + 1 } : query;
            var translated = QueryTranslator.Translate(lookAhead, box.Name, ReadyIndexesOf(box, catalog));
            if (query.Take <= 0)
            {
                return new QueryResult([], null!);
            }

            var plan = Plan(translated, box, catalog);
            await using var snapshot = Database.BeginQuery();
            var store = snapshot.Read(box.BoxId);
            var stores = new QueryStores(store, store, store);
            var items = new List<DocumentItem>();
            byte[]? lastBody = null;
            TypedValue? lastId = null;
            long pageBytes = 0;
            var more = false;
            await foreach (var row in new QueryExecutor().Execute(plan, catalog, stores, cancellationToken).ConfigureAwait(false))
            {
                var key = LayoutKeys.DocumentKey(box.IdSpec, row.Id);
                var stored = await stores.Documents.GetAsync(key, cancellationToken).ConfigureAwait(false);
                if (stored is null || stored.Length == 0)
                {
                    continue;
                }

                // The row past the page: it says another document follows, and its body is not read.
                if (items.Count == query.Take)
                {
                    more = true;
                    break;
                }

                var document = await DocumentCodec.MaterializeAsync(stored, stores.LargeDocuments, key, cancellationToken).ConfigureAwait(false);
                var body = query.Select is { Count: > 0 } select ? ProjectFields(document.Body, select) : document.Body;

                // Held back for the next page. A page is never empty, so the first document is returned whatever its size.
                if (items.Count > 0 && pageBytes + body.Length > maxPageBytes)
                {
                    more = true;
                    break;
                }

                pageBytes += body.Length;
                items.Add(new DocumentItem(
                    CW.DocumentIds.Format(row.Id),
                    document.Revision,
                    document.Sequence,
                    body,
                    document.CreatedUtc,
                    document.UpdatedUtc));
                lastBody = document.Body;
                lastId = row.Id;
            }

            string continuation = null!;
            if (more && lastId is not null)
            {
                var sortKey = SortPosition.IsIdOrder(translated.Sort)
                    ? null
                    : SortPosition.KeyOf(lastBody!, translated.Sort!.Path, box, catalog);
                continuation = SortPosition.Token(translated.Sort, lastId, sortKey);
            }

            return new QueryResult(items, continuation);
        });

    /// <summary>
    /// 230: an aggregate (algebra.md § 7), planned over one index and executed under one snapshot (V47). Ill-typed and
    /// unplannable aggregates are refused naming the index that would serve them; one that would cross the request's
    /// limits is refused as too broad (V32), before the walk when the native estimate already says so, and during it
    /// otherwise. Nothing partial is returned.
    /// </summary>
    public Task<AggregateResult> AggregateAsync(string boxName, AggregateRequest request, CancellationToken cancellationToken = default) =>
        ExceptionMap.GuardQuery(async () =>
        {
            EnsureOpen();
            ArgumentNullException.ThrowIfNull(request);
            var box = RequireBox(boxName);
            var catalog = Catalog.Snapshot();
            var query = QueryTranslator.TranslateAggregate(request, box.Name, ReadyIndexesOf(box, catalog));
            var plan = AggregatePlanner.Build(query, catalog) switch
            {
                AggregatePlan planned => planned,
                AggregateRefusal refused => throw new UnindexedQueryException(refused.Field, refused.Remedy),
                _ => throw new InvalidOperationException("The aggregate planner returned neither a plan nor a refusal."),
            };

            var limits = request.Limits ?? AggregateLimits.Default;
            if (plan.Query.Op == AggregateOp.GroupBy)
            {
                var estimate = await EstimateEntriesAsync(plan, catalog, box, cancellationToken).ConfigureAwait(false);
                if (estimate > limits.MaxEntries)
                {
                    throw TooBroad(request, plan, AggregateLimitKind.Entries, limits.MaxEntries, estimate);
                }
            }

            AggregateAnswer answer;
            await using (var snapshot = Database.BeginQuery())
            {
                try
                {
                    answer = await AggregateExecutor.RunAsync(
                        plan, box.IdSpec, snapshot.Read(box.BoxId), limits.MaxGroups, limits.MaxEntries, cancellationToken).ConfigureAwait(false);
                }
                catch (AggregateLimitExceededException exceeded)
                {
                    throw TooBroad(request, plan, exceeded.Kind, exceeded.Limit, estimate: null);
                }
            }

            return request.Operation switch
            {
                AggregateOperation.GroupBy => AggregateResult.ForGroups(
                    request.Field, answer.Groups.Select(g => new AggregateGroup(Clr(g.Key), g.Count)).ToList()),
                AggregateOperation.Distinct => AggregateResult.ForDistinct(
                    request.Field, answer.Groups.Select(g => Clr(g.Key)).ToList()),
                _ => AggregateResult.ForExtreme(request.Operation, request.Field, Clr(answer.Value)),
            };
        });

    /// <summary>The native size estimate of the plan's ranges, in entries (211). A guide only: the walk counts exactly.</summary>
    private async Task<long> EstimateEntriesAsync(AggregatePlan plan, CatalogSnapshot catalog, BoxDefinition box, CancellationToken cancellationToken)
    {
        IRangeStatistics statistics = Database.Store(box.BoxId);
        var meanEntryBytes = catalog.MeanEntryWidth(plan.Index.Name) ?? 64d;
        long total = 0;
        foreach (var range in plan.Ranges)
        {
            total += (await statistics.EstimateEntriesAsync(range, meanEntryBytes, cancellationToken).ConfigureAwait(false)).Entries;
        }

        return total;
    }

    private static BroadAggregateException TooBroad(
        AggregateRequest request, AggregatePlan plan, AggregateLimitKind kind, long limit, long? estimate)
    {
        var operation = request.Operation.ToString();
        var field = request.Field;
        if (kind == AggregateLimitKind.Groups)
        {
            return new BroadAggregateException(
                operation,
                $"'{field}' has more than {limit} distinct values here. Filter the aggregate, or ask for min and max.");
        }

        var size = estimate is { } e ? $"about {e} index entries" : $"more than {limit} index entries";
        var example = plan.FieldPosition == 0 ? $"(x, {field})" : $"({string.Join(", ", plan.Index.Key.Take(plan.FieldPosition + 1).Select(k => k.Path))})";
        return new BroadAggregateException(
            operation,
            request.Where is null
                ? $"Grouping every document by '{field}' reads {size}, above the limit of {limit}. Filter with equality on a field before '{field}' in a compound index, for example {example}."
                : $"The filter leaves {size}, above the limit of {limit}. Narrow the filter.");
    }

    /// <summary>A key as StowDB reports it (230 R3.2): string, decimal, bool, UTC DateTime, Guid, or null.</summary>
    private static object? Clr(TypedValue? value) => value switch
    {
        null => null,
        TypedValue.StringValue s => s.Value,
        TypedValue.DecimalValue d => d.Value,
        TypedValue.LongValue l => (decimal)l.Value,
        TypedValue.IntValue i => (decimal)i.Value,
        TypedValue.DoubleValue d => (decimal)d.Value,
        TypedValue.BoolValue b => b.Value,
        TypedValue.DateTimeValue t => DateTime.SpecifyKind(t.Value.ToUniversalTime(), DateTimeKind.Utc),
        TypedValue.GuidValue g => g.Value,
        _ => null,
    };

    /// <summary>229 R6.6. The matching documents, counted without fetching bodies. Refusals as today's engine's.</summary>
    public Task<CountResult> CountAsync(string boxName, Query query, long bound, CancellationToken cancellationToken = default) =>
        ExceptionMap.GuardQuery(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            var catalog = Catalog.Snapshot();
            var translated = QueryTranslator.Translate(query, box.Name, ReadyIndexesOf(box, catalog), forCount: true) with
            {
                Sort = null,
                Take = 0,
                After = null,
                Select = null,
            };
            var plan = Plan(translated, box, catalog);
            await using var snapshot = Database.BeginQuery();
            var store = snapshot.Read(box.BoxId);
            var stores = new QueryStores(store, store, store);
            long count = 0;
            await foreach (var _ in new QueryExecutor().Execute(plan, catalog, stores, cancellationToken).ConfigureAwait(false))
            {
                if (count == bound)
                {
                    // Spec 011 R4.3: one more match exists; stop reading and say the count is a lower bound.
                    return new CountResult(count, Exact: false);
                }

                count++;
            }

            return new CountResult(count, Exact: true);
        });

    private const int MaxShapePaths = 1_000;

    /// <summary>
    /// Spec 011 R6: the newest <paramref name="sample"/> documents by id (UUIDv7: creation order), read by a reverse scan,
    /// and every path they hold. Nothing here is a constant.
    /// </summary>
    public Task<ShapeResult> GetShapeAsync(string boxName, int sample, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            var space = LayoutKeys.BoxRange();
            var store = Database.Store(box.BoxId);
            var paths = new Dictionary<string, (int Present, Dictionary<string, int> Types)>(StringComparer.Ordinal);
            var truncated = false;
            var read = 0;
            if (sample > 0)
            {
                await foreach (var row in store.ScanAsync(new KeyRange(space.Lower, space.Upper), forward: false, cancellationToken).ConfigureAwait(false))
                {
                    var document = await DocumentCodec.MaterializeAsync(row.Value, store, row.Key, cancellationToken).ConfigureAwait(false);
                    using var json = System.Text.Json.JsonDocument.Parse(document.Body);
                    var seen = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    Walk(json.RootElement, "", seen);
                    foreach (var (path, types) in seen)
                    {
                        if (!paths.TryGetValue(path, out var entry))
                        {
                            if (paths.Count >= MaxShapePaths)
                            {
                                truncated = true;
                                continue;
                            }

                            entry = (0, new Dictionary<string, int>(StringComparer.Ordinal));
                        }

                        foreach (var type in types)
                        {
                            entry.Types[type] = entry.Types.GetValueOrDefault(type) + 1;
                        }

                        paths[path] = (entry.Present + 1, entry.Types);
                    }

                    if (++read == sample)
                    {
                        break;
                    }
                }
            }

            var declared = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in ReadyIndexesOf(box).SelectMany(i => i.Key))
            {
                declared.TryAdd(field.Path!, DeclaredTypeOf(field.Type));
            }

            var fields = paths.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new ShapeField(p.Key, p.Value.Present, p.Value.Types, declared.GetValueOrDefault(p.Key)))
                .ToList();
            return new ShapeResult(read, truncated, fields);
        });

    /// <summary>
    /// The paths one document holds, each with the JSON types seen there: objects as dotted paths, array elements as
    /// <c>path[]</c>, fields of object elements as <c>path[].q</c>. The id is a path like any other.
    /// </summary>
    private static void Walk(System.Text.Json.JsonElement element, string path, Dictionary<string, HashSet<string>> seen)
    {
        foreach (var property in element.EnumerateObject())
        {
            Visit(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}", seen);
        }
    }

    private static void Visit(System.Text.Json.JsonElement value, string path, Dictionary<string, HashSet<string>> seen)
    {
        if (!seen.TryGetValue(path, out var types))
        {
            seen[path] = types = new HashSet<string>(StringComparer.Ordinal);
        }

        types.Add(value.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => "string",
            System.Text.Json.JsonValueKind.Number => "number",
            System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => "boolean",
            System.Text.Json.JsonValueKind.Null => "null",
            System.Text.Json.JsonValueKind.Object => "object",
            _ => "array",
        });

        if (value.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            Walk(value, path, seen);
        }
        else if (value.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var element in value.EnumerateArray())
            {
                Visit(element, path + "[]", seen);
            }
        }
    }

    private static ExplainKeyRange? KeyRangeOf(Stow.Algebra.Predicate? where, string field)
    {
        object? gt = null, gte = null, lt = null, lte = null;
        List<object>? eq = null;
        void Visit(Stow.Algebra.Predicate p)
        {
            switch (p)
            {
                case Stow.Algebra.Composition { Kind: Stow.Algebra.CompositionKind.All } all:
                    foreach (var operand in all.Operands) Visit(operand);
                    break;
                case Stow.Algebra.Compare c when c.Path == field:
                    var v = WireValue(c.Value);
                    switch (c.Op)
                    {
                        case Stow.Algebra.CompareOp.Eq: (eq ??= []).Add(v); break;
                        case Stow.Algebra.CompareOp.Gt: gt = v; break;
                        case Stow.Algebra.CompareOp.Gte: gte = v; break;
                        case Stow.Algebra.CompareOp.Lt: lt = v; break;
                        case Stow.Algebra.CompareOp.Lte: lte = v; break;
                    }
                    break;
                case Stow.Algebra.InList list when list.Path == field:
                    (eq ??= []).AddRange(list.Values.Select(WireValue));
                    break;
            }
        }

        if (where is not null) Visit(where);
        return gt is null && gte is null && lt is null && lte is null && eq is null ? null : new ExplainKeyRange(field, gt, gte, lt, lte, eq);
    }

    /// <summary>An algebra value in the protocol's form: numbers as numbers, instants with Z, Guids as 32 hex.</summary>
    private static object WireValue(Stow.Algebra.AlgebraValue value) => value switch
    {
        Stow.Algebra.AlgebraValue.String s => s.Value,
        Stow.Algebra.AlgebraValue.Decimal m => m.Value,
        Stow.Algebra.AlgebraValue.Double d => d.Value,
        Stow.Algebra.AlgebraValue.Long l => l.Value,
        Stow.Algebra.AlgebraValue.Int i => i.Value,
        Stow.Algebra.AlgebraValue.Bool b => b.Value,
        Stow.Algebra.AlgebraValue.Guid g => g.Value.ToString("N"),
        Stow.Algebra.AlgebraValue.DateTime t => t.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary>229 R6.6: the plan the query would run, refused exactly as the query would be.</summary>
    public Task<QueryExplainResult> ExplainAsync(string boxName, Query query, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(() =>
        {
            EnsureOpen();
            cancellationToken.ThrowIfCancellationRequested();
            var box = RequireBox(boxName);
            var catalog = Catalog.Snapshot();
            var ready = ReadyIndexesOf(box, catalog);
            var translated = QueryTranslator.Translate(query, box.Name, ready);
            var plan = Plan(translated, box, catalog);
            var core = PlanText.Core(plan.Root);
            var index = core switch
            {
                SigmaNode n => PublicIndexName(n.Alias),
                InNode n => PublicIndexName(n.Alias),
                SemiJoinNode n => PublicIndexName(n.Alias),
                AntiJoinNode n => PublicIndexName(n.Alias),
                ExistsRangeNode n => PublicIndexName(n.Alias),
                // A whole-box scan walks the primary key in id order, as a point lookup reads it: both are the id.
                IdNode or BoxNode => "id",
                _ => "multiple",
            };
            var covered = plan.Root is ProjectNode { Covered: true };

            // Spec 011 R5.3: a scan over one index states the bounds on its leading field, as the query gave them.
            var alias = core switch { SigmaNode n => n.Alias, InNode n => n.Alias, _ => null };
            var leading = alias is null ? null : ready.FirstOrDefault(i => i.Name == alias)?.Key.FirstOrDefault()?.Path;
            var keyRange = leading is null ? null : KeyRangeOf(translated.Where, leading);
            return Task.FromResult(new QueryExplainResult(index, core.Shape, covered, PlanText.Explain(plan.Root), keyRange));
        });

    /// <summary>
    /// 229 R6.7 (V7): what this stow_box can answer. The id, and the leading field of each ready index, with
    /// operators by today's rules: arrays contains and exists; scalars eq and exists, plus gt, gte, lt, lte and
    /// prefix on a range index. Engine stow_boxes are never described (S5). The catalogue version is the database's.
    /// </summary>
    public Task<QueryableDescriptor> GetQueryableAsync(string boxName, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        cancellationToken.ThrowIfCancellationRequested();
        var box = RequireBox(boxName);
        var info = ToInfo(box);
        var fields = new Dictionary<string, QueryableFieldDescriptor>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = new QueryableFieldDescriptor("id", "Guid", false, ["eq", "in"]),
        };
        var indexes = new List<QueryableIndexDescriptor>();
        foreach (var index in ReadyIndexesOf(box))
        {
            var lead = index.Key[0];
            var ops = lead.IsArray ? new List<string> { "contains", "exists" } : new List<string> { "eq", "exists" };
            if (!lead.IsArray && string.Equals(index.Kind, nameof(IndexKind.Range), StringComparison.OrdinalIgnoreCase))
            {
                ops.AddRange(["gt", "gte", "lt", "lte", "prefix"]);
            }

            // 230 R2.8: the aggregates this index serves, by the rule AggregatePlanner plans by.
            var prefixes = AggregateSurface.Prefixes(index.Key.Select(k => (k.Path!, k.IsArray)).ToList());
            var leadAggregates = prefixes.Any(p => p.EqualityOn.Count == 0)
                || (fields.TryGetValue(lead.Path!, out var known) && known.SupportedAggregates is { Count: > 0 });
            fields[lead.Path!] = new QueryableFieldDescriptor(
                lead.Path!,
                DeclaredTypeOf(lead.Type),
                lead.IsArray,
                ops,
                lead.FoldInvariant,
                lead.FoldInvariant ? IndexCollation.FoldInvariant : IndexCollation.Binary,
                leadAggregates ? AggregateSurface.Operations : []);
            var publicInfo = ToIndexInfo(box, index);
            indexes.Add(new QueryableIndexDescriptor(
                publicInfo.Name,
                publicInfo.Kind.ToString().ToLowerInvariant(),
                publicInfo.Direction,
                publicInfo.Unique,
                index.Key.Select(k => k.Path!).ToList(),
                index.Key.Any(k => k.FoldInvariant),
                prefixes));
        }

        return Task.FromResult(new QueryableDescriptor(Name, box.Name, fields.Values.ToList(), indexes, Catalog.Version));
    }

    /// <summary>The stow_box's ready indexes: the relations a query may name (algebra.md § 1).</summary>
    private List<IndexDefinition> ReadyIndexesOf(BoxDefinition box, CatalogSnapshot? catalog = null) =>
        IndexesOf(box, catalog ?? Catalog.Snapshot()).Where(i => i.State == global::Stow.Layout.Catalog.IndexState.Ready).ToList();

    /// <summary>
    /// Plans with this database's own size estimates. Anything the translator let through and the planner
    /// still cannot plan is refused as an index requirement, with the planner's reason as the remedy:
    /// refused by name, never answered differently (algebra § 5).
    /// </summary>
    private PlannedQuery Plan(global::Stow.Algebra.AlgebraQuery query, BoxDefinition box, CatalogSnapshot catalog)
    {
        var outcome = AlgebraPlanner.Build(query, catalog, Database.Store(box.BoxId));
        return outcome switch
        {
            PlannedQuery planned => planned,
            RefusedQuery refused => throw new UnindexedQueryException(FirstPath(query.Where) ?? "query", refused.Message),
            _ => throw new InvalidOperationException("The planner returned neither a plan nor a refusal."),
        };
    }

    private static string? FirstPath(global::Stow.Algebra.Predicate? predicate) => predicate switch
    {
        global::Stow.Algebra.Compare c => c.Path,
        global::Stow.Algebra.InList l => l.Path,
        global::Stow.Algebra.PrefixMatch p => p.Path,
        global::Stow.Algebra.Exists e => e.Path,
        global::Stow.Algebra.ArrayContains a => a.Path,
        global::Stow.Algebra.Composition { Operands.Count: > 0 } c => FirstPath(c.Operands[0]),
        _ => null,
    };

    /// <summary>Today's projection, unchanged: the named top-level properties, matched case-insensitively.</summary>
    private static byte[] ProjectFields(byte[] sourceJson, IReadOnlyList<string> fields)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(sourceJson);
            using var stream = new System.IO.MemoryStream();
            using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var name in fields)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            writer.WritePropertyName(property.Name);
                            property.Value.WriteTo(writer);
                            break;
                        }
                    }
                }

                writer.WriteEndObject();
            }

            return stream.ToArray();
        }
        catch (System.Text.Json.JsonException)
        {
            return sourceJson;
        }
    }

    /// <summary>The largest payload a document may have, as StowDB has always capped it (16 MB).</summary>
    public const int MaxDocumentPayloadBytes = 16 * 1024 * 1024;

    /// <summary>229 R3.1. The document, or <c>null</c> when it does not exist, as the current engine returns.</summary>
    public Task<StoredDocument> GetDocumentAsync(string boxName, string id, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            var key = LayoutKeys.DocumentKey(box.IdSpec, CW.DocumentIds.Parse(id, box));
            var store = Database.Store(box.BoxId);
            var stored = await store.GetAsync(key, cancellationToken).ConfigureAwait(false);
            if (stored is null || stored.Length == 0)
            {
                return null!;
            }

            var document = await DocumentCodec.MaterializeAsync(stored, store, key, cancellationToken)
                .ConfigureAwait(false);
            return ToStored(LayoutKeys.ReadDocumentKey(key, box.IdSpec), document);
        });

    /// <summary>229 R3.1, R3.4. Through 218's write path, after the payload cap.</summary>
    public Task<SaveDocumentResult> SaveDocumentAsync(string boxName, SaveDocumentRequest request, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            EnsureOpen();
            var box = RequireBox(boxName);
            var size = System.Text.Encoding.UTF8.GetByteCount(request.Body ?? "");
            if (size > MaxDocumentPayloadBytes)
            {
                throw new DocumentTooLargeException(size, MaxDocumentPayloadBytes);
            }

            var saved = await Writer.SaveAsync(
                box.Name,
                new CW.SaveDocumentRequest(request.Id, request.Body ?? "", request.IfMatchRev, request.MustNotExist),
                cancellationToken).ConfigureAwait(false);
            return new SaveDocumentResult(saved.Id, saved.Rev, saved.Seq, saved.Created);
        });

    public Task<bool> DeleteDocumentAsync(string boxName, string id, string ifMatchRev = null!, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            return await Writer.DeleteAsync(box.Name, id, ifMatchRev, cancellationToken).ConfigureAwait(false);
        });

    /// <summary>
    /// 229 R3.6, the current engine's semantics: duplicate write ids refused; gets first, against the state
    /// before the batch; then saves; then inserts; then deletes; one result per operation in request order. Operations run
    /// one after another (playbook § 6, rule 6).
    /// </summary>
    public Task<StorageBatchResult> ExecuteBatchAsync(string boxName, StorageBatchRequest request, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            EnsureOpen();
            RequireBox(boxName);
            RefuseDuplicateWrites(request.Operations);
            var results = new StorageBatchOperationResult[request.Operations.Count];
            for (var i = 0; i < request.Operations.Count; i++)
            {
                var op = request.Operations[i];
                if (!string.Equals(op.Kind, "get", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var document = await GetDocumentAsync(boxName, op.Id, cancellationToken).ConfigureAwait(false);
                    results[i] = document != null
                        ? new StorageBatchOperationResult("get", op.Id, true, Rev: document.Rev, Seq: document.Seq, Body: document.Body)
                        : new StorageBatchOperationResult("get", op.Id, false, ErrorCode: "not_found", ErrorMessage: "Document not found.");
                }
                catch (Exception exception)
                {
                    results[i] = new StorageBatchOperationResult(op.Kind, op.Id, false, ErrorMessage: exception.Message, Failure: exception);
                }
            }

            foreach (var kind in new[] { "save", "insert", "delete" })
            {
                for (var i = 0; i < request.Operations.Count; i++)
                {
                    var op = request.Operations[i];
                    if (!string.Equals(op.Kind, kind, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        if (kind is "save" or "insert")
                        {
                            // An insert never overwrites: a document that exists is refused (spec 009 R3.4).
                            var saved = await SaveDocumentAsync(
                                boxName, new SaveDocumentRequest(op.Id, op.Body, op.IfMatchRev, MustNotExist: kind == "insert"), cancellationToken).ConfigureAwait(false);
                            results[i] = new StorageBatchOperationResult(kind, op.Id, true, Rev: saved.Rev, Seq: saved.Seq, Created: saved.Created);
                        }
                        else
                        {
                            var deleted = await DeleteDocumentAsync(boxName, op.Id, op.IfMatchRev, cancellationToken).ConfigureAwait(false);
                            results[i] = deleted
                                ? new StorageBatchOperationResult("delete", op.Id, true)
                                : new StorageBatchOperationResult("delete", op.Id, false, ErrorCode: "not_found", ErrorMessage: $"Document '{op.Id}' does not exist in '{boxName}'.");
                        }
                    }
                    catch (Exception exception)
                    {
                        // The server maps the failure to the protocol's error, as for a single request (spec 009 R6.2).
                        results[i] = new StorageBatchOperationResult(op.Kind, op.Id, false, ErrorMessage: exception.Message, Failure: exception);
                    }
                }
            }

            var list = new List<StorageBatchOperationResult>(results.Length);
            foreach (var result in results)
            {
                if (result is not null)
                {
                    list.Add(result);
                }
            }

            return new StorageBatchResult(list);
        });

    /// <summary>
    /// 229 R3.5. Id order, strictly after <paramref name="afterId"/>. Engine stow_boxes are never scanned (S5).
    /// Spec 017: bodies are returned as stored bytes; the page stops at <paramref name="take"/> documents or before
    /// the document that would take it past <paramref name="maxPageBytes"/>, and is never empty when a document
    /// follows. The continuation is the last returned id, present only when another document follows.
    /// </summary>
    public Task<QueryResult> ScanDocumentsAsync(string boxName, int take, int maxPageBytes, string afterId = null!, CancellationToken cancellationToken = default) =>
        ExceptionMap.Guard(async () =>
        {
            EnsureOpen();
            var box = RequireBox(boxName);
            var list = new List<DocumentItem>();
            if (take <= 0)
            {
                return new QueryResult(list, null!);
            }

            var space = LayoutKeys.BoxRange();
            var lower = space.Lower;
            if (!string.IsNullOrEmpty(afterId))
            {
                // A key followed by 0x00 is the first key after it: no other id's key extends this one.
                var after = LayoutKeys.DocumentKey(box.IdSpec, CW.DocumentIds.Parse(afterId, box));
                lower = new byte[after.Length + 1];
                after.CopyTo(lower, 0);
            }

            var store = Database.Store(box.BoxId);
            long pageBytes = 0;
            var more = false;
            await foreach (var row in store
                               .ScanAsync(new KeyRange(lower, space.Upper), forward: true, cancellationToken)
                               .ConfigureAwait(false))
            {
                // The row past the page: it says another document follows, and its body is not read.
                if (list.Count == take)
                {
                    more = true;
                    break;
                }

                var document = await DocumentCodec.MaterializeAsync(row.Value, store, row.Key, cancellationToken).ConfigureAwait(false);

                // Held back for the next page. A page is never empty, so the first document is returned whatever its size.
                if (list.Count > 0 && pageBytes + document.Body.Length > maxPageBytes)
                {
                    more = true;
                    break;
                }

                pageBytes += document.Body.Length;
                list.Add(new DocumentItem(
                    CW.DocumentIds.Format(LayoutKeys.ReadDocumentKey(row.Key, box.IdSpec)),
                    document.Revision,
                    document.Sequence,
                    document.Body,
                    document.CreatedUtc,
                    document.UpdatedUtc));
            }

            return new QueryResult(list, more ? list[^1].Id : null!);
        });

    private static StoredDocument ToStored(TypedValue id, DocumentCodec.StoredDocument document) => new(
        CW.DocumentIds.Format(id),
        document.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        document.Sequence,
        System.Text.Encoding.UTF8.GetString(document.Body));

    private static void RefuseDuplicateWrites(IReadOnlyList<StorageBatchOperation> operations)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var op in operations)
        {
            if (string.Equals(op.Kind, "get", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!seen.Add(op.Id))
            {
                throw new DuplicateBatchOperationException(op.Id);
            }
        }
    }

    public void Dispose()
    {
        // The one named exception to "never fake async" (the playbook (§ 6) rule 1): Dispose bridges to DisposeAsync.
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// As the current engine does: disposing a database detaches it from the engine and closes it, so the
    /// next open builds a new view rather than returning a closed one.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _engine.DetachAsync(this).ConfigureAwait(false);
        await CloseAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Marks this view closed. The Crystal database stays open: the store owns its open databases (235 § 2), and a
    /// later open of this name builds a new view over the same handle.
    /// </summary>
    internal ValueTask CloseAsync()
    {
        Interlocked.Exchange(ref _closed, 1);
        return ValueTask.CompletedTask;
    }
}

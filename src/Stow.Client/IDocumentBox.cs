using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client.Admin;

namespace Stow.Client;

/// <summary>
/// A strongly-typed handle to a specific stow_box (D31, D40, R1.4).
/// Provides document operations, batching, querying, and index administration.
/// </summary>
/// <typeparam name="T">The document type.</typeparam>
public interface IDocumentBox<T>
{
    string BoxName { get; }
    string DatabaseName { get; }

    Task<StowResult<T>> GetAsync(StowId id, CancellationToken ct = default);
    Task<StowResult<byte[]>> GetRawAsync(StowId id, CancellationToken ct = default);
    Task<StowResult<WriteReceipt>> InsertAsync(T document, CancellationToken ct = default);
    Task<StowResult<WriteReceipt>> SaveAsync(T document, long? expectedRevision = null, CancellationToken ct = default);

    /// <summary>Saves <paramref name="document"/> under <paramref name="id"/>: the way to save a type with no id property (spec 010 R2.5).</summary>
    Task<StowResult<WriteReceipt>> SaveAsync(StowId id, T document, long? expectedRevision = null, CancellationToken ct = default);
    Task<StowResult<WriteReceipt>> UpdateAsync(T document, long? expectedRevision = null, CancellationToken ct = default);
    Task<StowResult<WriteReceipt>> DeleteAsync(StowId id, long? expectedRevision = null, CancellationToken ct = default);
    Task<StowResult<WriteReceipt>> PatchAsync(StowId id, Action<IPatchBuilder<T>> patch, long? expectedRevision = null, CancellationToken ct = default);

    Task<IReadOnlyList<StowResult<T>>> GetManyAsync(IEnumerable<StowId> ids, CancellationToken ct = default);
    Task<IReadOnlyList<DocumentResult<T>>> SaveManyAsync(IEnumerable<T> documents, CancellationToken ct = default);
    Task<IReadOnlyList<DocumentResult<T>>> InsertManyAsync(IEnumerable<T> documents, CancellationToken ct = default);
    Task<IReadOnlyList<DocumentResult>> DeleteManyAsync(IEnumerable<StowId> ids, CancellationToken ct = default);

    IStowQuery<T> Query();

    // Box-Scoped Administrative Lifecycle (D40)
    Task<StowResult<IReadOnlyList<IndexInfo>>> ListIndexesAsync(CancellationToken ct = default);
    Task<StowResult<IndexInfo>> CreateIndexAsync(IndexDefinition definition, CancellationToken ct = default);
    Task<StowResult<bool>> DropIndexAsync(string indexName, CancellationToken ct = default);

    /// <summary>What this stow_box can answer, as <c>_queryable</c> publishes it (V7, spec 009 R7.2).</summary>
    Task<StowResult<QueryableInfo>> GetQueryableAsync(CancellationToken ct = default);

    /// <summary>The paths, types and presence observed in the newest documents (spec 011 R6).</summary>
    Task<StowResult<ShapeInfo>> GetShapeAsync(CancellationToken ct = default);
    Task<StowCount> CountAsync(CancellationToken ct = default);
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Engine;

/// <summary>One self-contained Stow database file.</summary>
public interface IStowDatabase : IAsyncDisposable, IDisposable
{
    string Name { get; }

    Task<BoxInfo> CreateBoxAsync(string name, CancellationToken cancellationToken = default);

    Task DropBoxAsync(string name, CancellationToken cancellationToken = default);

    Task RenameBoxAsync(string from, string to, CancellationToken cancellationToken = default);

    Task<BoxInfo> GetBoxAsync(string name, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BoxInfo>> ListBoxesAsync(CancellationToken cancellationToken = default);

    Task<IndexInfo> DeclareIndexAsync(
        string box,
        IndexDeclaration declaration,
        CancellationToken cancellationToken = default);

    Task DropIndexAsync(
        string box,
        string indexName,
        CancellationToken cancellationToken = default);

    Task<IndexInfo> GetIndexAsync(
        string box,
        string indexName,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IndexInfo>> ListIndexesAsync(
        string box,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of a query (spec 017). The page holds at most <c>query.Take</c> documents and stops before the document
    /// that would take the bytes of its bodies past <paramref name="maxPageBytes"/>; it always holds at least one
    /// matching document. <see cref="QueryResult.ContinuationToken"/> is present exactly when another matching
    /// document follows, and is the position of the last document returned.
    /// </summary>
    Task<QueryResult> ExecuteQueryAsync(
        string box,
        Query query,
        int maxPageBytes,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Spec 011 R4 (V25): the matching documents, counted up to <paramref name="bound"/>. A count that reaches the bound
    /// stops reading and is not exact.
    /// </summary>
    Task<CountResult> CountAsync(
        string box,
        Query query,
        long bound,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// An aggregate (algebra.md § 7, spec 230): exact, or refused by name: ill-typed or without a plan as
    /// <see cref="UnindexedQueryException"/>, too broad for <see cref="AggregateRequest.Limits"/> as
    /// <see cref="BroadAggregateException"/>. Never approximate or partial.
    /// </summary>
    Task<AggregateResult> AggregateAsync(
        string box,
        AggregateRequest request,
        CancellationToken cancellationToken = default);

    Task<QueryExplainResult> ExplainAsync(
        string box,
        Query query,
        CancellationToken cancellationToken = default);

    /// <summary>Spec 011 R6 (V10): the observed shape of the newest <paramref name="sample"/> documents.</summary>
    Task<ShapeResult> GetShapeAsync(
        string box,
        int sample,
        CancellationToken cancellationToken = default);

    Task<QueryableDescriptor> GetQueryableAsync(
        string box,
        CancellationToken cancellationToken = default);

    Task<StoredDocument> GetDocumentAsync(
        string box,
        string id,
        CancellationToken cancellationToken = default);

    Task<SaveDocumentResult> SaveDocumentAsync(
        string box,
        SaveDocumentRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteDocumentAsync(
        string box,
        string id,
        string ifMatchRev = null,
        CancellationToken cancellationToken = default);

    Task<StorageBatchResult> ExecuteBatchAsync(
        string box,
        StorageBatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of a stow_box in id order, strictly after <paramref name="afterId"/> (spec 017). Bounded by
    /// <paramref name="take"/> and <paramref name="maxPageBytes"/> as <see cref="ExecuteQueryAsync"/> is; the
    /// continuation is the last returned document's id, present exactly when another document follows.
    /// </summary>
    Task<QueryResult> ScanDocumentsAsync(
        string box,
        int take,
        int maxPageBytes,
        string afterId = null,
        CancellationToken cancellationToken = default);
}

using System;
using System.Collections.Generic;

namespace Stow.Engine;

public sealed record SaveDocumentRequest(
    string Id,
    string Body,
    string IfMatchRev = null,
    bool MustNotExist = false);

public sealed record SaveDocumentResult(
    string Id,
    string Rev,
    long Seq,
    bool Created);

public sealed record StoredDocument(
    string Id,
    string Rev,
    long Seq,
    string Body);

public sealed record StorageBatchRequest(
    IReadOnlyList<StorageBatchOperation> Operations);

public sealed record StorageBatchOperation(
    string Kind,
    string Id,
    string Body = null,
    string IfMatchRev = null);

public sealed record StorageBatchResult(
    IReadOnlyList<StorageBatchOperationResult> Results);

public sealed record StorageBatchOperationResult(
    string Kind,
    string Id,
    bool Success,
    string Rev = null,
    long? Seq = null,
    string Body = null,
    string ErrorCode = null,
    string ErrorMessage = null,
    bool Created = false,
    Exception Failure = null);

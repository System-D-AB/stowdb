namespace Stow.Client;

/// <summary>
/// The outcome of a write, as the server reported it (spec 009 R6.1): <c>created</c> is <see cref="Inserted"/>,
/// <c>updated</c> is <see cref="Updated"/>.
/// </summary>
public enum WriteOutcome : byte
{
    Inserted = 0,
    Updated = 1,
    Deleted = 2,
}

/// <summary>
/// Per-document result of a batch delete: a receipt on success, or the server's error (spec 009 R6.2). Never a success
/// the server did not report.
/// </summary>
public readonly struct DocumentResult
{
    private DocumentResult(StowId id, WriteReceipt? receipt, StowErrorDetails? error)
    {
        Id = id;
        Receipt = receipt;
        Error = error;
    }

    public static DocumentResult Success(StowId id, WriteReceipt receipt) => new(id, receipt, null);

    public static DocumentResult Failure(StowId id, StowErrorDetails error) => new(id, null, error);

    public StowId Id { get; }

    public WriteReceipt? Receipt { get; }

    public StowErrorDetails? Error { get; }

    public bool IsSuccess => Receipt.HasValue;
}


namespace Stow.Client;

/// <summary>
/// Per-document result of a batch save or insert, in request order: a receipt on success, or the server's error
/// (spec 009 R6.2).
/// </summary>
/// <typeparam name="T">The document type.</typeparam>
public readonly struct DocumentResult<T>
{
    public StowId Id { get; }
    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public WriteReceipt? Receipt { get; }
    public T? Document { get; }
    public StowErrorDetails? Error { get; }

    private DocumentResult(StowId id, bool isSuccess, WriteReceipt? receipt, T? document, StowErrorDetails? error)
    {
        Id = id;
        IsSuccess = isSuccess;
        Receipt = receipt;
        Document = document;
        Error = error;
    }

    public static DocumentResult<T> Success(StowId id, WriteReceipt receipt, T? document = default) =>
        new(id, true, receipt, document, null);

    public static DocumentResult<T> Failure(StowId id, StowErrorDetails error) =>
        new(id, false, null, default, error);
}

namespace Stow.Layout.Writes;

/// <summary>
/// The engine save contract. Same shape as StowDB's <c>SaveDocumentRequest</c>.
/// Crystal does not reference that type.
/// </summary>
public sealed record SaveDocumentRequest(string Id, string Body, string? IfMatchRev = null, bool MustNotExist = false);

/// <summary>Revision and seq are the invariant-culture integer and the generator value.</summary>
public sealed record SaveDocumentResult(string Id, string Rev, long Seq, bool Created);

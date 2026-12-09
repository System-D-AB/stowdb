namespace Stow.Http.Conformance.Corpus;

/// <summary>
/// A declared corpus document for HTTP conformance testing (R4.2).
/// Key is a human-readable identifier (e.g. "order.gift.null") used in expectations and test diagnostics.
/// Json is the raw document body JSON.
/// </summary>
public sealed record CorpusDocument(string Key, string Json);

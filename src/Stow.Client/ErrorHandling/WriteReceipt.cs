namespace Stow.Client;

/// <summary>
/// Receipt for a successful write: the document's id, its new revision (the ETag, V37), and the outcome the server
/// reported. There is no sequence on the wire (V37), so none is here (spec 009 R9.1).
/// </summary>
public readonly struct WriteReceipt
{
    public StowId Id { get; }
    public long Revision { get; }
    public WriteOutcome Outcome { get; }

    public string ETag => $"\"{Revision}\"";

    public WriteReceipt(StowId id, long revision, WriteOutcome outcome)
    {
        Id = id;
        Revision = revision;
        Outcome = outcome;
    }
}

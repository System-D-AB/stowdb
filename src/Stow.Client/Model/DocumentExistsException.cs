using System;

namespace Stow.Client;

/// <summary>
/// Raised when Insert is called but the document already exists,
/// or Update/Delete is called but the document does not exist.
/// </summary>
public class DocumentExistsException : StowClientException
{
    public StowId DocumentId { get; }

    public DocumentExistsException(StowId id, bool alreadyExists)
        : base(alreadyExists
            ? $"Document '{id}' already exists (Insert requires absence)."
            : $"Document '{id}' does not exist (Update/Delete requires presence).")
    {
        DocumentId = id;
        AlreadyExists = alreadyExists;
    }

    public bool AlreadyExists { get; }
}

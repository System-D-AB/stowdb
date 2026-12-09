using System;

namespace Stow.Engine;

/// <summary>
/// Base class for all typed Stow refusals.
/// Every refusal carries the data needed to act — design § 6.
/// </summary>
public abstract class StowException : Exception
{
    protected StowException(string message) : base(message) { }
    protected StowException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Raised when a request contains invalid parameters or incompatible options.
/// </summary>
public class InvalidParameterException : StowException
{
    public string? Field { get; }
    public string? Remedy { get; }

    public InvalidParameterException(string message, string? field = null, string? remedy = null)
        : base(message)
    {
        Field = field;
        Remedy = remedy;
    }
}

/// <summary>
/// Raised when an expected sequence (CAS) does not match the stored sequence.
/// </summary>
public class ConcurrencyException : StowException
{
    public StowId? DocumentId { get; }
    public long? ExpectedSequence { get; }
    public long? ActualSequence { get; }

    public ConcurrencyException(string message) : base(message) { }

    /// <summary>Spec 037 R3.8 — carries the provider exception for logs without putting its
    /// text on the wire.</summary>
    public ConcurrencyException(string message, Exception innerException) : base(message, innerException) { }

    public ConcurrencyException(StowId id, long expectedSequence, long actualSequence)
        : base($"Document '{id}': expected sequence {expectedSequence} but found {actualSequence}.")
    {
        DocumentId = id;
        ExpectedSequence = expectedSequence;
        ActualSequence = actualSequence;
    }
}


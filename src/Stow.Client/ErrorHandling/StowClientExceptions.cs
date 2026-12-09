using System;
using System.Net.Http;

namespace Stow.Client;

/// <summary>
/// Base exception for all Stow client infrastructure and transport failures.
/// </summary>
public class StowClientException : Exception
{
    public StowClientException(string message) : base(message) { }
    public StowClientException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Thrown when explicitly requesting a value from a failed <see cref="StowResult{T}"/> via <c>ValueOrThrow()</c>.
/// </summary>
public sealed class StowDomainException : StowClientException
{
    public StowErrorDetails Error { get; }

    public StowDomainException(StowErrorDetails error)
        : base($"StowDB operation failed [{error.Code}]: {error.Message}")
    {
        Error = error;
    }
}

/// <summary>
/// Spec 009 R1.3: the server answered with a 5xx. <see cref="Error"/> holds what it sent, so <c>storage_failed</c>,
/// <c>not_ready</c> and <c>write_queue_full</c> can be told apart.
/// </summary>
public sealed class StowServerException : StowClientException
{
    public StowErrorDetails Error { get; }

    public StowServerException(StowErrorDetails error)
        : base($"StowDB server error (HTTP {error.StatusCode}) [{error.Code}]: {error.Message}")
    {
        Error = error;
    }
}

/// <summary>
/// Spec 009 R2.2: a write was sent and its connection broke, or it timed out, before an answer came. It may or may not
/// have been applied. The client never sends it again on its own (V65 addendum): check the document by id and revision,
/// then send it again if it is not there. The idempotency key lets the same server recognise a resend while it is up
/// (V6).
/// </summary>
public sealed class StowOutcomeUnknownException : StowClientException
{
    public HttpMethod Method { get; }
    public string Path { get; }
    public string IdempotencyKey { get; }

    public StowOutcomeUnknownException(HttpMethod method, string path, string idempotencyKey, Exception innerException)
        : base($"{method} {path} was sent but no answer came ({innerException.Message}). It may or may not have been applied; "
               + $"check by id and revision before sending it again (Idempotency-Key {idempotencyKey}).", innerException)
    {
        Method = method;
        Path = path;
        IdempotencyKey = idempotencyKey;
    }

    /// <summary>Spec 003 R9.3: the node the write was sent to.</summary>
    public string? Node { get; init; }

    /// <summary>Spec 003 R9.3: the primary to use now, when a walk found one.</summary>
    public string? Primary { get; init; }

    /// <summary>Spec 003 R9.3: the highest epoch the client has seen.</summary>
    public long Epoch { get; init; }
}

/// <summary>
/// Spec 003 R9.3: a write the cluster refused before it ran: the node was not the primary (<c>not_primary</c>), or the
/// walk found no primary by the request's deadline. It was not applied, and is safe to send again. The client never
/// sends it again on its own (V65 addendum); its next call goes to <see cref="Primary"/>, when one is known.
/// </summary>
public sealed class StowNotAppliedException : StowClientException
{
    public StowNotAppliedException(string message, string? node, string? primary, long epoch, Exception? innerException = null)
        : base(message, innerException!)
    {
        Node = node;
        Primary = primary;
        Epoch = epoch;
    }

    /// <summary>The node that refused, or the last one asked.</summary>
    public string? Node { get; }

    /// <summary>The primary to use now, when known.</summary>
    public string? Primary { get; }

    public long Epoch { get; }
}

/// <summary>Spec 004 R9a.2: a read-only client was asked to write. Nothing was sent.</summary>
public sealed class StowReadOnlyClientException : StowClientException
{
    public StowReadOnlyClientException(HttpMethod method, string path)
        : base($"{method} {path} writes, and this client is read-only (ReadOnly=true): nothing was sent. Write through a client of the primary.")
    {
        Method = method;
        Path = path;
    }

    public HttpMethod Method { get; }

    public string Path { get; }
}

/// <summary>Spec 003 R10.5: the client's primary changed.</summary>
public sealed class StowPrimaryChangedEventArgs(string? previous, string current, long epoch) : EventArgs
{
    public string? Previous { get; } = previous;

    public string Current { get; } = current;

    public long Epoch { get; } = epoch;
}

/// <summary>
/// Thrown when failing to connect to the StowDB server (e.g. network down, host unreachable, TLS error).
/// </summary>
public sealed class StowConnectionException : StowClientException
{
    public StowConnectionException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Thrown when a request to StowDB times out.
/// </summary>
public sealed class StowTimeoutException : StowClientException
{
    public StowTimeoutException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Thrown when the server returns an unexpected or unparseable protocol payload.
/// </summary>
public sealed class StowProtocolException : StowClientException
{
    public StowProtocolException(string message) : base(message) { }
    public StowProtocolException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Spec 231: <c>401</c>, no usable credential.</summary>
public sealed class StowUnauthenticatedException : StowClientException
{
    public StowErrorDetails Error { get; }

    public StowUnauthenticatedException(StowErrorDetails error)
        : base($"Authentication failed [{error?.Code}]: {error?.Message}")
    {
        Error = error;
    }
}

/// <summary>
/// Spec 231: <c>403</c>, the credential holds a lower role on the database than the request needs. A database the
/// credential holds no grant on is not this: it is <c>404 not_found</c>, as if it did not exist.
/// </summary>
public sealed class StowForbiddenException : StowClientException
{
    public StowErrorDetails Error { get; }

    public StowForbiddenException(StowErrorDetails error)
        : base($"Authorization failed [{error?.Code}]: {error?.Message}")
    {
        Error = error;
    }
}

/// <summary>
/// A document type cannot be mapped (spec 010): two id properties, an id that is neither a Guid nor a string, a
/// <see cref="StowFieldAttribute"/> on the id, or another field that would be stored as <c>id</c>. Also raised for a
/// supplied id that is not a UUIDv7. Raised before anything is sent.
/// </summary>
public sealed class StowMappingException : StowClientException
{
    public StowMappingException(string message) : base(message) { }
}

/// <summary>
/// A value breaks one of the fixed wire rules (spec 010 R4.5), for example a <see cref="DateTime"/> of kind
/// Unspecified, or NaN. Raised before anything is sent; the message names the path and the rule.
/// </summary>
public sealed class StowSerializationException : StowClientException
{
    public StowSerializationException(string message, Exception innerException) : base(message, innerException) { }
}

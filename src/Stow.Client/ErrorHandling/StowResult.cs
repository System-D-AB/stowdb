using System;
using System.Diagnostics.CodeAnalysis;

namespace Stow.Client;

/// <summary>
/// The strongly-typed outcome of a Stow operation (D37).
/// Represents either success with a value or a domain failure with structured details.
/// </summary>
/// <typeparam name="T">The type of the successful result value.</typeparam>
public readonly struct StowResult<T>
{
    private readonly T? _value;
    private readonly StowErrorDetails? _error;

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;

    public T? Value => _value;
    public StowErrorDetails? Error => _error;

    /// <summary>
    /// Document revision (ETag) if returned by the server on reads.
    /// </summary>
    public long? Revision { get; }

    public int? StatusCode => _error?.StatusCode;

    /// <summary>Spec 004 R2.4: in a cluster, the node that answered (<c>Stow-Node</c>).</summary>
    public string? Node { get; init; }

    /// <summary>
    /// Spec 004 R2.4: in a cluster, how far behind its primary the answering node was (<c>Stow-Lag</c>): zero from the
    /// primary; null when the node could not tell, or outside a cluster.
    /// </summary>
    public TimeSpan? Lag { get; init; }

    private StowResult(bool isSuccess, T? value, StowErrorDetails? error, long? revision)
    {
        IsSuccess = isSuccess;
        _value = value;
        _error = error;
        Revision = revision;
    }

    public static StowResult<T> Success(T value, long? revision = null) => new(true, value, null, revision);

    /// <summary>A failure carrying the error the server sent, or one the client states as its own (spec 009 R1.4).</summary>
    public static StowResult<T> Failure(StowErrorDetails error) =>
        new(false, default, error ?? throw new ArgumentNullException(nameof(error)), null);

    /// <summary>
    /// Returns the successful value, or throws <see cref="StowDomainException"/> if the operation failed.
    /// </summary>
    public T ValueOrThrow()
    {
        if (IsSuccess)
            return _value!;

        throw new StowDomainException(_error!);
    }

    public bool TryGetValue([NotNullWhen(true)] out T? value)
    {
        if (IsSuccess)
        {
            value = _value!;
            return true;
        }

        value = default;
        return false;
    }

    public TResult Match<TResult>(Func<T, TResult> onSuccess, Func<StowErrorDetails, TResult> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);

        return IsSuccess ? onSuccess(_value!) : onFailure(_error!);
    }

    public static implicit operator StowResult<T>(T value) => Success(value);
}

/// <summary>
/// Non-generic result representing a successful completion or domain failure.
/// </summary>
public readonly struct StowResult
{
    private readonly StowErrorDetails? _error;

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public StowErrorDetails? Error => _error;
    public int? StatusCode => _error?.StatusCode;

    private StowResult(bool isSuccess, StowErrorDetails? error)
    {
        IsSuccess = isSuccess;
        _error = error;
    }

    public static StowResult Success() => new(true, null);

    public static StowResult Failure(StowErrorDetails error) =>
        new(false, error ?? throw new ArgumentNullException(nameof(error)));

    public void ThrowIfFailed()
    {
        if (IsFailure)
            throw new StowDomainException(_error!);
    }
}

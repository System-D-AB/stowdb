using System;
using System.Threading.Tasks;
using CW = Stow.Layout.Writes;
using SA = Stow.Engine;

namespace Stow.Storage.Crystal;

/// <summary>
/// 229 R7.2, 235 R11. The layout's and SystemD.Crystal's exceptions become StowDB's at the adapter boundary, with
/// their messages kept, so the server maps them to the wire exactly as it maps the witness engine's. Every public
/// <see cref="CrystalDatabase"/> method goes through <see cref="Guard{T}"/>; an exception not in this table reaches
/// the server unchanged, which logs it and answers <c>internal_error</c>.
/// </summary>
public static class ExceptionMap
{
    public static Exception Translate(Exception exception) => exception switch
    {
        CW.ConcurrencyException e => new SA.ConcurrencyException(e.Message),
        CW.DocumentExistsException e => new SA.DocumentExistsException(e.Box, e.Id),
        CW.UniqueConstraintViolationException { IndexName: not null } e => new SA.UniqueConstraintViolationException(
            $"Unique index '{CrystalDatabase.PublicIndexName(e.IndexName)}' already holds this value of '{string.Join("', '", e.Fields)}' for another document.", e)
            { Field = e.Fields.Length > 0 ? e.Fields[0] : null },
        CW.UniqueConstraintViolationException e => new SA.UniqueConstraintViolationException(e.Message, e),
        CW.UniqueValueRequiredException e => new SA.UniqueValueRequiredException(e.IndexName, e.FieldPath),
        CW.ArrayNullException e => new SA.ArrayNullException(e.FieldPath),
        CW.StorageCapacityException e => new SA.StorageCapacityException(e.Message),
        CW.DocumentTypeException e => new SA.DocumentTypeException(e.Field, e.DeclaredType, e.ActualValue, e.SuggestedRemedy),
        CW.PathCrossesArrayException e => new SA.PathCrossesArrayException(e.FieldPath, e.ArrayPath, e.SuggestedPath),
        CW.NestedArrayNotSupportedException e => new SA.NestedArrayNotSupportedException(e.FieldPath),
        CW.MultipleArrayFieldsNotSupportedException e => new SA.MultipleArrayFieldsNotSupportedException(e.IndexName),
        CW.InvalidIdException e => new SA.InvalidParameterException(e.Message, field: "id", remedy: e.Remedy),

        // 235 R11: SystemD.Crystal's refusals, by name.
        SystemD.Crystal.DatabaseFailedException e => new SA.StorageFailedException(e.Database, e.Message, e),
        SystemD.Crystal.KeyTooLargeException e => new SA.InvalidParameterException(
            e.Message, remedy: $"Keep keys under {e.Limit} bytes: shorten the id or the indexed value."),
        SystemD.Crystal.BoxDroppedException e => new InvalidOperationException(
            $"Box '{e.BoxName}' does not exist: it was dropped while the request ran.", e),
        SystemD.Crystal.DatabaseLimitException e => new SA.StorageCapacityException(e.Message),

        // Spec 003: a write that met a demotion or a fence was never applied.
        SystemD.Crystal.NotPrimaryException e => new SA.NotPrimaryException("This node is not the primary; the write was not applied.", inner: e),
        _ => exception,
    };

    public static async Task<T> Guard<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception exception) when (Translate(exception) is var translated && !ReferenceEquals(translated, exception))
        {
            throw translated;
        }
    }

    /// <summary>
    /// A query: guarded, and planned again when an index it planned on was dropped or swapped away before it read
    /// (`StalePlanException`). The operation takes its catalogue snapshot inside, so a retry plans on the current
    /// catalogue. A query is answered, never failed, because the catalogue moved (spec 013 R6.1).
    /// </summary>
    public static async Task<T> GuardQuery<T>(Func<Task<T>> operation)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await Guard(operation).ConfigureAwait(false);
            }
            catch (global::Stow.Layout.Catalog.StalePlanException) when (attempt < attempts)
            {
            }
        }
    }

    public static async Task Guard(Func<Task> operation)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (Exception exception) when (Translate(exception) is var translated && !ReferenceEquals(translated, exception))
        {
            throw translated;
        }
    }
}

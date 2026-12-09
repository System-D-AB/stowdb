using System;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Stow.Engine;
using Stow.Server.Auth;

namespace Stow.Server.Protocol;

public sealed class StowErrorMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<StowErrorMiddleware> _logger;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public StowErrorMiddleware(RequestDelegate next, ILogger<StowErrorMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            if (context.Response.HasStarted)
            {
                _logger.LogWarning(ex, "Response already started; cannot write StowError envelope.");
                throw;
            }

            var (status, error) = Map(ex, _logger);
            context.Response.Clear();
            context.Response.StatusCode = (int)status;
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsync(JsonSerializer.Serialize(error, Json));
        }
    }

    internal static (HttpStatusCode Status, StowError Error) Map(Exception ex, ILogger logger = null)
        => ex switch
        {
            UnauthenticatedException e => (HttpStatusCode.Unauthorized,
                new StowError(StowErrorCodes.Unauthenticated, e.Message,
                    remedy: "Send an 'Authorization: Bearer stow_{id}_{secret}' header.")),

            UnauthorizedException e => (HttpStatusCode.Forbidden,
                new StowError(StowErrorCodes.Forbidden, e.Message,
                    remedy: "Ask an administrator for a role that permits this operation on this database.")),

            ConcurrencyException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.Conflict,
                    "The document changed since the revision you supplied.",
                    remedy: "Re-read the document and retry with the current ETag.")),

            DatabaseNotFoundException e => (HttpStatusCode.NotFound,
                new StowError(StowErrorCodes.NotFound, e.Message)),

            BoxNotFoundException e => (HttpStatusCode.NotFound,
                new StowError(StowErrorCodes.NotFound, e.Message)),

            IndexNotFoundException e => (HttpStatusCode.NotFound,
                new StowError(StowErrorCodes.NotFound, e.Message)),

            // Spec 013 R8: an existing name is already_exists; conflict is only a stale revision (V76).
            DatabaseAlreadyExistsException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.AlreadyExists, e.Message)),

            BoxAlreadyExistsException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.AlreadyExists, e.Message)),

            QueryParseException e => (
                e.Code == StowErrorCodes.ShapeRefused ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.BadRequest,
                new StowError(e.Code, e.Message, field: e.Path, remedy: e.Remedy, position: e.Position, token: e.Token)),

            InvalidParameterException e => (HttpStatusCode.BadRequest,
                new StowError(StowErrorCodes.InvalidParameter, e.Message, field: e.Field, remedy: e.Remedy)),

            IndexAlreadyExistsException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.AlreadyExists, e.Message)),

            UnindexedQueryException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.IndexRequired, e.Message, field: e.Field, remedy: e.Remedy)),

            WrongDirectionSortException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.WrongDirection, e.Message, field: e.Field, remedy: e.Remedy)),

            BroadAggregateException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.BroadAggregate, e.Message, remedy: e.Reason)),

            SlotPoolExhaustedException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.SlotPoolExhausted, e.Message,
                    remedy: "Drop unused indexes or wait for slot reclaim (V33.2).")),

            MixedDirectionCompoundIndexException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.ShapeRefused, e.Message,
                    remedy: "An index has one direction for all its fields (V33.1). Declare the compound index with a single direction.")),

            MixedTypesException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.MixedTypes, e.Message, field: e.Path,
                    remedy: $"Field '{e.Path}' is already indexed as '{e.ExistingType}'. Drop the existing index first, or declare the new index with the same type (037 R3.6).")),

            NestedArrayNotSupportedException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.ShapeRefused, e.Message, field: e.FieldPath,
                    remedy: "Arrays inside arrays cannot be indexed (V19). Index a field one array level deep, or model the inner array as its own box.")),

            // Spec 039 D-13 / D-15 — a path that walks into an array without the [] marker. Same code
            // the D-E refusal has always returned; the remedy is now the working path.
            PathCrossesArrayException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.ShapeRefused, e.Message, field: e.FieldPath,
                    remedy: $"Declare the index path as '{e.SuggestedPath}' with \"isArray\": true.")),

            ArrayElementLimitException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.ArrayTooLarge, e.Message, field: e.FieldPath,
                    remedy: $"Reduce the array to at most {e.Limit} elements, or drop the index on '{e.FieldPath}'.")),

            MultipleArrayFieldsNotSupportedException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.ShapeRefused, e.Message,
                    remedy: "Multikey indexes support at most one array field.")),

            IgnoreCaseTypeException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.IgnoreCaseType, e.Message, field: e.Field,
                    remedy: "Declare ignoreCase only on string or string-array index fields.")),

            CollationNotSupportedException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.CollationNotSupported, e.Message,
                    remedy: "Use ignoreCase: true for ABC = abc (invariant fold). UNICODE_CI and culture tags are not supported.")),

            IgnoreCaseConflictException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.IgnoreCaseConflict, e.Message, field: e.Field,
                    remedy: "Send ignoreCase: true (collation FOLD_INVARIANT) or omit both for BINARY.")),

            CollationMismatchException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.CollationMismatch, e.Message, field: e.Field,
                    remedy: $"Drop index '{e.ExistingIndex}' before declaring a different fold mode on this path.")),

            SystemDatabaseProtectedException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.NameReserved, e.Message)),

            InvalidNameException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.NameReserved, e.Message,
                    remedy: "Choose a name that begins with neither '_' nor '-'.")),

            ArgumentException e when e.Message.Contains("reserved", StringComparison.OrdinalIgnoreCase)
                => (HttpStatusCode.UnprocessableEntity,
                    new StowError(StowErrorCodes.NameReserved, e.Message,
                        remedy: "Choose a name that begins with neither '_' nor '-'.")),

            InvalidOperationException e when e.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                => (HttpStatusCode.NotFound, new StowError(StowErrorCodes.NotFound, e.Message)),

            JsonException => (HttpStatusCode.BadRequest,
                new StowError(StowErrorCodes.MalformedJson, "The request body is not valid JSON.")),

            ArgumentException e => (HttpStatusCode.BadRequest,
                new StowError(StowErrorCodes.InvalidParameter, e.Message)),

            DocumentNotFoundException e => (HttpStatusCode.NotFound,
                new StowError(StowErrorCodes.NotFound, e.Message)),

            DocumentTypeException e => (HttpStatusCode.BadRequest,
                new StowError(StowErrorCodes.InvalidParameter, e.Message, field: e.Field,
                    remedy: e.SuggestedRemedy ?? $"Value must match declared index type '{e.DeclaredType}'.")),

            // Spec 011 R7: each 409 says what happened; conflict is only an If-Match mismatch.
            UniqueConstraintViolationException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.DuplicateValue, e.Message, field: e.Field,
                    remedy: "Write another value, or change the document that holds this one.")),

            DocumentExistsException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.AlreadyExists, e.Message, box: e.Box,
                    remedy: "Use PUT to replace it, or insert with another id.")),

            UniqueValueRequiredException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.UniqueValueRequired, e.Message, field: e.FieldPath,
                    remedy: $"Give '{e.FieldPath}' a value, or drop the unique index '{e.IndexName}'.")),

            ArrayNullException e => (HttpStatusCode.BadRequest,
                new StowError(StowErrorCodes.InvalidParameter, e.Message, field: e.FieldPath,
                    remedy: $"Send [] for an empty '{e.FieldPath}', or leave the field out.")),

            DuplicateBatchOperationException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.DuplicateOperation, e.Message,
                    remedy: "Send at most one save or delete per id per batch; move the rest into a second batch.")),

            StorageFailedException e => (HttpStatusCode.ServiceUnavailable,
                new StowError(StowErrorCodes.StorageFailed, e.Message,
                    remedy: "Writes to this database are refused until the server restarts; reads go on. Check the disk, then restart.")),

            StorageCapacityException e => (HttpStatusCode.ServiceUnavailable,
                new StowError(StowErrorCodes.WriteQueueFull, e.Message,
                    remedy: "Write queue is saturated. Back off and retry with exponential backoff.")),

            NotPrimaryException e => (HttpStatusCode.ServiceUnavailable,
                new StowError(StowErrorCodes.NotPrimary, e.Message,
                    remedy: e.Primary is null
                        ? "Find the primary: walk the cluster's nodes with POST /v2/_cluster/_elect."
                        : $"Send the request to the primary at {e.Primary}.",
                    primary: e.Primary,
                    epoch: e.Epoch)),

            Stow.Server.Cluster.StaleReadException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.StaleRead, e.Message,
                    remedy: e.Primary is null
                        ? "Read from the primary, or allow more lag with Stow-Max-Lag."
                        : $"Read from the primary at {e.Primary}, or allow more lag with Stow-Max-Lag.",
                    primary: e.Primary,
                    lag: e.Lag is { } lag ? (long)lag.TotalMilliseconds : null)),

            Stow.Server.Cluster.ClusterRefusedException e => ((HttpStatusCode)e.Status, new StowError(e.Code, e.Message)),

            DocumentTooLargeException e => (HttpStatusCode.RequestEntityTooLarge,
                new StowError(StowErrorCodes.PayloadTooLarge, e.Message,
                    remedy: $"Reduce payload to under {e.Cap} bytes.")),

            // Spec 005: backup and restore refuse by name.
            BackupNotConfiguredException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.BackupNotConfigured, e.Message,
                    remedy: "Set backup.root to the absolute path of a folder outside the data directory, then restart the server. Logical export and import work without it.")),

            BackupInProgressException e => (HttpStatusCode.Conflict,
                new StowError(StowErrorCodes.BackupInProgress, e.Message,
                    remedy: "Wait for it to finish, or cancel it with DELETE /v2/_backups/_running.")),

            BackupSetNotFoundException e => (HttpStatusCode.NotFound,
                new StowError(StowErrorCodes.NotFound, e.Message,
                    remedy: "List the sets with GET /v2/_backups.")),

            BackupDamagedException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.BackupDamaged, e.Message,
                    remedy: "Verify the set with POST /v2/_backups/{set}/_verify, and restore from an earlier set.")),

            BackupFormatException e => (HttpStatusCode.UnprocessableEntity,
                new StowError(StowErrorCodes.FormatVersion, e.Message)),

            _ => Unexpected(ex, logger),
        };

    private static (HttpStatusCode, StowError) Unexpected(Exception ex, ILogger logger)
    {
        logger?.LogError(ex, "Unhandled exception; returning a generic envelope.");
        return (HttpStatusCode.InternalServerError,
            new StowError("internal_error", "The server could not complete the request."));
    }
}

public static class StowErrorMiddlewareExtensions
{
    public static IApplicationBuilder UseStowErrors(this IApplicationBuilder app)
        => app.UseMiddleware<StowErrorMiddleware>();
}

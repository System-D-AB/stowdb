using System;

namespace Stow.Layout.Writes;

/// <summary>
/// The write refusals' messages and wire codes, held here because the layout cannot reference Stow.
/// 221 maps these onto the HTTP errors. The text is the contract.
/// </summary>
public sealed class ConcurrencyException : Exception
{
    public const int HttpStatus = 409;
    public const string WireCode = "conflict";

    public ConcurrencyException(string message)
        : base(message)
    {
    }
}

/// <summary>Spec 011 R7.3: a unique index already holds the value for another document. The holder is not named.</summary>
public sealed class UniqueConstraintViolationException : Exception
{
    public const int HttpStatus = 409;
    public const string WireCode = "duplicate_value";

    public const string StandardMessage =
        "Uniqueness violation: the value conflicts with an existing document or indexed entry.";

    /// <summary>The index's internal name (the adapter publishes its public name), or null when not known.</summary>
    public string? IndexName { get; }

    public string[] Fields { get; } = [];

    public UniqueConstraintViolationException(string message)
        : base(message)
    {
    }

    public UniqueConstraintViolationException(string indexName, string[] fields)
        : base($"Unique index '{indexName}' already holds this value of '{string.Join("', '", fields)}' for another document.")
    {
        IndexName = indexName;
        Fields = fields;
    }
}

/// <summary>Spec 011 R7.1: an insert whose id exists. Never a revision conflict.</summary>
public sealed class DocumentExistsException : Exception
{
    public const int HttpStatus = 409;
    public const string WireCode = "already_exists";

    public string Box { get; }
    public string Id { get; }

    public DocumentExistsException(string box, string id)
        : base($"Document '{id}' already exists in '{box}'.")
    {
        Box = box;
        Id = id;
    }
}

/// <summary>
/// V48: a unique index requires a value. Null and absent are refused, not admitted (V39 retired).
/// Crystal's own refusal: 221 maps it to HTTP, and the protocol gains the code there.
/// </summary>
public sealed class UniqueValueRequiredException : Exception
{
    public const int HttpStatus = 422;
    public const string WireCode = "unique_value_required";

    public string IndexName { get; }
    public string FieldPath { get; }

    public UniqueValueRequiredException(string indexName, string fieldPath)
        : base($"Unique index '{indexName}' requires a value for '{fieldPath}'. Null and missing are refused.")
    {
        IndexName = indexName;
        FieldPath = fieldPath;
    }
}

/// <summary>
/// V54: a declared array is never null and holds no null elements. Refused at write, by name.
/// </summary>
public sealed class ArrayNullException : Exception
{
    public const int HttpStatus = 400;
    public const string WireCode = "invalid_parameter";

    public string FieldPath { get; }

    public ArrayNullException(string fieldPath)
        : base($"Array field '{fieldPath}' must be [] or contain values, not null.")
    {
        FieldPath = fieldPath;
    }
}

/// <summary>
/// An index build stopped at a document that cannot enter the index (V54.5, V48): the refusal, and the id of
/// the document that caused it, so the caller can say which document to fix.
/// </summary>
public sealed class IndexBuildRefusedException : Exception
{
    public IndexBuildRefusedException(string documentId, Exception refusal)
        : base($"Document '{documentId}': {refusal.Message}", refusal)
    {
        DocumentId = documentId;
    }

    public string DocumentId { get; }
}

public sealed class StorageCapacityException : Exception
{
    public const int HttpStatus = 503;
    public const string WireCode = "write_queue_full";

    public const string StandardMessage = "Write-gate queue is full. Saturated under high load.";

    public StorageCapacityException(string message)
        : base(message)
    {
    }
}

public sealed class DocumentTypeException : Exception
{
    public const int HttpStatus = 400;
    public const string WireCode = "invalid_parameter";

    public string Field { get; }
    public string DeclaredType { get; }
    public string ActualValue { get; }
    public string? SuggestedRemedy { get; }

    public DocumentTypeException(string field, string declaredType, string actualValue, string? suggestedRemedy = null)
        : base($"Field '{field}' expected type '{declaredType}' but found '{actualValue}'.")
    {
        Field = field;
        DeclaredType = declaredType;
        ActualValue = actualValue;
        SuggestedRemedy = suggestedRemedy;
    }
}

public sealed class PathCrossesArrayException : Exception
{
    public const int HttpStatus = 422;
    public const string WireCode = "shape_refused";

    public string FieldPath { get; }
    public string ArrayPath { get; }
    public string SuggestedPath { get; }

    public PathCrossesArrayException(string fieldPath, string arrayPath, string suggestedPath)
        : base($"Field path '{fieldPath}' reaches into '{arrayPath}', which is an array in this document.")
    {
        FieldPath = fieldPath;
        ArrayPath = arrayPath;
        SuggestedPath = suggestedPath;
    }
}

public sealed class NestedArrayNotSupportedException : Exception
{
    public const int HttpStatus = 422;
    public const string WireCode = "shape_refused";

    public string FieldPath { get; }

    public NestedArrayNotSupportedException(string fieldPath)
        : base($"Field path '{fieldPath}' reaches an array inside an array. Nested array indexing is not supported.")
    {
        FieldPath = fieldPath;
    }
}

public sealed class MultipleArrayFieldsNotSupportedException : Exception
{
    public const int HttpStatus = 422;
    public const string WireCode = "shape_refused";

    public string IndexName { get; }

    public MultipleArrayFieldsNotSupportedException(string indexName)
        : base($"Index '{indexName}' declares multiple array fields. At most one array field per multikey index is permitted.")
    {
        IndexName = indexName;
    }
}

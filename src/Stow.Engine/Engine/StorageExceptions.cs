using System;

namespace Stow.Engine;

/// <summary>A database, stow_box or index name is not allowed.</summary>
public sealed class InvalidNameException : StowException
{
    public string Name { get; }
    public string Reason { get; }

    public InvalidNameException(string name, string reason)
        : base($"Name '{name}' is not allowed. {reason}")
    {
        Name = name;
        Reason = reason;
    }
}

/// <summary>CreateDatabase of a name that already exists as a file.</summary>
public sealed class DatabaseAlreadyExistsException : StowException
{
    public string Database { get; }

    public DatabaseAlreadyExistsException(string database)
        : base($"Database '{database}' already exists.")
    {
        Database = database;
    }
}

/// <summary>Drop or open of a database that is not on disk.</summary>
public sealed class DatabaseNotFoundException : StowException
{
    public string Database { get; }

    public DatabaseNotFoundException(string database)
        : base($"Database '{database}' does not exist.")
    {
        Database = database;
    }
}

/// <summary>Drop or create targeting the instance-admin file.</summary>
public sealed class SystemDatabaseProtectedException : StowException
{
    public SystemDatabaseProtectedException(string operation)
        : base($"The instance database '{DatabaseNameRules.System}' cannot be {operation}.")
    {
    }
}

/// <summary>CreateBox of a name that already exists in this file.</summary>
public sealed class BoxAlreadyExistsException : StowException
{
    public string Database { get; }
    public string Box { get; }

    public BoxAlreadyExistsException(string database, string box)
        : base($"Box '{box}' already exists in database '{database}'.")
    {
        Database = database;
        Box = box;
    }
}

/// <summary>Drop, rename or get of a stow_box that is not in the catalog.</summary>
public sealed class BoxNotFoundException : StowException
{
    public string Database { get; }
    public string Box { get; }

    public BoxNotFoundException(string database, string box)
        : base($"Box '{box}' does not exist in database '{database}'.")
    {
        Database = database;
        Box = box;
    }
}

/// <summary>DeclareIndex of an index name that already exists on this stow_box.</summary>
public sealed class IndexAlreadyExistsException : StowException
{
    public string Box { get; }
    public string IndexName { get; }

    public IndexAlreadyExistsException(string box, string indexName)
        : base($"Index '{indexName}' already exists on box '{box}'.")
    {
        Box = box;
        IndexName = indexName;
    }
}

/// <summary>Drop or lookup of an index that does not exist in the catalog.</summary>
public sealed class IndexNotFoundException : StowException
{
    public string Box { get; }
    public string IndexName { get; }

    public IndexNotFoundException(string box, string indexName)
        : base($"Index '{indexName}' does not exist on box '{box}'.")
    {
        Box = box;
        IndexName = indexName;
    }
}

/// <summary>Refusal of compound indexes with mixed ASC and DESC directions (V33.1, 027 R2.2).</summary>
public sealed class MixedDirectionCompoundIndexException : StowException
{
    public string IndexName { get; }

    public MixedDirectionCompoundIndexException(string indexName, string reason = null)
        : base($"Index '{indexName}' specifies mixed sort directions. An index has one direction for all its fields. {reason ?? "Declare a compound index with a single direction (V33.1)."}")
    {
        IndexName = indexName;
    }
}

/// <summary>
/// Refusal when the same path is declared with different types across indexes (037 R3.6).
/// A path holds ONE slot; its type is fixed by the first declaration.
/// </summary>
public sealed class MixedTypesException : StowException
{
    public string Path { get; }
    public string ExistingType { get; }
    public string RequestedType { get; }

    public MixedTypesException(string path, string existingType, string requestedType)
        : base($"Field '{path}' is already indexed as '{existingType}'; it cannot also be indexed as '{requestedType}'. A path holds one slot, and its type is fixed by the first declaration.")
    {
        Path = path;
        ExistingType = existingType;
        RequestedType = requestedType;
    }
}

/// <summary>Refusal of nested array indexing e.g. items[].tags[] (024 B8, 027 R4.5).</summary>
public sealed class NestedArrayNotSupportedException : StowException
{
    public string FieldPath { get; }

    public NestedArrayNotSupportedException(string fieldPath)
        : base($"Field path '{fieldPath}' reaches an array inside an array. Nested array indexing is not supported.")
    {
        FieldPath = fieldPath;
    }
}

/// <summary>
/// An index path walks into a JSON array without the <c>[]</c> marker (spec 039, D-13/D-15).
///
/// <para>Declarations are schemaless, so <c>items.sku</c> is a legitimate path while <c>items</c> is
/// an object; only the document can reveal that <c>items</c> is an array. It is refused at the write
/// (decision D-E) — and at declaration when backfill meets such a document — with the corrected path
/// computed from where the walk met the array, so the remedy is something a caller can copy.</para>
/// </summary>
public sealed class PathCrossesArrayException : StowException
{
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

/// <summary>
/// An indexed array holds more elements than the ordinal column can address (047).
///
/// <para>C31 / V19.8 withdrew the per-array element cap **on measurement** — a single array is
/// sub-linear per entry, so capping it was unjustified — and named C12's 16 MB document cap as the
/// only limit. This exception is the backstop for the ordinal column itself, not a reinstatement of
/// that cap: no document C12 admits can reach it. It exists because the previous ceiling was also
/// thought unreachable, and was found in customer data as an unhandled provider overflow that
/// killed the process.</para>
/// </summary>
public sealed class ArrayElementLimitException : StowException
{
    public string FieldPath { get; }
    public int Count { get; }
    public int Limit { get; }

    public ArrayElementLimitException(string fieldPath, int count, int limit)
        : base($"Indexed array field '{fieldPath}' has more than {limit} elements and cannot be indexed.")
    {
        FieldPath = fieldPath;
        Count = count;
        Limit = limit;
    }
}

/// <summary>Refusal of multiple array fields in a single index (F4, 027 R4.6).</summary>
public sealed class MultipleArrayFieldsNotSupportedException : StowException
{
    public string IndexName { get; }

    public MultipleArrayFieldsNotSupportedException(string indexName)
        : base($"Index '{indexName}' declares multiple array fields. At most one array field per multikey index is permitted.")
    {
        IndexName = indexName;
    }
}

/// <summary>Refusal when a type pool has no free slots available (027 R6, R7).</summary>
public sealed class SlotPoolExhaustedException : StowException
{
    public string Box { get; }
    public string DeclaredType { get; }
    public int Capacity { get; }

    public SlotPoolExhaustedException(string box, string declaredType, int capacity)
        : base($"Slot pool for type '{declaredType}' is exhausted on box '{box}' (capacity: {capacity} slots).")
    {
        Box = box;
        DeclaredType = declaredType;
        Capacity = capacity;
    }
}

/// <summary>Refusal of queries targeting unindexed fields (V30, V32, 028 R3).</summary>
public sealed class UnindexedQueryException : StowException
{
    public string Field { get; }
    public string Remedy { get; }

    public UnindexedQueryException(string field, string remedy)
        : base($"Query on field '{field}' is unindexed. {remedy}")
    {
        Field = field;
        Remedy = remedy;
    }
}

/// <summary>Refusal of sorted queries when index direction does not match sort direction (V33.1, 028 R3.2).</summary>
public sealed class WrongDirectionSortException : StowException
{
    public string Field { get; }
    public SortDirection RequestedDirection { get; }
    public string Remedy { get; }

    public WrongDirectionSortException(string field, SortDirection requestedDirection, string remedy)
        : base($"Sort on field '{field}' ({requestedDirection}) is not served by available index direction. {remedy}")
    {
        Field = field;
        RequestedDirection = requestedDirection;
        Remedy = remedy;
    }
}

/// <summary>Refusal of aggregates matching too many rows to answer in < 50ms (028 R5.3).</summary>
public sealed class BroadAggregateException : StowException
{
    public string Aggregate { get; }
    public string Reason { get; }

    public BroadAggregateException(string aggregate, string reason)
        : base($"Aggregate '{aggregate}' is too broad to guarantee < 50ms (V32). {reason}")
    {
        Aggregate = aggregate;
        Reason = reason;
    }
}

/// <summary>Document not found during get, update or delete (404).</summary>
public sealed class DocumentNotFoundException : StowException
{
    public string Box { get; }
    public string DocumentId { get; }

    public DocumentNotFoundException(string box, string documentId)
        : base($"Document '{documentId}' was not found in box '{box}'.")
    {
        Box = box;
        DocumentId = documentId;
    }
}

/// <summary>Type mismatch between JSON document field and declared index type (V11, 400).</summary>
public sealed class DocumentTypeException : StowException
{
    public string Field { get; }
    public string DeclaredType { get; }
    public string ActualValue { get; }

    /// <summary>
    /// A concrete corrective action when the mismatch has an obvious one — object elements under a
    /// scalar-typed array index, or an array under a scalar index (spec 039 R1.3, R3.3). Null when
    /// the only advice is to send a value of the declared type.
    /// </summary>
    public string SuggestedRemedy { get; }

    public DocumentTypeException(string field, string declaredType, string actualValue, string suggestedRemedy = null)
        : base($"Field '{field}' expected type '{declaredType}' but found '{actualValue}'.")
    {
        Field = field;
        DeclaredType = declaredType;
        ActualValue = actualValue;
        SuggestedRemedy = suggestedRemedy;
    }
}

/// <summary>Spec 011 R7.1: an insert whose id exists (409 <c>already_exists</c>).</summary>
public sealed class DocumentExistsException : StowException
{
    public string Box { get; }
    public string Id { get; }

    public DocumentExistsException(string box, string id) : base($"Document '{id}' already exists in '{box}'.")
    {
        Box = box;
        Id = id;
    }
}

/// <summary>A unique index already holds the value for another document (409 <c>duplicate_value</c>, spec 011 R7.3).</summary>
public sealed class UniqueConstraintViolationException : StowException
{
    public string ErrorMessage { get; }

    /// <summary>The first field of the index, for the error's <c>field</c>; null when not known.</summary>
    public string Field { get; init; }

    public UniqueConstraintViolationException(string message) : base(message)
    {
        ErrorMessage = message;
    }

    /// <summary>Spec 037 R3.8 — carries the provider exception for logs without putting its
    /// text (constraint names, table names, hex keys) on the wire.</summary>
    public UniqueConstraintViolationException(string message, Exception innerException) : base(message, innerException)
    {
        ErrorMessage = message;
    }
}

/// <summary>
/// A batch carries more than one write for the same id (409, 045 R4).
///
/// <para>Refused rather than ordered. Operations within a batch are issued concurrently so the gate
/// can fill transactions, which makes the order of two writes to one id arbitrary — and choosing a
/// winner silently is the failure mode this product exists to avoid.</para>
/// </summary>
/// <summary>
/// A unique index requires a real value for each of its fields. A document whose value for such a
/// field is missing, null or an empty array is refused.
/// </summary>
public sealed class UniqueValueRequiredException : StowException
{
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
/// A field declared as an array in an index is [] or holds values. A null array, or a null element, is refused.
/// </summary>
public sealed class ArrayNullException : StowException
{
    public string FieldPath { get; }

    public ArrayNullException(string fieldPath)
        : base($"Array field '{fieldPath}' must be [] or contain values, not null.")
    {
        FieldPath = fieldPath;
    }
}

public sealed class DuplicateBatchOperationException : StowException
{
    /// <summary>The id written more than once. Named so the caller can fix the batch, not guess.</summary>
    public string DocumentId { get; }

    public DuplicateBatchOperationException(string documentId)
        : base($"Batch contains more than one write for id '{documentId}'.")
    {
        DocumentId = documentId;
    }
}

/// <summary>Write queue capacity reached (503 + Retry-After).</summary>
public sealed class StorageCapacityException : StowException
{
    public StorageCapacityException(string message = "Write queue capacity full.") : base(message)
    {
    }
}

/// <summary>Document payload exceeds maximum allowed engine size (413).</summary>
public sealed class DocumentTooLargeException : StowException
{
    public int Size { get; }
    public int Cap { get; }

    public DocumentTooLargeException(int size, int cap)
        : base($"Document payload size {size} bytes exceeds maximum capacity of {cap} bytes.")
    {
        Size = size;
        Cap = cap;
    }
}

/// <summary>ignoreCase on a non-string field or on id (034 R1.2).</summary>
public sealed class IgnoreCaseTypeException : StowException
{
    public string Field { get; }

    public IgnoreCaseTypeException(string field)
        : base($"ignoreCase is only valid on string (or string-array) fields. Field '{field}' is not a string.")
    {
        Field = field;
    }
}

/// <summary>collation token other than BINARY / FOLD_INVARIANT (034 R1.5).</summary>
public sealed class CollationNotSupportedException : StowException
{
    public string Collation { get; }

    public CollationNotSupportedException(string collation)
        : base($"Collation '{collation}' is not supported. Case-insensitive indexes use ignoreCase: true (an invariant fold at write). Culture-specific collations are refused.")
    {
        Collation = collation;
    }
}

/// <summary>ignoreCase and collation in the same request disagree (034 R1.6).</summary>
public sealed class IgnoreCaseConflictException : StowException
{
    public string Field { get; }

    public IgnoreCaseConflictException(string field, string detail)
        : base($"ignoreCase and collation disagree on field '{field}'. {detail}")
    {
        Field = field;
    }
}

/// <summary>Second index on the same path with a different fold mode (034 R1.7, C27).</summary>
public sealed class CollationMismatchException : StowException
{
    public string Field { get; }
    public string ExistingIndex { get; }

    public CollationMismatchException(string field, string existingIndex, string existingCollation, string requestedCollation)
        : base($"Field '{field}' is already indexed by '{existingIndex}' as {existingCollation}. A second index on the same path must use the same collation (requested {requestedCollation}). Drop the existing index to change fold mode.")
    {
        Field = field;
        ExistingIndex = existingIndex;
    }
}



/// <summary>
/// 235 R11.2: a write or WAL sync failed, so the database refuses writes until the server restarts; reads go on.
/// The message is the storage engine's, which says what to check (503 <c>storage_failed</c>).
/// </summary>
public sealed class StorageFailedException : StowException
{
    public StorageFailedException(string database, string message, Exception inner)
        : base(message, inner)
    {
        Database = database;
    }

    public string Database { get; }
}

/// <summary>235 R2.8: the data directory is held by another process; the server does not start.</summary>
public sealed class StorageLockedException : StowException
{
    public StorageLockedException(string dataDirectory, Exception inner)
        : base($"The data directory '{dataDirectory}' is in use by another StowDB process. Only one process may open it; " +
               "stop the other process or choose another directory.", inner)
    {
        DataDirectory = dataDirectory;
    }

    public string DataDirectory { get; }
}

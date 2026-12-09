namespace Stow.Layout.Encoding;

/// <summary>Model S slot types (spec 024). This encoder does not invent a type list.</summary>
public enum FieldType
{
    Bool,
    Int,
    Long,
    Double,
    Decimal,
    String,
    Guid,
    DateTime,
}

public enum SortDirection
{
    Ascending,
    Descending,
}

/// <summary>
/// One index component. <see cref="FoldInvariant"/> applies only to
/// <see cref="FieldType.String"/> and is spec 034's <c>FOLD_INVARIANT</c>.
/// </summary>
public sealed record FieldSpec(
    FieldType Type,
    SortDirection Direction = SortDirection.Ascending,
    bool FoldInvariant = false,
    string? Path = null,
    bool IsArray = false);

/// <summary>A value the encoder can place in a key. Absent and explicit null are distinct.</summary>
public abstract record TypedValue
{
    public static readonly TypedValue Absent = new AbsentValue();
    public static readonly TypedValue Null = new NullValue();

    /// <summary>
    /// A declared array that is present with no elements, <c>[]</c> (algebra.md § 2). Only array
    /// fields hold it. A declared array is never null (V54), so Empty is encoded with the marker byte
    /// Null uses for scalars, which orders it Absent &lt; Empty &lt; values with the existing markers.
    /// </summary>
    public static readonly TypedValue Empty = new EmptyValue();

    public sealed record AbsentValue : TypedValue;
    public sealed record NullValue : TypedValue;
    public sealed record EmptyValue : TypedValue;
    public sealed record BoolValue(bool Value) : TypedValue;
    public sealed record IntValue(int Value) : TypedValue;
    public sealed record LongValue(long Value) : TypedValue;
    public sealed record DoubleValue(double Value) : TypedValue;
    public sealed record DecimalValue(decimal Value) : TypedValue;
    public sealed record StringValue(string Value) : TypedValue;
    public sealed record GuidValue(System.Guid Value) : TypedValue;
    public sealed record DateTimeValue(System.DateTime Value) : TypedValue;
}

public enum BoundKind
{
    Inclusive,
    Exclusive,
    Unbounded,
}

/// <summary>One side of a scan. <see cref="BoundKind.Unbounded"/> carries no key.</summary>
public readonly record struct Bound(BoundKind Kind, byte[]? Key)
{
    public static Bound Unbounded { get; } = new(BoundKind.Unbounded, null);

    public static Bound InclusiveOf(byte[] key) => new(BoundKind.Inclusive, key);

    public static Bound ExclusiveOf(byte[] key) => new(BoundKind.Exclusive, key);
}

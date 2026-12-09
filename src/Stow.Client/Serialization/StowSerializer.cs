using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Stow.Client.Mapping;

namespace Stow.Client.Serialization;

/// <summary>
/// The client's one way of turning documents into JSON and back (spec 010 R4). It is built from the client's conventions
/// and owns its <see cref="JsonSerializerOptions"/>; no application option replaces them. Every name a query, sort,
/// projection or patch sends is read from the same metadata the documents are written with (<see cref="Map"/>), so a
/// field cannot be one name in a document and another in a query.
/// </summary>
internal sealed class StowSerializer
{
    private readonly ConcurrentDictionary<Type, StowTypeMap> _maps = new();

    public JsonSerializerOptions Options { get; }

    public StowSerializer(StowClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var conventions = options.Conventions ?? new StowConventions();

        var resolver = (options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())
            .WithAddedModifier(Modifier(conventions.Naming ?? NamingConventions.CamelCase));

        var json = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            PropertyNamingPolicy = null,                          // names come from the modifier (R3.1)
            PropertyNameCaseInsensitive = false,                  // R4.6
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,   // null is written (V24, R4.5)
            NumberHandling = JsonNumberHandling.Strict,           // NaN and infinities refused; numbers are not strings
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,   // V10: the payload is free
        };

        // Fixed rules first: System.Text.Json uses the first converter that handles a type (R4.5).
        json.Converters.Add(new GuidHexConverter());
        json.Converters.Add(new UtcDateTimeConverter());
        foreach (var converter in options.Converters)
        {
            if (converter.CanConvert(typeof(Guid)) || converter.CanConvert(typeof(DateTime)))
            {
                throw new ArgumentException(
                    $"{converter.GetType().Name} converts Guid or DateTime, whose wire forms are fixed (spec 010 R4.5). "
                    + "Register converters for your own value types only.", nameof(options));
            }

            json.Converters.Add(converter);
        }

        var enums = (conventions.Enums ?? EnumConventions.Name).CreateConverter();
        if (enums is not null)
        {
            json.Converters.Add(enums);
        }

        json.MakeReadOnly();
        Options = json;
    }

    /// <summary>Names, the id and ignored members, resolved once per type (R2.3, R3.1, R3.3).</summary>
    private static Action<JsonTypeInfo> Modifier(INamingConvention naming) => typeInfo =>
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        var id = IdRules.Find(typeInfo.Type);
        if (id is not null && !IdRules.IsIdType(id.PropertyType))
        {
            id = null;   // not a valid id: an ordinary field here; a document type is refused by IdRules.Validate
        }

        for (var i = typeInfo.Properties.Count - 1; i >= 0; i--)
        {
            var property = typeInfo.Properties[i];
            if (property.AttributeProvider is not MemberInfo member)
            {
                continue;
            }

            if (member.IsDefined(typeof(StowIgnoreAttribute), inherit: true))
            {
                typeInfo.Properties.RemoveAt(i);
                continue;
            }

            if (id is not null && member is PropertyInfo && member.Name == id.Name)
            {
                property.Name = IdRules.WireName;
                continue;
            }

            property.Name = member.GetCustomAttribute<StowFieldAttribute>(inherit: true)?.Name
                ?? member.GetCustomAttribute<JsonPropertyNameAttribute>(inherit: true)?.Name
                ?? naming.Name(member.Name);
        }
    };

    public StowTypeMap Map(Type type) => _maps.GetOrAdd(type, t => new StowTypeMap(t, this));

    public byte[] SerializeDocument<T>(T document) =>
        Guard(typeof(T), () => JsonSerializer.SerializeToUtf8Bytes(document, Options.GetTypeInfo(typeof(T))));

    public JsonElement SerializeDocumentToElement<T>(T document) =>
        Guard(typeof(T), () => JsonSerializer.SerializeToElement(document, Options.GetTypeInfo(typeof(T))));

    /// <summary>
    /// A query or patch value, written exactly as the member it compares with would be (R4.7). An enum the compiler
    /// widened to its number in <c>o.Role == Role.Admin</c> is turned back into the enum first.
    /// </summary>
    public JsonElement SerializeValue(object? value, Type declaredType)
    {
        var type = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
        if (value is not null && type.IsEnum && !type.IsInstanceOfType(value))
        {
            value = Enum.ToObject(type, value);
        }

        return Guard(declaredType, () => JsonSerializer.SerializeToElement(value, Options.GetTypeInfo(declaredType)));
    }

    public T Deserialize<T>(ReadOnlySpan<byte> json)
    {
        try
        {
            return (T)JsonSerializer.Deserialize(json, Options.GetTypeInfo(typeof(T)))!;
        }
        catch (JsonException ex)
        {
            throw new StowProtocolException($"A stored document could not be read as {typeof(T).Name}: {ex.Message}", ex);
        }
    }

    public T Deserialize<T>(JsonElement element)
    {
        try
        {
            return (T)element.Deserialize(Options.GetTypeInfo(typeof(T)))!;
        }
        catch (JsonException ex)
        {
            throw new StowProtocolException($"A stored document could not be read as {typeof(T).Name}: {ex.Message}", ex);
        }
    }

    private static TResult Guard<TResult>(Type type, Func<TResult> write)
    {
        try
        {
            return write();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException
                                   && ex is not StowClientException)
        {
            throw new StowSerializationException($"{type.Name} cannot be written: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// The resolved model of one type (spec 010 design § 1): per C# member, the name it is stored under and its type, read
/// from the serializer's own metadata.
/// </summary>
internal sealed class StowTypeMap
{
    private readonly StowSerializer _serializer;
    private readonly Dictionary<string, StowMember> _members = new(StringComparer.Ordinal);

    public Type Type { get; }

    public StowMember? Id { get; }

    public IReadOnlyCollection<StowMember> Members => _members.Values;

    public StowTypeMap(Type type, StowSerializer serializer)
    {
        Type = type;
        _serializer = serializer;
        var info = serializer.Options.GetTypeInfo(type);
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        var id = IdRules.Find(type);
        foreach (var property in info.Properties)
        {
            if (property.AttributeProvider is not MemberInfo member)
            {
                continue;
            }

            var isId = id is not null && member.Name == id.Name && property.Name == IdRules.WireName;
            var entry = new StowMember(member.Name, property.Name, property.PropertyType, isId);
            _members[member.Name] = entry;
            if (isId)
            {
                Id = entry;
            }
        }
    }

    public bool TryGet(string memberName, out StowMember member) => _members.TryGetValue(memberName, out member!);

    /// <summary>
    /// The wire path of a member chain from this type outwards (<c>o.Address.City</c> → <c>address.city</c>). A member the
    /// serializer does not write (ignored, or not a property it serialises) is refused before anything is sent (R3.3).
    /// </summary>
    public string Path(IReadOnlyList<MemberInfo> chain)
    {
        var map = this;
        var parts = new string[chain.Count];
        for (var i = 0; i < chain.Count; i++)
        {
            if (!map.TryGet(chain[i].Name, out var member))
            {
                throw new NotSupportedException(
                    $"{map.Type.Name}.{chain[i].Name} is not stored (it is ignored, or not a serialised property), so it "
                    + "cannot be queried.");
            }

            parts[i] = member.WireName;
            if (i < chain.Count - 1)
            {
                map = _serializer.Map(member.MemberType);
            }
        }

        return string.Join('.', parts);
    }

    /// <summary>
    /// Refuses a document type with a field that would be stored as <c>id</c>, or as a spelling the server refuses for it
    /// (<c>Id</c>, <c>ID</c>), without being the id (R1.3, R2.3).
    /// </summary>
    public void ValidateDocument()
    {
        foreach (var member in _members.Values)
        {
            if (!member.IsId && string.Equals(member.WireName, IdRules.WireName, StringComparison.OrdinalIgnoreCase))
            {
                throw new StowMappingException(
                    $"{Type.Name}.{member.MemberName} would be stored as '{member.WireName}', which is the id's name. Name it "
                    + "otherwise with [StowField], or make it the id with [StowId] (a Guid or a string).");
            }
        }
    }
}

internal sealed record StowMember(string MemberName, string WireName, Type MemberType, bool IsId);

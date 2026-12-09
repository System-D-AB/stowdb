using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Stow.Client.Serialization;

namespace Stow.Client;

public interface IPatchBuilder<T>
{
    IPatchBuilder<T> Set<TProperty>(Expression<Func<T, TProperty>> property, TProperty value);

    /// <summary>Sets the field stored as <paramref name="fieldName"/>, a wire name used as given.</summary>
    IPatchBuilder<T> Set(string fieldName, object? value);
    IPatchBuilder<T> Remove<TProperty>(Expression<Func<T, TProperty>> property);

    /// <summary>Removes the field stored as <paramref name="fieldName"/>, a wire name used as given.</summary>
    IPatchBuilder<T> Remove(string fieldName);

    /// <summary>Adds each element not already in the array, creating it if absent (V45, spec 050).</summary>
    IPatchBuilder<T> AddToSet<TElement>(Expression<Func<T, IEnumerable<TElement>>> property, params TElement[] elements);
    IPatchBuilder<T> AddToSet(string fieldName, params object[] elements);

    /// <summary>Removes every instance of each element; removing the last leaves an empty array (V45, spec 050).</summary>
    IPatchBuilder<T> RemoveFromSet<TElement>(Expression<Func<T, IEnumerable<TElement>>> property, params TElement[] elements);
    IPatchBuilder<T> RemoveFromSet(string fieldName, params object[] elements);
}

public sealed class PatchRequest
{
    [JsonPropertyName("set")]
    public Dictionary<string, object?> Set { get; } = new();

    [JsonPropertyName("remove")]
    public List<string> Remove { get; } = new();

    [JsonPropertyName("addToSet")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<object>>? AddToSet { get; set; }

    [JsonPropertyName("removeFromSet")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<object>>? RemoveFromSet { get; set; }
}

/// <summary>
/// Builds a <c>PATCH</c>. Field names are the names the document is stored under, read from the same metadata it is
/// written with, and values are written as the member they replace (spec 010 R3.2, R4.7). Patch paths are top-level
/// fields only (V45): a nested member is refused before anything is sent.
/// </summary>
public sealed class PatchBuilder<T> : IPatchBuilder<T>
{
    private readonly PatchRequest _request = new();
    private readonly StowSerializer _serializer;

    public PatchRequest Request => _request;

    internal PatchBuilder(StowSerializer serializer)
    {
        _serializer = serializer;
    }

    public IPatchBuilder<T> Set<TProperty>(Expression<Func<T, TProperty>> property, TProperty value)
    {
        var (name, type) = Field(property);
        return SetValue(name, _serializer.SerializeValue(value, type));
    }

    public IPatchBuilder<T> Set(string fieldName, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        return SetValue(fieldName, _serializer.SerializeValue(value, value?.GetType() ?? typeof(object)));
    }

    public IPatchBuilder<T> Remove<TProperty>(Expression<Func<T, TProperty>> property) => Remove(Field(property).Name);

    public IPatchBuilder<T> Remove(string fieldName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        if (!_request.Remove.Contains(fieldName))
        {
            _request.Remove.Add(fieldName);
        }
        _request.Set.Remove(fieldName);
        return this;
    }

    public IPatchBuilder<T> AddToSet<TElement>(Expression<Func<T, IEnumerable<TElement>>> property, params TElement[] elements) =>
        SetOperation(_request.AddToSet ??= new(), Field(property).Name, elements.Select(e => (object)_serializer.SerializeValue(e, typeof(TElement))));

    public IPatchBuilder<T> AddToSet(string fieldName, params object[] elements) =>
        SetOperation(_request.AddToSet ??= new(), fieldName, Values(elements));

    public IPatchBuilder<T> RemoveFromSet<TElement>(Expression<Func<T, IEnumerable<TElement>>> property, params TElement[] elements) =>
        SetOperation(_request.RemoveFromSet ??= new(), Field(property).Name, elements.Select(e => (object)_serializer.SerializeValue(e, typeof(TElement))));

    public IPatchBuilder<T> RemoveFromSet(string fieldName, params object[] elements) =>
        SetOperation(_request.RemoveFromSet ??= new(), fieldName, Values(elements));

    private IPatchBuilder<T> SetValue(string name, JsonElement value)
    {
        _request.Set[name] = value;
        _request.Remove.Remove(name);
        return this;
    }

    private IEnumerable<object> Values(object[] elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        return elements.Select(e => (object)_serializer.SerializeValue(e, e?.GetType() ?? typeof(object)));
    }

    private IPatchBuilder<T> SetOperation(Dictionary<string, List<object>> operation, string fieldName, IEnumerable<object> elements)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        if (!operation.TryGetValue(fieldName, out var list))
        {
            operation[fieldName] = list = new List<object>();
        }

        list.AddRange(elements);
        return this;
    }

    private (string Name, Type Type) Field<TProperty>(Expression<Func<T, TProperty>> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        var body = property.Body is UnaryExpression { NodeType: ExpressionType.Convert } unary ? unary.Operand : property.Body;
        if (body is not MemberExpression member || member.Expression is not ParameterExpression)
        {
            var parent = body is MemberExpression nested ? FirstMember(nested) : null;
            throw new ArgumentException(
                parent is null
                    ? $"'{property}' must select a property of {typeof(T).Name}."
                    : $"Patch paths are top-level fields (V45): set '{parent}' to its whole new value instead of '{property.Body}'.",
                nameof(property));
        }

        if (!_serializer.Map(typeof(T)).TryGet(member.Member.Name, out var stored))
        {
            throw new ArgumentException(
                $"{typeof(T).Name}.{member.Member.Name} is not stored (it is ignored, or not a serialised property), so it cannot be patched.",
                nameof(property));
        }

        if (stored.IsId)
        {
            throw new ArgumentException($"{typeof(T).Name}.{member.Member.Name} is the id, which never changes.", nameof(property));
        }

        return (stored.WireName, stored.MemberType);
    }

    private static string FirstMember(MemberExpression member)
    {
        var current = member;
        while (current.Expression is MemberExpression outer)
        {
            current = outer;
        }

        return current.Member.Name;
    }
}

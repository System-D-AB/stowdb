using System;
using System.Reflection;

namespace Stow.Client.Mapping;

/// <summary>Reads, fills and checks a document's id property (spec 010 R2).</summary>
public interface IIdAccessor<T>
{
    /// <summary>False for a type with no id property: the server makes its id (R2.5).</summary>
    bool HasIdProperty { get; }

    string? PropertyName { get; }

    /// <summary>The document's id, or null when the type has none or the property is empty.</summary>
    StowId? GetId(T document);

    /// <summary>
    /// Before a write: fills an empty id with a new UUIDv7, refuses one that is not a UUIDv7, and writes a string id back
    /// in its canonical form. Returns the id, or null for a type with no id property.
    /// </summary>
    StowId? Prepare(T document);

    /// <summary>Gives the document the id it is being saved under. Does nothing for a type with no id property.</summary>
    void Assign(T document, StowId id);
}

internal sealed class IdAccessor<T> : IIdAccessor<T>
{
    private readonly PropertyInfo? _property;

    public bool HasIdProperty => _property is not null;
    public string? PropertyName => _property?.Name;

    public IdAccessor()
    {
        _property = IdRules.Find(typeof(T));
    }

    public StowId? GetId(T document)
    {
        if (_property is null)
        {
            return null;
        }

        return _property.GetValue(document) switch
        {
            Guid guid when guid != Guid.Empty => (StowId?)Checked(guid.ToString("N")),
            string text when !string.IsNullOrWhiteSpace(text) => Checked(text),
            _ => null,
        };
    }

    public StowId? Prepare(T document)
    {
        if (_property is null)
        {
            return null;
        }

        var existing = GetId(document);
        if (existing is { } id)
        {
            if (_property.PropertyType == typeof(string) && !Equals(_property.GetValue(document), id.ToString()))
            {
                Set(document, id.ToString());
            }

            return id;
        }

        var made = StowId.New();
        Set(document, _property.PropertyType == typeof(Guid) ? made.AsGuid() : made.ToString());
        return made;
    }

    public void Assign(T document, StowId id)
    {
        if (_property is not null)
        {
            Set(document, _property.PropertyType == typeof(Guid) ? id.AsGuid() : id.ToString());
        }
    }

    private StowId Checked(string value) =>
        StowId.TryParse(value, out var id)
            ? id
            : throw new StowMappingException($"{typeof(T).Name}.{_property!.Name}: {StowId.Refusal(value)}");

    private void Set(T document, object value)
    {
        if (!_property!.CanWrite)
        {
            throw new StowMappingException(
                $"{typeof(T).Name}.{_property.Name} is empty and has no setter, so no id can be given to it. Set it, or add a setter.");
        }

        _property.SetValue(document, value);
    }
}

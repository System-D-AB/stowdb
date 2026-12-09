using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// Spec 011 R3: the body of <c>POST …/indexes</c>, read strictly, as <see cref="QueryParser"/> reads a query. Every key
/// has one spelling and every value one name; an unknown key, kind or type is refused by name, with the closest valid
/// one. Fields are objects. A missing <c>kind</c> is <c>equality</c> and a missing <c>type</c> is <c>string</c>.
/// </summary>
internal static class IndexDeclarationParser
{
    private static readonly string[] TopKeys = ["name", "kind", "direction", "unique", "ignoreCase", "fields"];
    private static readonly string[] FieldKeys = ["path", "type", "isArray", "collation", "ignoreCase"];
    private static readonly string[] Kinds = Enum.GetNames<IndexKind>().Select(k => k.ToLowerInvariant()).ToArray();

    // Requests accept the protocol's lowercase spellings and the PascalCase forms responses publish (STOW-PROTOCOL.md,
    // Index shapes: the casing asymmetry is deliberate until its own decision).
    private static readonly string[] Directions = ["asc", "desc", "ascending", "descending"];

    private const string Example = "{\"name\":\"ix_status\",\"fields\":[{\"path\":\"status\",\"type\":\"string\"}]}";

    public static IndexDeclaration Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidParameterException("The index declaration must be a JSON object.", field: "$", remedy: $"Send, for example, {Example}.");
        }

        RefuseUnknown(root, TopKeys, "");

        var name = root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidParameterException("Index declaration requires a 'name'.", field: "name", remedy: $"Send a declaration with a \"name\", for example {Example}.");
        }

        ReservedNames.Validate(name, "Index name");

        var kind = IndexKind.Equality;
        if (Has(root, "kind", out var kindEl))
        {
            var text = kindEl.ValueKind == JsonValueKind.String ? kindEl.GetString() : kindEl.GetRawText();
            if (text is null || !Enum.TryParse(text, ignoreCase: true, out kind) || !Enum.IsDefined(kind) || int.TryParse(text, out _))
            {
                throw Refused("kind", text, Kinds);
            }
        }

        var direction = SortDirection.Ascending;
        if (Has(root, "direction", out var dirEl))
        {
            var text = dirEl.ValueKind == JsonValueKind.String ? dirEl.GetString()!.ToLowerInvariant() : dirEl.GetRawText();
            direction = text switch
            {
                "asc" or "ascending" => SortDirection.Ascending,
                "desc" or "descending" => SortDirection.Descending,
                _ => throw new InvalidParameterException(
                    $"Index direction '{text}' is not valid. Accepted directions: asc, desc.",
                    field: "direction",
                    remedy: "Declare \"direction\": \"asc\" or \"direction\": \"desc\" — direction is a property of the whole index (V33.1)."),
            };
        }

        var unique = Bool(root, "unique", "unique") ?? false;
        if (unique)
        {
            kind = IndexKind.Unique;
        }

        var ignoreCase = Bool(root, "ignoreCase", "ignoreCase") ?? false;

        if (!root.TryGetProperty("fields", out var fieldsEl) || fieldsEl.ValueKind != JsonValueKind.Array || fieldsEl.GetArrayLength() == 0)
        {
            throw new InvalidParameterException(
                $"Index '{name}' declares no 'fields'.",
                field: "fields",
                remedy: $"Declare 'fields' as a non-empty array of objects, for example {Example}.");
        }

        var fields = new List<IndexFieldDeclaration>();
        var position = 0;
        foreach (var item in fieldsEl.EnumerateArray())
        {
            var at = $"fields[{position++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidParameterException(
                    $"Index '{name}' declares {at} as {item.ValueKind.ToString().ToLowerInvariant()}. A field is an object.",
                    field: "fields",
                    remedy: "Declare each field as an object, for example {\"path\":\"status\",\"type\":\"string\"}.");
            }

            RefuseUnknown(item, FieldKeys, at + ".");

            var path = item.TryGetProperty("path", out var pathEl) && pathEl.ValueKind == JsonValueKind.String ? pathEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidParameterException(
                    $"Index '{name}' declares a field without a 'path'.",
                    field: $"{at}.path",
                    remedy: "Each index field requires a 'path', for example {\"path\":\"status\",\"type\":\"string\"}.");
            }

            var type = IndexFieldTypes.String;
            if (Has(item, "type", out var typeEl))
            {
                var text = typeEl.ValueKind == JsonValueKind.String ? typeEl.GetString() : typeEl.GetRawText();
                if (text is null || Array.IndexOf(IndexFieldTypes.All, text) < 0)
                {
                    throw Refused(path, text, IndexFieldTypes.All, $"'{at}.type' declares the type of '{path}'. An array is declared with \"isArray\": true.");
                }

                type = text;
            }

            string collation = null;
            if (Has(item, "collation", out var collationEl))
            {
                collation = collationEl.ValueKind == JsonValueKind.String
                    ? collationEl.GetString()
                    : throw new InvalidParameterException($"'{at}.collation' must be a string.", field: $"{at}.collation", remedy: "Declare \"BINARY\" or \"FOLD_INVARIANT\".");
            }

            fields.Add(new IndexFieldDeclaration(
                path, type, collation, Bool(item, "isArray", $"{at}.isArray") ?? false, IgnoreCase: Bool(item, "ignoreCase", $"{at}.ignoreCase")));
        }

        return new IndexDeclaration(name, kind, direction, unique, fields, ignoreCase);
    }

    private static void RefuseUnknown(JsonElement element, string[] allowed, string prefix)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowed, property.Name) >= 0)
            {
                continue;
            }

            var suggestion = QueryParser.FindSuggestion(property.Name, allowed);
            throw new InvalidParameterException(
                $"Unknown key '{prefix}{property.Name}' in the index declaration.",
                field: prefix + property.Name,
                remedy: suggestion is not null
                    ? $"Did you mean '{suggestion}'? Accepted keys: {string.Join(", ", allowed)}."
                    : $"Accepted keys: {string.Join(", ", allowed)}.");
        }
    }

    /// <summary>An optional key that is present and not <c>null</c>: <c>null</c> on an optional key means absent.</summary>
    private static bool Has(JsonElement element, string key, out JsonElement value) =>
        element.TryGetProperty(key, out value) && value.ValueKind != JsonValueKind.Null;

    private static bool? Bool(JsonElement element, string key, string field)
    {
        if (!Has(element, key, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidParameterException($"'{field}' must be true or false.", field: field, remedy: $"Send \"{key}\": true or \"{key}\": false."),
        };
    }

    private static InvalidParameterException Refused(string field, string value, string[] accepted, string extra = "")
    {
        var suggestion = value is null ? null : QueryParser.FindSuggestion(value, accepted);
        return new InvalidParameterException(
            $"'{field}' is '{value}', which is not one of: {string.Join(", ", accepted)}.",
            field: field,
            remedy: (suggestion is not null ? $"Did you mean '{suggestion}'? " : "") + $"Declare one of: {string.Join(", ", accepted)}." + (extra.Length > 0 ? " " + extra : ""));
    }
}

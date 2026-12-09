using System;
using System.Collections.Generic;
using Stow.Layout.Encoding;
using Stow.Layout.Writes;

namespace Stow.Layout.Catalog;

/// <summary>
/// 218 R1.5. A key field names where its value lives. <c>.</c> walks objects.
/// A path contains at most one <c>[]</c>. The array flag is per field, because
/// <c>tags</c> is an array with no <c>[]</c> in the path.
/// </summary>
public static class IndexPaths
{
    public readonly record struct Prepared(
        IReadOnlyList<FieldSpec> Key,
        IReadOnlyList<FieldSpec> Covered,
        bool IsArray);

    public static Prepared Prepare(
        string index,
        IReadOnlyList<FieldSpec> key,
        IReadOnlyList<FieldSpec> covered,
        bool indexIsArray)
    {
        var fields = new FieldSpec[key.Count];
        var arrayFields = 0;
        for (var i = 0; i < key.Count; i++)
        {
            var field = Normalize(index, key[i], required: true);
            fields[i] = field;
            if (field.IsArray)
            {
                arrayFields++;
            }
        }

        if (arrayFields > 1)
        {
            throw new MultipleArrayFieldsNotSupportedException(index);
        }

        if (arrayFields == 0 && indexIsArray)
        {
            // v1 declared the array on the index. The array field is the last key field.
            fields[^1] = fields[^1] with { IsArray = true };
            arrayFields = 1;
        }

        var coveredFields = new FieldSpec[covered.Count];
        for (var i = 0; i < covered.Count; i++)
        {
            var field = Normalize(index, covered[i], required: false);
            if (field.IsArray)
            {
                throw new CatalogConflictException(
                    $"index '{index}' covers '{field.Path}', which is an array. Covered values are one payload per entry.");
            }

            coveredFields[i] = field;
        }

        return new Prepared(fields, coveredFields, arrayFields == 1);
    }

    /// <summary>
    /// An old catalogue stored the array flag on the index only. The last key field is the array.
    /// </summary>
    public static FieldSpec[] LegacyArrayField(FieldSpec[] key, bool indexIsArray)
    {
        if (!indexIsArray || key.Length == 0)
        {
            return key;
        }

        foreach (var field in key)
        {
            if (field.IsArray || (field.Path != null && field.Path.Contains("[]", StringComparison.Ordinal)))
            {
                return key;
            }
        }

        var copy = (FieldSpec[])key.Clone();
        copy[^1] = copy[^1] with { IsArray = true };
        return copy;
    }

    private static FieldSpec Normalize(string index, FieldSpec field, bool required)
    {
        if (string.IsNullOrEmpty(field.Path))
        {
            if (required)
            {
                throw new CatalogConflictException($"index '{index}' has a key field with no path.");
            }

            return field;
        }

        Validate(index, field.Path);
        var isArray = field.IsArray || field.Path.Contains("[]", StringComparison.Ordinal);
        return isArray == field.IsArray ? field : field with { IsArray = true };
    }

    private static void Validate(string index, string path)
    {
        var brackets = 0;
        var parts = path.Split('.');
        foreach (var part in parts)
        {
            var name = part;
            if (part.EndsWith("[]", StringComparison.Ordinal))
            {
                brackets++;
                name = part[..^2];
            }

            if (name.Length == 0 || !IsIdentifier(name))
            {
                throw Invalid(index, path);
            }
        }

        if (brackets > 1)
        {
            throw Invalid(index, path);
        }
    }

    private static bool IsIdentifier(string name)
    {
        if (!IsStart(name[0]))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!IsContinue(name[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsStart(char value) =>
        value is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';

    private static bool IsContinue(char value) =>
        IsStart(value) || value is >= '0' and <= '9';

    private static CatalogConflictException Invalid(string index, string path) =>
        new($"index '{index}' path '{path}' is not valid. '.' walks objects and a path contains at most one [].");
}

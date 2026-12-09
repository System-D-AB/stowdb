using System;
using System.Collections.Generic;
using System.Linq;

namespace Stow.Engine;

/// <summary>
/// The rules every index declaration must pass, whichever engine stores it: name, fields, declared types,
/// paths, direction, collation and ignoreCase. Moved here from the current engine (229 F1) so both engines
/// apply one copy. Rules that need the stow_box's existing indexes (duplicate name, one type per path,
/// one fold mode per path) are each engine's.
/// </summary>
public static class IndexDeclarationRules
{
    public static IndexDeclaration Validate(IndexDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);

        if (string.IsNullOrWhiteSpace(declaration.Name))
        {
            throw new InvalidNameException("", "Index name cannot be empty.");
        }

        if (declaration.Name.Length > 63)
        {
            throw new InvalidNameException(declaration.Name, "Index name may be at most 63 characters.");
        }

        if (!ReservedNames.IsAllowed(declaration.Name, out var reason))
        {
            throw new InvalidNameException(declaration.Name, reason);
        }

        if (declaration.Fields == null || declaration.Fields.Count == 0)
        {
            // Spec 038 R1.3 — every refusal carries a remedy.
            throw new InvalidParameterException(
                $"Index '{declaration.Name}' declares no fields.",
                field: "fields",
                remedy: "Declare at least one field, for example {\"name\":\"ix_status\",\"fields\":[{\"path\":\"status\",\"type\":\"string\"}]}.");
        }

        SortDirection? commonDirection = null;
        var normalized = new List<IndexFieldDeclaration>(declaration.Fields.Count);
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);   // spec 011 R1.3: paths are exact
        var stringCount = 0;

        for (int i = 0; i < declaration.Fields.Count; i++)
        {
            var field = declaration.Fields[i];
            if (string.IsNullOrWhiteSpace(field.Path))
            {
                throw new InvalidParameterException(
                    $"Index '{declaration.Name}' declares a field at position {i} with an empty path.",
                    field: $"fields[{i}].path",
                    remedy: $"Each index field requires a non-empty 'path', for example {{\"path\":\"status\",\"type\":\"string\"}}.");
            }

            // Spec 037 R3.5 — the same path twice in one compound is a duplicate column in the
            // index and would emit a duplicate side-table row. Refuse at the boundary.
            if (!seenPaths.Add(field.Path))
            {
                throw new InvalidParameterException(
                    $"Index '{declaration.Name}' declares field '{field.Path}' twice.",
                    field: field.Path,
                    remedy: $"Each path appears at most once in one index. Declare a separate index on '{field.Path}' if a second one is wanted.");
            }

            // Spec 037 R3.3/R4 — validate the declared type once, at the boundary, and store the
            // canonical form. "banana" no longer reaches a slot, nor _queryable.
            var canonicalType = IndexFieldTypes.NormalizeOrThrow(field, declaration.Name);
            field = field with { DeclaredType = canonicalType };

            if (string.Equals(field.Path, "id", StringComparison.Ordinal) &&
                (field.IgnoreCase == true || declaration.IgnoreCase))
            {
                throw new IgnoreCaseTypeException(field.Path);
            }

            if (field.Path.Split(new[] { "[]" }, StringSplitOptions.None).Length > 2 ||
                field.Path.Contains("[][]", StringComparison.Ordinal))
            {
                throw new NestedArrayNotSupportedException(field.Path);
            }

            var fieldDir = field.Direction ?? declaration.Direction;
            if (commonDirection == null)
            {
                commonDirection = fieldDir;
            }
            else if (commonDirection.Value != fieldDir)
            {
                throw new MixedDirectionCompoundIndexException(
                    declaration.Name,
                    $"Field '{field.Path}' specifies {fieldDir} while previous fields specify {commonDirection.Value}. An index has one direction for all its fields.");
            }

            var resolved = ResolveCollation(declaration, field);
            if (IndexCollation.IsFoldInvariant(resolved))
            {
                stringCount++;
            }

            normalized.Add(field with { Collation = resolved, IgnoreCase = IndexCollation.IsFoldInvariant(resolved) });
        }

        if (declaration.IgnoreCase && stringCount == 0
            && !declaration.Fields.Any(f => IndexCollation.IsStringDeclaredType(f.DeclaredType, f.IsArray)))
        {
            throw new IgnoreCaseTypeException(declaration.Fields[0].Path);
        }

        if (declaration.Fields.Count(f => f.IsArray) > 1)
        {
            throw new MultipleArrayFieldsNotSupportedException(declaration.Name);
        }

        return declaration with { Fields = normalized };
    }

    public static string ResolveCollation(IndexDeclaration declaration, IndexFieldDeclaration field)
    {
        var isString = IndexCollation.IsStringDeclaredType(field.DeclaredType, field.IsArray);
        var collationSpecified = !string.IsNullOrWhiteSpace(field.Collation);
        string token = null;
        if (collationSpecified)
        {
            token = IndexCollation.Canonical(field.Collation);
        }

        var flagFold = field.IgnoreCase ?? (declaration.IgnoreCase && isString);
        var ignoreSpecified = field.IgnoreCase.HasValue || (declaration.IgnoreCase && isString);

        if (field.IgnoreCase == true && !isString)
        {
            throw new IgnoreCaseTypeException(field.Path);
        }

        if (collationSpecified && ignoreSpecified)
        {
            var collationFold = IndexCollation.IsFoldInvariant(token);
            if (collationFold != flagFold)
            {
                throw new IgnoreCaseConflictException(
                    field.Path,
                    $"ignoreCase {(flagFold ? "true" : "false")} requires collation {(flagFold ? IndexCollation.FoldInvariant : IndexCollation.Binary)}, but collation is '{token}'.");
            }
        }

        var resolved = collationSpecified
            ? token
            : (flagFold ? IndexCollation.FoldInvariant : IndexCollation.Binary);

        if (IndexCollation.IsFoldInvariant(resolved) && !isString)
        {
            throw new IgnoreCaseTypeException(field.Path);
        }

        return resolved;
    }
}

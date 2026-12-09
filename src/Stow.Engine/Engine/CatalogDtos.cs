using System;
using System.Collections.Generic;

namespace Stow.Engine;

public sealed record DatabaseInfo(string Name, string FilePath);

/// <summary>A stow_box. Every document id in it is a UUIDv7 (spec 010 R1.4): there is no per-stow_box id type.</summary>
public sealed record BoxInfo(
    int Code,
    string Name,
    DateTime CreatedUtc);

public sealed record IndexDeclaration(
    string Name,
    IndexKind Kind,
    SortDirection Direction = SortDirection.Ascending,
    bool Unique = false,
    IReadOnlyList<IndexFieldDeclaration> Fields = null,
    bool IgnoreCase = false);

public sealed record IndexFieldDeclaration(
    string Path,
    string DeclaredType,
    string Collation = null,
    bool IsArray = false,
    SortDirection? Direction = null,
    bool? IgnoreCase = null);

public sealed record IndexInfo(
    int BoxCode,
    short IndexId,
    string Name,
    IndexKind Kind,
    IndexState State,
    SortDirection Direction,
    bool Unique,
    IReadOnlyList<IndexFieldInfo> Fields);

public sealed record IndexFieldInfo(
    short Position,
    string Path,
    string DeclaredType,
    string Collation,
    string Slot,
    bool IsArray);

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using Stow.Client.Admin;
using Stow.Engine;

namespace Stow.Tools;

// Spec 006 design § 3, § 6: what the tool prints, read from the engine's records offline and from the client's records
// online, so both print through one formatter and say the same thing.

public sealed record DatabaseEntryView(string Name, long Bytes, int Files, long Sequence);

public sealed record OmissionView(string Name, string Reason);

public sealed record SetView(
    string Id,
    string? Label,
    string Node,
    DateTimeOffset Started,
    DateTimeOffset Completed,
    IReadOnlyList<DatabaseEntryView> Databases,
    IReadOnlyList<OmissionView> Omitted)
{
    public long Bytes => Databases.Sum(d => d.Bytes);

    public static SetView Of(BackupSet s) => new(
        s.Id, s.Label, s.Node, s.Started, s.Completed,
        s.Databases.Select(d => new DatabaseEntryView(d.Name, d.Bytes, d.Files, d.Sequence)).ToList(),
        s.Omitted.Select(o => new OmissionView(o.Name, o.Reason)).ToList());

    public static SetView Of(BackupSetInfo s) => new(
        s.Id, s.Label, s.Node, s.Started, s.Completed,
        s.Databases.Select(d => new DatabaseEntryView(d.Name, d.Bytes, d.Files, d.Sequence)).ToList(),
        s.Omitted.Select(o => new OmissionView(o.Name, o.Reason)).ToList());
}

public sealed record ListView(IReadOnlyList<SetView> Sets, IReadOnlyList<string> Damaged, bool Stale);

public sealed record DatabaseVerifyView(string Name, bool Ok, string? Problem);

public sealed record VerifyView(string SetId, bool Deep, bool Ok, IReadOnlyList<DatabaseVerifyView> Databases)
{
    public static VerifyView Of(BackupVerification v) =>
        new(v.SetId, v.Deep, v.Ok, v.Databases.Select(d => new DatabaseVerifyView(d.Name, d.Ok, d.Problem)).ToList());

    public static VerifyView Of(BackupVerifyInfo v) =>
        new(v.SetId, v.Deep, v.Ok, v.Databases.Select(d => new DatabaseVerifyView(d.Name, d.Ok, d.Problem)).ToList());
}

public sealed record PurgeView(IReadOnlyList<string> Kept, IReadOnlyList<string> Deleted, int EnginesDeleted, bool DryRun);

public sealed record ServerRestoreView(
    string SetId,
    string DataDirectory,
    string NodeId,
    IReadOnlyList<string> Databases,
    IReadOnlyList<string> UsersWithoutGrants,
    bool DefaultCreated);

public sealed record RestoreCopyView(string SetId, string Database, string As);

public sealed record SwapView(string Database, string With);

public sealed record DropView(string Dropped);

/// <summary>Every document <c>--json</c> writes (playbook § 9: System.Text.Json, source-generated).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(SetView))]
[JsonSerializable(typeof(ListView))]
[JsonSerializable(typeof(VerifyView))]
[JsonSerializable(typeof(PurgeView))]
[JsonSerializable(typeof(ServerRestoreView))]
[JsonSerializable(typeof(RestoreCopyView))]
[JsonSerializable(typeof(SwapView))]
[JsonSerializable(typeof(DropView))]
[JsonSerializable(typeof(ErrorView))]
internal sealed partial class ToolJson : JsonSerializerContext;

/// <summary>A refusal under <c>--json</c>: the exit code, and the message a person would have read.</summary>
public sealed record ErrorView(int Exit, string Error);

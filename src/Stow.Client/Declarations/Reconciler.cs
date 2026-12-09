using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client.Admin;
using Stow.Client.Http;
using Stow.Client.Mapping;

namespace Stow.Client;

/// <summary>
/// An index definition as the server compares it (spec 013 R4.1): uniqueness, direction, the ordered fields, and the
/// kind when the index is not unique (a unique index is published with the kind <c>unique</c>, whatever it was declared
/// as). The server's spellings (<c>Descending</c>, <c>FOLD_INVARIANT</c>) are read as the client's.
/// </summary>
internal sealed record IndexShape(bool Range, bool Unique, bool Descending, IReadOnlyList<(string Path, string Type, bool IsArray, bool Fold)> Fields)
{
    public static IndexShape From(IndexDefinition d) => new(
        d.Kind == "range",
        d.IsUnique,
        d.Direction == "desc",
        d.Fields.Select(f => (f.Path, f.Type, f.IsArray, f.IgnoreCase || d.IgnoreCase)).ToList());

    public static IndexShape From(IndexInfo i) => new(
        i.Kind == IndexKind.Range,
        i.IsUnique,
        i.Direction.StartsWith("desc", StringComparison.OrdinalIgnoreCase),
        i.FieldDetails.OrderBy(f => f.Position).Select(f => (f.Path, f.DeclaredType, f.IsArray,
            f.IgnoreCase || string.Equals(f.Collation, "FOLD_INVARIANT", StringComparison.OrdinalIgnoreCase))).ToList());

    public bool SameAs(IndexShape other) =>
        Unique == other.Unique && Descending == other.Descending && (Unique || Range == other.Range) && Fields.SequenceEqual(other.Fields);

    public override string ToString() =>
        (Unique ? "unique " : "") + (Range && !Unique ? "range " : "") + (Descending ? "desc " : "")
        + "(" + string.Join(", ", Fields.Select(f => $"{f.Path}: {f.Type}{(f.IsArray ? "[]" : "")}{(f.Fold ? " ignoreCase" : "")}")) + ")";
}

/// <summary>
/// Spec 013 R3–R5: reads a database's stow_boxes and indexes, compares them with the model, and makes only the changes
/// R4 allows: creates what is missing, and reports everything else.
/// </summary>
internal sealed class Reconciler(StowHttpTransport transport, string database)
{
    private string Path => $"/v2/dbs/{Uri.EscapeDataString(database)}";

    public async Task<DeclarationReport> RunAsync(IEnumerable<Type> types, DeclareOptions options, CancellationToken ct)
    {
        var desired = Merge(types.Select(t => ModelDeclarations.For(t, transport.Documents)).ToList());
        var items = new List<DeclarationItem>();

        var boxes = await Send(HttpMethod.Get, $"{Path}/boxes", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        if (!boxes.IsSuccess)
        {
            // R4.3: a database is never created by declaring; a missing one is refused, and nothing under it attempted.
            items.Add(new DeclarationItem(database, null, null, DeclarationOutcome.Refused, Error: boxes.Error,
                Message: boxes.Error?.Code == "not_found" ? "The database does not exist; create it with Admin.CreateDatabaseAsync." : null));
            return new DeclarationReport(database, items);
        }

        var existing = StowAdminClient.ReadBoxes(boxes.Value, database).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        var created = new List<(string Box, string Index)>();
        foreach (var box in desired)
        {
            var present = existing.Contains(box.Box);
            if (!present)
            {
                if (options.PlanOnly)
                {
                    items.Add(new DeclarationItem(database, box.Box, null, DeclarationOutcome.Missing));
                    items.AddRange(box.Indexes.Select(i => new DeclarationItem(database, box.Box, i.Name, DeclarationOutcome.Missing, Model: i)));
                    continue;
                }

                var made = await Send(HttpMethod.Post, $"{Path}/boxes", StowRequestKind.Write, new { name = box.Box }, ct: ct).ConfigureAwait(false);
                if (!made.IsSuccess && made.Error?.Code != "already_exists")
                {
                    items.Add(new DeclarationItem(database, box.Box, null, DeclarationOutcome.Refused, Error: made.Error));
                    continue;
                }

                items.Add(new DeclarationItem(database, box.Box, null, made.IsSuccess ? DeclarationOutcome.Created : DeclarationOutcome.Present));
            }
            else
            {
                items.Add(new DeclarationItem(database, box.Box, null, DeclarationOutcome.Present));
            }

            var actual = await IndexesAsync(box.Box, ct).ConfigureAwait(false);
            if (!actual.IsSuccess)
            {
                items.Add(new DeclarationItem(database, box.Box, null, DeclarationOutcome.Refused, Error: actual.Error));
                continue;
            }

            var byName = actual.Value!.ToDictionary(i => i.Name, StringComparer.Ordinal);
            foreach (var index in box.Indexes)
            {
                if (byName.Remove(index.Name, out var server))
                {
                    items.Add(Compare(box.Box, index, server));
                    continue;
                }

                if (options.PlanOnly)
                {
                    items.Add(new DeclarationItem(database, box.Box, index.Name, DeclarationOutcome.Missing, Model: index));
                    continue;
                }

                var result = await Send(HttpMethod.Post, $"{Path}/boxes/{Uri.EscapeDataString(box.Box)}/indexes", StowRequestKind.Write, index, ct: ct).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    items.Add(new DeclarationItem(database, box.Box, index.Name, DeclarationOutcome.Created, Model: index, Server: StowAdminClient.ReadIndex(result.Value)));
                    created.Add((box.Box, index.Name));
                }
                else if (result.Error?.Code == "already_exists")
                {
                    // R3.5: another process declared it a moment ago; read it back and compare.
                    var again = await IndexesAsync(box.Box, ct).ConfigureAwait(false);
                    var theirs = again.IsSuccess ? again.Value!.FirstOrDefault(i => i.Name == index.Name) : null;
                    items.Add(theirs is not null
                        ? Compare(box.Box, index, theirs)
                        : new DeclarationItem(database, box.Box, index.Name, DeclarationOutcome.Refused, Model: index, Error: result.Error));
                }
                else
                {
                    items.Add(new DeclarationItem(database, box.Box, index.Name, DeclarationOutcome.Refused, Model: index, Error: result.Error));
                }
            }

            items.AddRange(byName.Values.Select(i => new DeclarationItem(database, box.Box, i.Name, DeclarationOutcome.Extra, Server: i)));
        }

        if (options.WaitUntilReady && created.Count > 0)
        {
            await WaitAsync(items, created, options.ReadyTimeout, ct).ConfigureAwait(false);
        }

        return new DeclarationReport(database, items);
    }

    /// <summary>
    /// A request whose role refusal (401, 403) is a result, not an exception: declaring reports what the server refused,
    /// with the role it names, and goes on to the next item (spec 013 R7.1).
    /// </summary>
    private async Task<StowResult<JsonElement>> Send(HttpMethod method, string path, StowRequestKind kind, object? body = null, CancellationToken ct = default)
    {
        try
        {
            return await transport.SendAsync<JsonElement>(method, path, kind, body, ct: ct).ConfigureAwait(false);
        }
        catch (StowForbiddenException e)
        {
            return StowResult<JsonElement>.Failure(e.Error);
        }
        catch (StowUnauthenticatedException e)
        {
            return StowResult<JsonElement>.Failure(e.Error);
        }
    }

    private DeclarationItem Compare(string box, IndexDefinition model, IndexInfo server)
    {
        var mine = IndexShape.From(model);
        var theirs = IndexShape.From(server);
        return mine.SameAs(theirs)
            ? new DeclarationItem(database, box, model.Name, DeclarationOutcome.Present, model, server)
            : new DeclarationItem(database, box, model.Name, DeclarationOutcome.Differs, model, server,
                Message: $"the model declares {mine}, the server holds {theirs}. The server holds one definition per name: give the new "
                + "definition a new Name, declare it, then drop this index when the new one is ready (spec 013 R6).");
    }

    private async Task<StowResult<IReadOnlyList<IndexInfo>>> IndexesAsync(string box, CancellationToken ct)
    {
        var res = await Send(HttpMethod.Get, $"{Path}/boxes/{Uri.EscapeDataString(box)}/indexes", StowRequestKind.Read, ct: ct).ConfigureAwait(false);
        return res.IsSuccess
            ? StowResult<IReadOnlyList<IndexInfo>>.Success(StowAdminClient.ReadIndexes(res.Value))
            : StowResult<IReadOnlyList<IndexInfo>>.Failure(res.Error!);
    }

    /// <summary>R5.3: polls until each created index is Ready, or Failed, or the timeout passes, which is reported, not thrown.</summary>
    private async Task WaitAsync(List<DeclarationItem> items, List<(string Box, string Index)> created, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        var pending = created.ToHashSet();
        var delay = TimeSpan.FromMilliseconds(100);
        while (true)
        {
            foreach (var group in pending.GroupBy(p => p.Box).ToList())
            {
                var now = await IndexesAsync(group.Key, ct).ConfigureAwait(false);
                if (!now.IsSuccess)
                {
                    continue;
                }

                foreach (var (box, index) in group)
                {
                    var state = now.Value!.FirstOrDefault(i => i.Name == index)?.State;
                    if (state is IndexState.Ready)
                    {
                        pending.Remove((box, index));
                    }
                    else if (state is IndexState.Failed or null)
                    {
                        pending.Remove((box, index));
                        Replace(items, box, index, $"the index is {(state is null ? "gone" : "Failed")} after its declaration");
                    }
                }
            }

            if (pending.Count == 0)
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                foreach (var (box, index) in pending)
                {
                    Replace(items, box, index, $"not Ready within {timeout}");
                }

                return;
            }

            await Task.Delay(delay, ct).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 2000));
        }
    }

    private static void Replace(List<DeclarationItem> items, string box, string index, string why)
    {
        var at = items.FindIndex(i => i.Box == box && i.Index == index);
        items[at] = items[at] with { Outcome = DeclarationOutcome.NotReady, Message = why };
    }

    /// <summary>Types naming one stow_box add up; one index name with two definitions is refused by name.</summary>
    private static List<DesiredBox> Merge(List<DesiredBox> boxes)
    {
        var merged = new List<DesiredBox>();
        foreach (var group in boxes.GroupBy(b => b.Box, StringComparer.Ordinal))
        {
            var indexes = new Dictionary<string, IndexDefinition>(StringComparer.Ordinal);
            foreach (var index in group.SelectMany(b => b.Indexes))
            {
                if (indexes.TryGetValue(index.Name, out var other) && !IndexShape.From(other).SameAs(IndexShape.From(index)))
                {
                    throw new StowMappingException(
                        $"Two types declare the index '{index.Name}' on '{group.Key}' differently ({string.Join(", ", group.SelectMany(b => b.Types).Select(t => t.Name))}).");
                }

                indexes[index.Name] = index;
            }

            merged.Add(new DesiredBox(group.Key, indexes.Values.ToList(), group.SelectMany(b => b.Types).ToList()));
        }

        return merged;
    }

    /// <summary>Every <c>[Box]</c> type in an assembly, in name order so reports read the same each time.</summary>
    public static IEnumerable<Type> BoxTypes(Assembly assembly) =>
        assembly.GetTypes().Where(t => t.GetCustomAttribute<BoxAttribute>() is not null && !t.IsAbstract).OrderBy(t => t.FullName, StringComparer.Ordinal);
}

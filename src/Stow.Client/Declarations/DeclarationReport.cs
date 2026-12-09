using System;
using System.Collections.Generic;
using System.Linq;
using Stow.Client.Admin;

namespace Stow.Client;

/// <summary>How <see cref="IStowDatabase.DeclareAsync(IEnumerable{Type}, DeclareOptions?, System.Threading.CancellationToken)"/> runs (spec 013 R5).</summary>
public sealed class DeclareOptions
{
    /// <summary>Read and report what the call would do; write nothing. Needs only <c>reader</c> (R5.2).</summary>
    public bool PlanOnly { get; set; }

    /// <summary>Wait until every index the call created is <c>Ready</c> (R5.3).</summary>
    public bool WaitUntilReady { get; set; }

    /// <summary>How long <see cref="WaitUntilReady"/> waits; an index not ready by then is reported <see cref="DeclarationOutcome.NotReady"/>.</summary>
    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>What happened to one stow_box or index the model names, or one the server holds and the model does not (R4).</summary>
public enum DeclarationOutcome
{
    /// <summary>Created by this call.</summary>
    Created,

    /// <summary>Already there, as the model defines it.</summary>
    Present,

    /// <summary>Missing; <see cref="DeclareOptions.PlanOnly"/> would create it.</summary>
    Missing,

    /// <summary>There under this name with another definition; left alone (R6.2).</summary>
    Differs,

    /// <summary>On the server and not in the model; left alone (R4).</summary>
    Extra,

    /// <summary>The server refused it; <see cref="DeclarationItem.Error"/> says why.</summary>
    Refused,

    /// <summary>Created, and not <c>Ready</c> within <see cref="DeclareOptions.ReadyTimeout"/>, or <c>Failed</c>.</summary>
    NotReady,
}

/// <summary>One line of a <see cref="DeclarationReport"/>. <see cref="Index"/> is null for the stow_box itself, and both are null for the database.</summary>
public sealed record DeclarationItem(
    string Database,
    string? Box,
    string? Index,
    DeclarationOutcome Outcome,
    IndexDefinition? Model = null,
    IndexInfo? Server = null,
    StowErrorDetails? Error = null,
    string? Message = null)
{
    public override string ToString()
    {
        var what = Index is not null ? $"index {Box}/{Index}" : Box is not null ? $"stow_box {Box}" : $"database {Database}";
        var why = Error is not null ? $": [{Error.Code}] {Error.Message}" : Message is not null ? $": {Message}" : "";
        return $"{Outcome,-9} {what}{why}";
    }
}

/// <summary>Everything a declaration found and did (spec 013 R5.1).</summary>
public sealed record DeclarationReport(string Database, IReadOnlyList<DeclarationItem> Items)
{
    /// <summary>True when nothing is <c>Missing</c>, <c>Differs</c>, <c>Refused</c> or <c>NotReady</c>. <c>Extra</c> is in agreement.</summary>
    public bool InAgreement => Items.All(i => i.Outcome is DeclarationOutcome.Created or DeclarationOutcome.Present or DeclarationOutcome.Extra);

    public IEnumerable<DeclarationItem> Problems =>
        Items.Where(i => i.Outcome is DeclarationOutcome.Missing or DeclarationOutcome.Differs or DeclarationOutcome.Refused or DeclarationOutcome.NotReady);

    /// <summary>Raises <see cref="StowDeclarationException"/> listing every problem, unless the database agrees with the model (R5.4).</summary>
    public void ThrowIfNotInAgreement()
    {
        if (!InAgreement)
        {
            throw new StowDeclarationException(this);
        }
    }

    public override string ToString() => string.Join(Environment.NewLine, Items.Select(i => i.ToString()));
}

/// <summary>A database does not agree with the model: each <c>Differs</c>, <c>Refused</c>, <c>Missing</c> and <c>NotReady</c> item is listed.</summary>
public sealed class StowDeclarationException : StowClientException
{
    public StowDeclarationException(DeclarationReport report)
        : base($"Database '{report.Database}' does not agree with the model:{Environment.NewLine}{string.Join(Environment.NewLine, report.Problems)}")
    {
        Report = report;
    }

    public DeclarationReport Report { get; }
}

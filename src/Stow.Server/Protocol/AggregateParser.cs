using System;
using System.Collections.Generic;
using System.Text.Json;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>230 R2.2: the <c>_aggregate</c> body. <c>where</c> is the <c>_query</c> grammar, unchanged.</summary>
public static class AggregateParser
{
    private static readonly string[] Operations = ["groupBy", "distinct", "min", "max"];
    private static readonly string[] Allowed = ["where", "groupBy", "distinct", "min", "max"];

    public static AggregateRequest Parse(JsonElement root, AggregateLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new QueryParseException(
                "invalid_parameter",
                "The aggregate body must be a JSON object.",
                "$",
                remedy: "Send a JSON object, e.g. {\"groupBy\": \"status\"}.");
        }

        AggregateOperation? operation = null;
        string? field = null;
        string? operationKey = null;
        foreach (var property in root.EnumerateObject())
        {
            if (Array.IndexOf(Allowed, property.Name) < 0)
            {
                var suggestion = QueryParser.FindSuggestion(property.Name, Allowed);
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Unknown key '{property.Name}' for '_aggregate'.",
                    property.Name,
                    suggestion is not null
                        ? $"Did you mean '{suggestion}'?"
                        : $"'_aggregate' accepts 'where' and exactly one of {string.Join(", ", Operations)}.");
            }

            if (property.NameEquals("where"))
            {
                continue;
            }

            if (operationKey is not null)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"'_aggregate' takes exactly one operation; got '{operationKey}' and '{property.Name}'.",
                    property.Name,
                    "Send one aggregate per request.");
            }

            if (property.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.Value.GetString()))
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"'{property.Name}' must name a field path.",
                    property.Name,
                    $"Send e.g. {{\"{property.Name}\": \"status\"}}.");
            }

            operationKey = property.Name;
            field = property.Value.GetString()!;
            operation = property.Name switch
            {
                "groupBy" => AggregateOperation.GroupBy,
                "distinct" => AggregateOperation.Distinct,
                "min" => AggregateOperation.Min,
                _ => AggregateOperation.Max,
            };
        }

        if (operation is null)
        {
            throw new QueryParseException(
                "invalid_parameter",
                "'_aggregate' needs one operation.",
                "$",
                $"Add one of {string.Join(", ", Operations)}, naming a field.");
        }

        // The where clause goes through the query grammar unchanged: every operator, shorthand and refusal applies.
        Filter? where = null;
        if (root.TryGetProperty("where", out var whereElement) && whereElement.ValueKind != JsonValueKind.Null)
        {
            using var whereOnly = JsonDocument.Parse("{\"where\":" + whereElement.GetRawText() + "}");
            where = QueryParser.Parse(whereOnly.RootElement, QueryParseMode.Count).Where;
        }

        return new AggregateRequest(operation.Value, field!, where, limits);
    }
}

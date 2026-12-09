using System;
using System.Text.Json;

namespace Stow.Client;

/// <summary>
/// Reads the closed vocabularies the server sends (spec 009 R6.4). A value the client does not know raises
/// <see cref="StowProtocolException"/> naming the field and the value; it is never replaced by a default, so a client
/// older than its server fails loudly instead of misreporting a new state as an old one.
/// </summary>
internal static class WireEnum
{
    private static readonly string[] Roles = ["reader", "writer", "owner", "admin"];

    public static TEnum Parse<TEnum>(string? value, string field) where TEnum : struct, Enum =>
        value is not null && Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw Unknown(value, field);

    public static WriteOutcome Outcome(string? value, string field) => value switch
    {
        "created" or "inserted" => WriteOutcome.Inserted,
        "updated" => WriteOutcome.Updated,
        "deleted" => WriteOutcome.Deleted,
        _ => throw Unknown(value, field),
    };

    public static string Role(string? value, string field) =>
        value is not null && Array.IndexOf(Roles, value) >= 0 ? value : throw Unknown(value, field);

    public static string Role(JsonElement value, string field) =>
        value.ValueKind == JsonValueKind.String ? Role(value.GetString(), field) : throw Unknown(value.GetRawText(), field);

    private static StowProtocolException Unknown(string? value, string field) =>
        new($"The server sent '{value}' for {field}, which this client does not know. Update the client to a version that "
            + "matches the server.");
}

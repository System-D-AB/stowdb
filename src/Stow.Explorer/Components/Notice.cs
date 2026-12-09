using Stow.Explorer.Services;

namespace Stow.Explorer.Components;

/// <summary>
/// Spec 007-0 R1.6, R4.2 (Feedback): one notice in <c>#notices</c>. A refusal carries the server's code, message and
/// remedy as sent (V53); the Explorer never writes a remedy of its own.
/// </summary>
public sealed record Notice(NoticeTone Tone, string Title, string? Body = null, string? Code = null, string? Remedy = null, string? LinkHref = null, string? LinkText = null, int Status = 0)
{
    public static Notice Success(string title, string? body = null) => new(NoticeTone.Success, title, body);

    public static Notice Info(string title, string? body = null) => new(NoticeTone.Info, title, body);

    public static Notice Attention(string title, string? body = null) => new(NoticeTone.Attention, title, body);

    /// <summary>The server's refusal, as sent; with no error body, what was attempted and the status, and no remedy.</summary>
    public static Notice Refusal(ErrorEnvelope? error, int status, string what, string? linkHref = null, string? linkText = null)
    {
        if (error is not null && !string.IsNullOrEmpty(error.Message))
        {
            // A refused text `where` says where (015 R3.1): the server's own position and token, shown as sent.
            var body = error.Position is { } at
                ? $"{error.Message} (character {at}{(string.IsNullOrEmpty(error.Token) ? "" : $", near \"{error.Token}\"")})"
                : error.Message;
            return new Notice(NoticeTone.Danger, what, body, error.Code, error.Remedy, linkHref, linkText, status);
        }

        var empty = status > 0 ? $"The server answered {status} with no error body." : "No answer from the server.";
        return new Notice(NoticeTone.Danger, what, empty, null, null, null, null, status);
    }

    /// <summary>Refused before anything was sent (an empty document, invalid JSON): the Explorer's own words, so no code.</summary>
    public static Notice Invalid(string title, string body) => new(NoticeTone.Danger, title, body);
}

public enum NoticeTone
{
    Info,
    Success,
    Attention,
    Danger,
}

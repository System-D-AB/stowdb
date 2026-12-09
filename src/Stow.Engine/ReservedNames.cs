using System;

namespace Stow.Engine;

/// <summary>
/// The reserved-name rule (v2-006 A6, protocol § 1).
///
/// Lives in `Stow.Engine` rather than the server because **the enforcement point is
/// wherever names are created**, which is the catalog. A rule that only the HTTP layer applied
/// would be bypassed by every other path into the catalog.
///
/// **A path segment beginning with `_` belongs to the protocol, and a name beginning with `-` to
/// StowDB's own storage.** A database, stow_box or index may never be named either way.
///
/// This is enforced at creation rather than documented, because the failure it prevents is not
/// visible until somebody creates the colliding name: a stow_box called `_query` would make
/// `/v2/dbs/d/boxes/_query/_query` ambiguous, and by then the stow_box exists and
/// contains data. **A rule enforced at the only moment it is cheap.**
/// </summary>
public static class ReservedNames
{
    /// <summary>The protocol's error code for a refused name.</summary>
    public const string ErrorCode = "name_reserved";

    /// <summary>
    /// True when <paramref name="name"/> may be used for a database, stow_box or index.
    ///
    /// Rejects a leading underscore, and also rejects names that would be ambiguous or
    /// unroutable for reasons the underscore rule does not cover: empty, whitespace-only, or
    /// containing a path separator or a URL-significant character.
    /// </summary>
    public static bool IsAllowed(string name, out string reason)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            reason = "A name may not be empty or whitespace.";
            return false;
        }

        if (name[0] == '_')
        {
            reason = "Names beginning with '_' are reserved by the protocol, which uses that "
                   + "prefix for its own path segments such as '_query' and '_queryable'.";
            return false;
        }

        // 235 R12 (V65.6): '-' names StowDB's own storage (the database '-sys-', the stow_boxes '-meta-', '-users-',
        // '-auth-'). Reserving the whole prefix keeps a user name from ever colliding with an internal one.
        if (name[0] == '-')
        {
            reason = "Names beginning with '-' are reserved for StowDB's own storage, such as '-sys-' and '-meta-'.";
            return false;
        }

        foreach (var c in name)
        {
            // Anything that changes how a path parses is refused here rather than escaped
            // later. Escaping would make the name round-trip through URLs unpredictably.
            if (c is '/' or '\\' or '?' or '#' or '%' or ' ')
            {
                reason = $"A name may not contain '{c}' — it would change how the path parses.";
                return false;
            }

            // '|' separates the segments of a catalog key: `col|{db}|{name}` and
            // `idx|{db}|{box}|{name}`. A name containing one makes the key ambiguous — a
            // stow_box named `a|b` and a database `a` holding a stow_box `b` produce the
            // same bytes. Refused at creation, where it costs an error message rather than a
            // catalogue that reads back as the wrong stow_box.
            if (c == '|')
            {
                reason = "A name may not contain '|' — it separates the segments of a catalog key.";
                return false;
            }
        }

        reason = null;
        return true;
    }

    /// <summary>Throws <see cref="ArgumentException"/> when the name is refused.</summary>
    public static void Validate(string name, string what = "name")
    {
        if (!IsAllowed(name, out var reason))
            throw new ArgumentException($"{what} '{name}' is not allowed. {reason}", nameof(name));
    }
}

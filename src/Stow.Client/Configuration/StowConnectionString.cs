using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Stow.Client;

/// <summary>
/// A StowDB connection string (spec 014 R4): <c>key=value</c> pairs separated by <c>;</c>, for example
/// <c>Server=http://db1:5500;Database=shop;Token=…;Timeout=30;Retries=3</c>. A cluster lists its nodes in <c>Server</c>,
/// by priority and comma-separated, and may set <c>HealthTimeout</c> (seconds, default 3; spec 003 R10). Reads may set
/// <c>ReadFrom</c> (<c>Primary</c> or <c>Any</c>), <c>MaxLag</c> (milliseconds) and <c>ReadOnly</c> (<c>true</c>; spec 004). Keys are matched without regard to case,
/// each has one name, and a bad string is refused naming the key. The token's value never appears in a message or in
/// <see cref="ToString"/>.
/// </summary>
public sealed record StowConnectionString(
    IReadOnlyList<Uri> Servers,
    string? Database,
    string? Token,
    TimeSpan Timeout,
    int Retries,
    TimeSpan HealthTimeout,
    StowReadFrom ReadFrom = StowReadFrom.Primary,
    TimeSpan? MaxLag = null,
    bool ReadOnly = false)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultHealthTimeout = TimeSpan.FromSeconds(3);
    public const int DefaultRetries = 3;

    private static readonly string[] Keys = ["Server", "Database", "Token", "Timeout", "Retries", "HealthTimeout", "ReadFrom", "MaxLag", "ReadOnly"];

    /// <summary>The first node: the server itself, for a roster of one.</summary>
    public Uri Server => Servers[0];

    public static StowConnectionString Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in text.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(segment))
            {
                continue;
            }

            var equals = segment.IndexOf('=');
            var key = (equals < 0 ? segment : segment[..equals]).Trim();
            var name = Array.Find(Keys, k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException(
                    $"The connection string has an unknown key '{key}'. Keys: {string.Join(", ", Keys)}.", nameof(text));
            if (equals < 0)
            {
                throw new ArgumentException($"The connection string's '{name}' has no value; write {name}=….", nameof(text));
            }

            if (!values.TryAdd(name, segment[(equals + 1)..].Trim()))
            {
                throw new ArgumentException($"The connection string gives '{name}' more than once.", nameof(text));
            }
        }

        if (!values.TryGetValue("Server", out var serverText) || serverText.Length == 0)
        {
            throw new ArgumentException("The connection string has no 'Server', for example Server=http://localhost:5500.", nameof(text));
        }

        var servers = new List<Uri>();
        foreach (var item in serverText.Split(','))
        {
            var one = item.Trim();
            if (!Uri.TryCreate(one, UriKind.Absolute, out var server) || server.Scheme is not ("http" or "https"))
            {
                throw new ArgumentException($"The connection string's 'Server' names '{one}', which is not an http or https URL.", nameof(text));
            }

            if (servers.Contains(server))
            {
                throw new ArgumentException($"The connection string's 'Server' names '{one}' more than once.", nameof(text));
            }

            servers.Add(server);
        }

        var health = DefaultHealthTimeout;
        if (values.TryGetValue("HealthTimeout", out var h))
        {
            health = int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out var healthSeconds) && healthSeconds > 0
                ? TimeSpan.FromSeconds(healthSeconds)
                : throw new ArgumentException($"The connection string's 'HealthTimeout' is '{h}'; it is a whole number of seconds, above 0.", nameof(text));
        }

        var timeout = DefaultTimeout;
        if (values.TryGetValue("Timeout", out var t))
        {
            timeout = int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
                ? TimeSpan.FromSeconds(seconds)
                : throw new ArgumentException($"The connection string's 'Timeout' is '{t}'; it is a whole number of seconds, above 0.", nameof(text));
        }

        var retries = DefaultRetries;
        if (values.TryGetValue("Retries", out var r))
        {
            retries = int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                ? n
                : throw new ArgumentException($"The connection string's 'Retries' is '{r}'; it is a whole number, 0 or more.", nameof(text));
        }

        var database = values.TryGetValue("Database", out var d) && d.Length > 0 ? d : null;
        var token = values.TryGetValue("Token", out var k) && k.Length > 0 ? k : null;
        var readFrom = StowReadFrom.Primary;
        if (values.TryGetValue("ReadFrom", out var rf))
        {
            readFrom = Enum.TryParse<StowReadFrom>(rf, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
                ? parsed
                : throw new ArgumentException($"The connection string's 'ReadFrom' is '{rf}'; it is Primary or Any.", nameof(text));
        }

        TimeSpan? maxLag = null;
        if (values.TryGetValue("MaxLag", out var ml))
        {
            maxLag = int.TryParse(ml, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms > 0
                ? TimeSpan.FromMilliseconds(ms)
                : throw new ArgumentException($"The connection string's 'MaxLag' is '{ml}'; it is a whole number of milliseconds, above 0.", nameof(text));
        }

        var readOnly = false;
        if (values.TryGetValue("ReadOnly", out var ro))
        {
            readOnly = bool.TryParse(ro, out var flag)
                ? flag
                : throw new ArgumentException($"The connection string's 'ReadOnly' is '{ro}'; it is true or false.", nameof(text));
        }

        return new StowConnectionString(servers, database, token, timeout, retries, health, readFrom, maxLag, readOnly);
    }

    /// <summary>The connection's options; <see cref="Database"/> is not one of them (spec 014 R1.3).</summary>
    public StowClientOptions ToOptions() => new()
    {
        BaseUrl = Server.ToString(),
        Servers = Servers.Count > 1 ? Servers.Select(s => s.ToString()).ToList() : [],
        HealthTimeout = HealthTimeout,
        ReadFrom = ReadFrom,
        MaxLag = MaxLag,
        ReadOnly = ReadOnly,
        AuthToken = Token,
        Timeout = Timeout,
        MaxRetries = Retries,
    };

    public override string ToString() =>
        $"Server={string.Join(",", Servers)}" + (Database is null ? "" : $";Database={Database}") + (Token is null ? "" : ";Token=***")
        + $";Timeout={(int)Timeout.TotalSeconds};Retries={Retries}"
        + (HealthTimeout == DefaultHealthTimeout ? "" : $";HealthTimeout={(int)HealthTimeout.TotalSeconds}")
        + (ReadFrom == StowReadFrom.Primary ? "" : $";ReadFrom={ReadFrom}")
        + (MaxLag is { } lag ? $";MaxLag={(long)lag.TotalMilliseconds}" : "")
        + (ReadOnly ? ";ReadOnly=true" : "");
}

using System;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Stow.Explorer.Services;

public class ExplorerSession
{
    private const string KeyServerUrl = "stow_server_url";
    private const string KeyToken = "stow_auth_token";
    private const string KeyWhoAmI = "stow_whoami";
    private const string KeyLastActive = "stow_last_active";

    private readonly IHttpContextAccessor _httpContextAccessor;

    public ExplorerSession(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    private ISession? Session => _httpContextAccessor.HttpContext?.Session;

    public bool IsAuthenticated => !string.IsNullOrEmpty(Token) && !string.IsNullOrEmpty(ServerUrl);

    /// <summary>The push identity: the signed-in principal, as <c>ResolveIdentity</c> names it for the stream.</summary>
    public string Principal => WhoAmI?.PrincipalId ?? "explorer";

    public string? ServerUrl
    {
        get => Session?.GetString(KeyServerUrl);
        set
        {
            if (value != null) Session?.SetString(KeyServerUrl, value);
            else Session?.Remove(KeyServerUrl);
        }
    }

    public string? Token
    {
        get => Session?.GetString(KeyToken);
        set
        {
            if (value != null) Session?.SetString(KeyToken, value);
            else Session?.Remove(KeyToken);
        }
    }

    public WhoAmIResponse? WhoAmI
    {
        get
        {
            var json = Session?.GetString(KeyWhoAmI);
            return json != null ? JsonSerializer.Deserialize<WhoAmIResponse>(json) : null;
        }
        set
        {
            if (value != null) Session?.SetString(KeyWhoAmI, JsonSerializer.Serialize(value));
            else Session?.Remove(KeyWhoAmI);
        }
    }

    public DateTimeOffset? LastActive
    {
        get
        {
            var str = Session?.GetString(KeyLastActive);
            return str != null && long.TryParse(str, out var ticks) ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        }
        set
        {
            if (value.HasValue) Session?.SetString(KeyLastActive, value.Value.Ticks.ToString());
            else Session?.Remove(KeyLastActive);
        }
    }

    public void Touch()
    {
        LastActive = DateTimeOffset.UtcNow;
    }

    public void Clear()
    {
        Session?.Clear();
    }
}

public class WhoAmIResponse
{
    [System.Text.Json.Serialization.JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [System.Text.Json.Serialization.JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [System.Text.Json.Serialization.JsonPropertyName("kind")]
    public string Kind { get; set; } = "admin";

    public string PrincipalId => !string.IsNullOrEmpty(Id) ? Id : Name;
    public string Role => !string.IsNullOrEmpty(Kind) ? Kind : "reader";

    [System.Text.Json.Serialization.JsonPropertyName("grants")]
    public Dictionary<string, string> DatabaseRoles { get; set; } = new();

    public string[] Databases => DatabaseRoles != null && DatabaseRoles.Count > 0 ? System.Linq.Enumerable.ToArray(DatabaseRoles.Keys) : new[] { "default" };
}


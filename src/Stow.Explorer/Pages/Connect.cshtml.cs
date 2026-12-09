using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Hosting;
using Stow.Client;
using Stow.Explorer.Services;

namespace Stow.Explorer.Pages;

public class ConnectModel : PageModel
{
    private readonly StowApiClient _client;
    private readonly ExplorerSession _session;

    private readonly IWebHostEnvironment _environment;

    public ConnectModel(StowApiClient client, ExplorerSession session, IWebHostEnvironment environment)
    {
        _client = client;
        _session = session;
        _environment = environment;
    }

    [BindProperty]
    public string ServerUrl { get; set; } = "http://127.0.0.1:5000";

    [BindProperty]
    public string? CredentialId { get; set; }

    [BindProperty]
    public string? Secret { get; set; }

    [BindProperty]
    public string? DirectToken { get; set; }

    public string? ErrorMessage { get; set; }
    public string? Remedy { get; set; }

    /// <summary>True when the form was pre-filled from a local development server.</summary>
    public bool PrefilledFromDevHandoff { get; private set; }

    public async Task<IActionResult> OnGetAsync([FromQuery] bool manual = false)
    {
        if (_session.IsAuthenticated)
        {
            ServerUrl = _session.ServerUrl ?? ServerUrl;
            return Redirect(Stow.Explorer.Shell.Addresses.Server);
        }

        if (_environment.IsDevelopment() && !manual)
        {
            var failure = await DevAutoConnect.TryConnectAsync(_client, _session);
            if (failure is null)
            {
                return Redirect(Stow.Explorer.Shell.Addresses.Server);
            }

            ErrorMessage = failure;
        }

        if (!_environment.IsDevelopment()) return Page();

        var handoff = DevHandoff.Read();
        if (handoff is null) return Page();

        ServerUrl = handoff.ServerUrl;
        DirectToken = handoff.Token;
        PrefilledFromDevHandoff = true;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        string token = "";
        if (!string.IsNullOrWhiteSpace(DirectToken))
        {
            token = DirectToken.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(CredentialId) && !string.IsNullOrWhiteSpace(Secret))
        {
            token = $"stow_{CredentialId.Trim()}_{Secret.Trim()}";
        }
        else
        {
            ErrorMessage = "Please provide either a Credential ID + Secret or a Direct Token.";
            return Page();
        }

        // Test connection with _whoami
        var res = await _client.GetWhoAmIAsync(ServerUrl, token);
        if (!res.IsSuccess)
        {
            if (res.StatusCode == 401 || res.StatusCode == 403)
            {
                ErrorMessage = "Authentication Rejected: The provided credentials could not be verified by the server.";
                Remedy = "Check your Credential ID and Secret or generate a fresh token.";
            }
            else
            {
                ErrorMessage = $"Connection Failed: {res.Error?.Message ?? "Server is unreachable"}";
                Remedy = res.Error?.Remedy ?? "Ensure StowDB server is running and accessible at the specified URL.";
            }
            return Page();
        }

        if (res.Data == null || (res.Data.Databases.Length == 0 && res.Data.Role != "admin"))
        {
            ErrorMessage = "Connected, but no database grants found for this principal.";
            Remedy = "Ask an administrator to grant roles on target databases.";
            return Page();
        }

        // Save in session
        _session.ServerUrl = ServerUrl;
        _session.Token = token;
        _session.WhoAmI = res.Data;
        _session.Touch();

        return Redirect(Stow.Explorer.Shell.Addresses.Server);
    }
}

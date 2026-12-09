using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Hosting;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;

namespace Stow.Explorer.Pages;

public class IndexModel : PageModel
{
    private readonly ExplorerSession _session;
    private readonly StowApiClient _client;
    private readonly IWebHostEnvironment _environment;

    public IndexModel(ExplorerSession session, StowApiClient client, IWebHostEnvironment environment)
    {
        _session = session;
        _client = client;
        _environment = environment;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (_session.IsAuthenticated)
        {
            return Redirect(Addresses.Server);
        }

        if (_environment.IsDevelopment())
        {
            var connected = await DevAutoConnect.TryConnectAsync(_client, _session) is null;
            if (connected)
            {
                return Redirect(Addresses.Server);
            }
        }

        return RedirectToPage("/Connect");
    }
}

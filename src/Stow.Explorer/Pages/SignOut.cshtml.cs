using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Stow.Explorer.Services;

namespace Stow.Explorer.Pages;

public class SignOutModel : PageModel
{
    private readonly ExplorerSession _session;

    public SignOutModel(ExplorerSession session)
    {
        _session = session;
    }

    public IActionResult OnGet() => RedirectToPage("/Connect", new { manual = true });

    public IActionResult OnPost()
    {
        _session.Clear();
        return RedirectToPage("/Connect", new { manual = true });
    }
}

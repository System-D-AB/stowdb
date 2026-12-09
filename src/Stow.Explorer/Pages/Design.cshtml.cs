using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Stow.Explorer.Components;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages;

/// <summary>
/// The gallery (spec 007-0 R5): every component in every state, inside the shell, in Development only. It is where
/// a component is built first and where the hostile fixture (007 design § 6) is rendered through every data component.
/// </summary>
public sealed class DesignModel : ShellPage
{
    private readonly IWebHostEnvironment _environment;

    public DesignModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments, IWebHostEnvironment environment)
        : base(client, session, shell, fragments)
    {
        _environment = environment;
    }

    /// <summary>The hostile document: every character that could break out of text, in values and in a field name.</summary>
    public JsonElement Hostile { get; } = JsonDocument.Parse(
        """
        {
          "id": "019b76daa800769e96f0adbf3a6fb74d",
          "name": "x');console.log('ran');('",
          "<img src=x onerror=alert(1)>": "field name",
          "quote": "it's \"quoted\" & <b>bold</b> </script><script>alert(1)</script>",
          "template": "</template><p>escaped</p>",
          "long": "0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789",
          "nested": { "n": 1, "ok": true, "none": null, "list": [1, "two", { "three": 3 }] }
        }
        """).RootElement;

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!_environment.IsDevelopment()) return NotFound();
        if (!SignedIn) return ToConnect();
        Notices.Add(Notice.Info("Gallery", "Every component, every state. Development only."));
        return await PaneAsync("_DesignPane", "/_design", "Design gallery", signals, status: ["gallery", "nothing was sent"]);
    }
}

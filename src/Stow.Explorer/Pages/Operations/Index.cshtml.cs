using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Stow.Explorer.Services;
using Stow.Explorer.Shell;
using Vaxel;

namespace Stow.Explorer.Pages.Operations;

public sealed class IndexModel : ShellPage
{
    private readonly HealthWatcher _health;

    public IndexModel(StowApiClient client, ExplorerSession session, ShellBuilder shell, IFragmentComposer fragments, HealthWatcher health)
        : base(client, session, shell, fragments)
    {
        _health = health;
    }

    public CapabilitiesResponse? Capabilities { get; private set; }
    public bool Live { get; private set; }
    public bool Ready { get; private set; }

    public async Task<IActionResult> OnGetAsync([FromSignals] ShellSignals signals)
    {
        if (!SignedIn) return ToConnect();
        var ct = HttpContext.RequestAborted;
        var cap = await Client.GetCapabilitiesAsync(ct: ct);
        if (cap.IsSuccess) Capabilities = cap.Data;
        else Refused(cap.Error, cap.StatusCode, "Reading the capabilities");
        Live = (await Client.GetHealthLiveAsync(ct)).IsSuccess;
        Ready = (await Client.GetHealthReadyAsync(ct)).IsSuccess;
        await _health.WatchAsync(Session.Principal, Session.ServerUrl, Session.Token, ct);
        return await PaneAsync("_OperationsPane", Addresses.Operations, "Operations", signals, operations: true);
    }
}

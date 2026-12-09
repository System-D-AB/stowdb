using System;
using Stow.Engine;

namespace Stow.Server.Observability;

/// <summary>
/// Health check probe (R1.1, R1.3, R1.4).
/// In-memory check only; never touches keyspace. Returns &lt; 50ms.
/// </summary>
public sealed class StowHealthCheck
{
    private readonly IStowEngine _engine;
    private readonly EngineMetricsPoller _poller;

    public StowHealthCheck(IStowEngine engine, EngineMetricsPoller poller = null)
    {
        _engine = engine;
        _poller = poller;
    }

    public bool IsHealthy()
    {
        if (_engine == null || !_engine.IsOpen)
            return false;

        if (_poller != null && !_poller.IsHealthy)
            return false;

        return true;
    }
}

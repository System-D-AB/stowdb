using System;
using System.Collections.Generic;
using Stow.Engine;

namespace Stow.Server.Observability;

public sealed record ReadinessResult(
    bool IsReady,
    string Status,
    string Reason = null,
    IReadOnlyList<object> BuildingIndexes = null);

/// <summary>
/// Spec 025: ready when the engine is open. Index-build readiness is spec 027.
/// </summary>
public sealed class StowReadinessCheck
{
    private readonly IStowEngine _engine;
    private readonly StowHealthCheck _healthCheck;

    public StowReadinessCheck(IStowEngine engine, StowHealthCheck healthCheck)
    {
        _engine = engine;
        _healthCheck = healthCheck;
    }

    public ReadinessResult Check()
    {
        if (_healthCheck != null && !_healthCheck.IsHealthy())
        {
            return new ReadinessResult(false, "not_ready", "Database is not open.");
        }

        if (_engine == null || !_engine.IsOpen)
        {
            return new ReadinessResult(false, "not_ready", "Database is not open.");
        }

        return new ReadinessResult(true, "ready");
    }
}

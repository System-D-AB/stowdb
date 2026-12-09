using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;

namespace Stow.Server.Services;

/// <summary>
/// Common base class for Stow background services with lag and liveness reporting (R6.6, E1).
/// All background services expose applied vs current sequence off the V8 spine.
/// </summary>
public abstract class StowBackgroundService : BackgroundService
{
    public abstract string ServiceName { get; }
    public abstract long CurrentSequence { get; }
    public abstract long AppliedSequence { get; }

    /// <summary>
    /// Free off the V8 sequence spine: lag is (CurrentSequence - AppliedSequence) (R6.6).
    /// </summary>
    public virtual long Lag => Math.Max(0, CurrentSequence - AppliedSequence);

    public virtual bool IsHealthy => true;
}

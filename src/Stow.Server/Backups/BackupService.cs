#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stow.Engine;
using Stow.Server.Hosting;

namespace Stow.Server.Backups;

/// <summary>A backup the service started: when it began, and the task that ends with its set, its cancellation or its failure.</summary>
public sealed class BackupRun
{
    internal BackupRun(DateTimeOffset started, CancellationTokenSource cancellation)
    {
        Started = started;
        Cancellation = cancellation;
    }

    public DateTimeOffset Started { get; }

    /// <summary>Ends with the set, or is cancelled when the backup was, or faults with what stopped it.</summary>
    public Task<BackupSet> Completion => CompletionSource.Task;

    internal TaskCompletionSource<BackupSet> CompletionSource { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal CancellationTokenSource Cancellation { get; }
}

/// <summary>How the last backup ended (spec 005 § 5): its set and completion, or the failure's message and time.</summary>
public sealed record BackupOutcome(bool Succeeded, DateTimeOffset At, string? SetId, string? Message);

/// <summary>The backup running now: its start, and the engine's progress.</summary>
public sealed record BackupRunning(DateTimeOffset Started, BackupProgress? Progress);

/// <summary>
/// Spec 005 design § 4: the hosted worker that owns a background backup. The request that asks for one never runs it:
/// it starts it here and either returns at once (<c>202</c>) or waits on <see cref="BackupRun.Completion"/>
/// (<c>?wait=true</c>), and a client that disconnects stops waiting, never the backup. One at a time. The server's
/// shutdown cancels a running backup and waits for it to end, so no set is half-written (R2.7).
/// </summary>
[OperationalHostedService]
public sealed class BackupService : IHostedService
{
    private readonly IStowBackup _backup;
    private readonly ILogger<BackupService> _logger;
    private readonly object _sync = new();
    private BackupRun? _run;
    private BackupOutcome? _last;
    private bool _stopping;

    public BackupService(IStowBackup backup, ILogger<BackupService> logger)
    {
        _backup = backup;
        _logger = logger;
    }

    public IStowBackup Backup => _backup;

    /// <summary>The last backup's outcome, or null when none has ended since the server started.</summary>
    public BackupOutcome? Last
    {
        get
        {
            lock (_sync)
            {
                return _last;
            }
        }
    }

    /// <summary>The backup running now, or null (R2.6).</summary>
    public BackupRunning? Running
    {
        get
        {
            lock (_sync)
            {
                return _run is { } run ? new BackupRunning(run.Started, _backup.Running) : null;
            }
        }
    }

    /// <summary>
    /// Starts a backup (R2.1). A second one while one runs is refused, naming the running backup's start (R2.3).
    /// </summary>
    public BackupRun Begin(string? label)
    {
        BackupRun run;
        CancellationTokenSource cancellation;
        lock (_sync)
        {
            if (_stopping)
            {
                throw new BackupInProgressException("The server is shutting down; no backup was started.");
            }

            if (_run is { } running)
            {
                throw new BackupInProgressException(Describe(running.Started));
            }

            cancellation = new CancellationTokenSource();
            run = new BackupRun(DateTimeOffset.UtcNow, cancellation);
            _run = run;
        }

        // Outside the lock: the engine's call may finish before it returns, and its end takes the lock.
        _ = RunAsync(run, label, cancellation);
        return run;
    }

    /// <summary>Cancels the running backup (R2.8). False when none runs.</summary>
    public bool Cancel()
    {
        lock (_sync)
        {
            if (_run is not { } run)
            {
                return false;
            }

            run.Cancellation.Cancel();
            return true;
        }
    }

    /// <summary>
    /// Runs an operation that needs the backup root's lock. When this server's own backup holds it, the refusal names
    /// when that backup started (R2.3, R3.5); when another process does, the engine's message says so.
    /// </summary>
    public async Task<T> GuardedAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (BackupInProgressException e)
        {
            DateTimeOffset? started;
            lock (_sync)
            {
                started = _run?.Started;
            }

            if (started is { } at)
            {
                throw new BackupInProgressException(Describe(at), e);
            }

            throw;
        }
    }

    private async Task RunAsync(BackupRun run, string? label, CancellationTokenSource cancellation)
    {
        BackupSet? set = null;
        Exception? failure = null;
        var cancelled = false;
        try
        {
            set = await _backup.BackupAsync(label, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception e)
        {
            failure = e;
        }

        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            _last = set is not null
                ? new BackupOutcome(true, set.Completed, set.Id, null)
                : new BackupOutcome(false, now, null, cancelled ? "The backup was cancelled; no set was written." : failure?.Message);
            _run = null;
        }

        cancellation.Dispose();

        // The run is no longer "running" before anyone waiting hears of it, so a client that starts the next backup
        // the moment this one answers is not refused.
        if (set is not null)
        {
            _logger.LogInformation("Backup set {Set} completed ({Databases} databases).", set.Id, set.Databases.Count);
            run.CompletionSource.TrySetResult(set);
        }
        else if (cancelled)
        {
            _logger.LogWarning("The backup started at {Started:o} was cancelled; no set was written.", run.Started);
            run.CompletionSource.TrySetCanceled();
            _ = run.Completion.Exception;
        }
        else
        {
            _logger.LogError(failure, "The backup started at {Started:o} failed; no set was written and earlier sets are untouched.", run.Started);
            run.CompletionSource.TrySetException(failure!);
            _ = run.Completion.Exception;
        }
    }

    private static string Describe(DateTimeOffset started) =>
        $"A backup started at {started:yyyy-MM-ddTHH:mm:ssZ} is running and holds the backup root.";

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        BackupRun? run;
        lock (_sync)
        {
            _stopping = true;
            run = _run;
            run?.Cancellation.Cancel();
        }

        if (run is null)
        {
            return;
        }

        try
        {
            await run.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Cancelled, failed or the host's patience ran out: the backup left no set either way (R2.7).
        }
    }
}

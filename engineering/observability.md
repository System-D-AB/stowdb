# Observability in StowDB

StowDB provides a multi-tier observability architecture built with zero performance overhead on the storage engine.
The routes are defined in [`STOW-PROTOCOL.md`](STOW-PROTOCOL.md); this document describes how they and the metrics
are produced.

---

## 1. Architectural Tiers

```
┌───────────────────────────────────────────────────────────────┐
│ Application Tier (Stow.Server Middleware & Profiler)          │
│ • stow.request.duration_seconds (Histogram)                   │
│ • stow.request.total (Counter)                                │
│ • stow.request.errors_total (Counter)                         │
│ • stow.request.in_flight (UpDownCounter)                      │
│ • Lock-free Slow-Ops ring buffer (1000 items)                 │
└──────────────────────────────┬────────────────────────────────┘
                               │
┌──────────────────────────────▼────────────────────────────────┐
│ System.Diagnostics.Metrics ("Stow")                           │
│ (Standard .NET BCL API — hooks to OTel, Prometheus, counters)  │
└──────────────────────────────▲────────────────────────────────┘
                               │ (5-second async poll)
┌──────────────────────────────┴────────────────────────────────┐
│ Engine Tier (EngineMetricsPoller BackgroundService)           │
│ • SystemD.Crystal StoreStatus: block cache, SST sizes, levels │
│ • Write stop / write slowdown, pending compaction, keys       │
│ • In-memory health and readiness probes                       │
│ • Single-source diagnostic dump (/stats)                      │
└───────────────────────────────────────────────────────────────┘
```

---

## 2. Zero-Overhead Performance Design

1. **Async Background Polling (5s interval)**: `EngineMetricsPoller` reads SystemD.Crystal's `StoreStatus` on a background thread and copies it into the `Stow` meter; it logs a warning when the engine starts to stop or slow writes, and an information line when it lets them go. Request paths never read engine properties. The figures are summed over the databases open at the time.
2. **Zero-Allocation Middleware**: `RequestMetricsMiddleware` uses struct `ValueStopwatch` and stackalloc `TagList` without boxing or heap allocations on the hot path (< 40 ns overhead).
3. **Lock-Free Profiler**: `SlowOpsProfiler` bypasses tracking via single integer comparison (< 5 ns) when request duration is under threshold, writing into a fixed circular buffer `SlowOpEntry[1000]` using `Interlocked` when triggered.
4. **Sub-millisecond Health Probes**: the health and readiness probes inspect in-memory state without touching the keyspace or acquiring storage locks.

---

## 3. Endpoints

| Endpoint | Auth | Purpose |
| :--- | :--- | :--- |
| `GET /health/live` | None | Liveness: the process is up. Never touches the engine, so it stays honest when the engine is wedged. |
| `GET /health/ready` | None | Readiness: `200` when the engine is open and every background service is within tolerance, and, on a cluster node, the node is the primary; `503` with the reason otherwise (`bootstrapping`, `standby`, `fenced`). |
| `GET /stats` | Loopback: None / Remote: Admin | Diagnostic snapshot: uptime, data directory, engine metrics; on a cluster node, `cluster`, as `GET /v2/_cluster` answers; with a backup root, `backup`. |
| `GET /stats/slow` | Loopback: None / Remote: Admin | Circular ring buffer of recent slow operations (newest first; `?limit=` 1–1000, default 100). |

---

## 4. Consuming Metrics

### Using `dotnet-counters`
```bash
dotnet-counters monitor --process-id <PID> --counters Stow
```

### OpenTelemetry Integration
StowDB metrics are registered under `Meter("Stow")`. The storage engine publishes its own instruments under
`Meter("SystemD.Crystal")` (commits, syncs, scans, backups, replication; described in SystemD.Crystal's own
documentation). Listen to both:
```csharp
services.AddOpenTelemetry()
    .WithMetrics(builder => builder
        .AddMeter("Stow")
        .AddMeter("SystemD.Crystal")
        .AddPrometheusExporter()
        .AddOtlpExporter());
```
With `dotnet-counters`: `--counters Stow,SystemD.Crystal`.

### `/stats` engine section

```json
"engine": {
  "open": true,
  "block_cache": { "usage_bytes": 4395, "capacity_bytes": 268435456 },
  "sst_files": { "total_bytes": 117036780, "live_bytes": 85309060 },
  "level_files": [13, 0, 0, 0, 0, 0, 4],
  "memtable_active_bytes": 36864,
  "compaction_pending_bytes": 0,
  "write": { "stopped": false, "delayed_rate_bytes_per_second": 0 },
  "estimated_keys": 2449278
}
```

There is no cache hit ratio: SystemD.Crystal does not measure one. **Known defect (SystemD.Crystal 1.0.0):** the store's
shared block cache is created at `Storage.BlockCacheMb` but never attached to the databases' tables, so data blocks are
cached by the storage engine's own default cache and `block_cache.usage_bytes` stays near zero. `BlockCacheMb` has no
effect on reads until Crystal attaches it.

### `/stats` backup section (spec 005)

Present with a backup root, `null` without one. `running` is the backup running now, or `null`; `last` is how the last
backup since the server started ended, or `null`:

```json
"backup": {
  "running": { "started_at": "2026-11-28T17:42:55Z", "databases_done": 1, "databases_total": 3, "bytes_copied": 1048576 },
  "last": { "succeeded": false, "at": "2026-11-28T17:40:02Z", "set": null, "message": "The backup was cancelled; no set was written." }
}
```

A completed backup is an `Information` log naming the set; a failed one is an `Error` log, and a cancelled one a
`Warning`. SystemD.Crystal's `crystal.backup.*` instruments are on its own meter.

---

### Clusters (spec 003)

On the meter `Stow`: `stow.cluster.role` (0 primary, 1 standby, 2 syncing, 3 fenced) and `stow.cluster.epoch` gauges,
and `stow.cluster.elections`, a counter of `_elect` answers tagged `answer`. SystemD.Crystal's `crystal.replication.*`
instruments (lag in sequences and time, pages and bytes applied, bootstraps, slots by state) are on its own meter.
**Every role change is one `Warning` log** naming the node, the old and new primaries, the epoch and the cause (an
election by a named client, a goodbye, a takeover, a yield, the fence backstop); two primaries at one epoch are
`Critical`; each `_elect` answer is `Debug`.

**Reads (spec 004):** `stow.read.served` and `stow.read.stale_refused` (tagged `node` and `policy`), the
`stow.read.lag` gauge per database, and `stow.cluster.read_mode` (1 any, 0 primary). `GET /v2/_cluster` shows them
under `reads`. The published mode switching to `primary` because no reader keeps up is a `Warning`; an operator's
change is `Information`.

## 5. Critical Operational Alerts

1. **Write Stall (`stow.engine.write.is_stopped == 1`)**:
   * *Critical Alert*: the storage engine has stopped writes due to memtable exhaustion or excessive L0 SST files.
2. **Write Slowdown (`stow.engine.write.delayed_rate > 0` for minutes)**:
   * *Warning*: compaction is behind the write rate; `stow.engine.compaction.pending_bytes` shows by how much.
3. **High Request Error Rate (`stow.request.errors_total`)**:
   * *Warning*: Spike in concurrency conflicts, rate limits, or validation errors.

using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Stow.Server.Observability;

/// <summary>
/// Allocation-free struct stopwatch wrapping Stopwatch.GetTimestamp() (R3.5).
/// </summary>
public readonly struct ValueStopwatch
{
    private static readonly double TimestampToSeconds = 1.0 / Stopwatch.Frequency;
    private static readonly double TimestampToMilliseconds = 1000.0 / Stopwatch.Frequency;
    private readonly long _startTimestamp;

    public bool IsActive => _startTimestamp != 0;

    private ValueStopwatch(long startTimestamp) => _startTimestamp = startTimestamp;

    public static ValueStopwatch StartNew() => new(Stopwatch.GetTimestamp());

    public double ElapsedSeconds => (Stopwatch.GetTimestamp() - _startTimestamp) * TimestampToSeconds;
    public double ElapsedMilliseconds => (Stopwatch.GetTimestamp() - _startTimestamp) * TimestampToMilliseconds;
}

/// <summary>
/// HTTP middleware for per-request latency, throughput, error counters, and slow ops profiling (R3.1, R3.2, R3.3, R3.5).
/// Designed for zero heap allocations on the hot path.
/// </summary>
public sealed class RequestMetricsMiddleware
{
    private readonly RequestDelegate _next;
    private readonly SlowOpsProfiler _profiler;

    public RequestMetricsMiddleware(RequestDelegate next, SlowOpsProfiler profiler = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _profiler = profiler;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var sw = ValueStopwatch.StartNew();
        StowMeter.RequestsInFlight.Add(1);

        string errorCode = null;
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            errorCode = ex.GetType().Name;
            throw;
        }
        finally
        {
            StowMeter.RequestsInFlight.Add(-1);
            var elapsedSeconds = sw.ElapsedSeconds;
            var elapsedMs = sw.ElapsedMilliseconds;
            var statusCode = context.Response.StatusCode;

            var (operation, box, documentId) = ExtractRouteInfo(context);

            var tags = new TagList
            {
                { "operation", operation },
                { "box", box },
                { "status_code", statusCode }
            };

            StowMeter.RequestDuration.Record(elapsedSeconds, tags);
            StowMeter.RequestsTotal.Add(1, tags);

            if (statusCode >= 400 || errorCode != null)
            {
                var errorTags = new TagList
                {
                    { "operation", operation },
                    { "box", box },
                    { "error_code", errorCode ?? $"HTTP_{statusCode}" }
                };
                StowMeter.RequestErrorsTotal.Add(1, errorTags);
            }

            _profiler?.Record(operation, box, documentId, elapsedMs, errorCode, 0);
        }
    }

    private static (string Operation, string Box, string DocumentId) ExtractRouteInfo(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        var method = context.Request.Method;

        var routeValues = context.GetRouteData()?.Values;
        string box = routeValues?.TryGetValue("box", out var cVal) == true ? cVal?.ToString() ?? "none" : "none";
        string docId = routeValues?.TryGetValue("id", out var idVal) == true ? idVal?.ToString() ?? "" : "";

        // Normalize stow_box from path if not routed yet
        if (box == "none")
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (segments[i].Equals("boxes", StringComparison.OrdinalIgnoreCase) && i + 1 < segments.Length)
                {
                    box = segments[i + 1];
                    break;
                }
            }
        }

        string operation;
        if (path.Contains("/_query", StringComparison.OrdinalIgnoreCase)) operation = "query";
        else if (path.Contains("/_count", StringComparison.OrdinalIgnoreCase)) operation = "count";
        else if (path.Contains("/_aggregate", StringComparison.OrdinalIgnoreCase)) operation = "aggregate";
        else if (path.Contains("/_explain", StringComparison.OrdinalIgnoreCase)) operation = "explain";
        else if (path.Contains("/_batch", StringComparison.OrdinalIgnoreCase)) operation = "batch";
        else if (path.Contains("/_backup", StringComparison.OrdinalIgnoreCase)) operation = "backup";
        else if (path.Contains("/_export", StringComparison.OrdinalIgnoreCase)) operation = "export";
        else if (path.Contains("/_import", StringComparison.OrdinalIgnoreCase)) operation = "import";
        else if (path.Contains("/boxes", StringComparison.OrdinalIgnoreCase))
        {
            if (method == "GET") operation = string.IsNullOrEmpty(docId) ? "list" : "get";
            else if (method == "POST") operation = "insert";
            else if (method == "PUT") operation = "save";
            else if (method == "PATCH") operation = "update";
            else if (method == "DELETE") operation = "delete";
            else operation = method.ToLowerInvariant();
        }
        else
        {
            operation = method.ToLowerInvariant();
        }

        return (operation, box, docId);
    }
}

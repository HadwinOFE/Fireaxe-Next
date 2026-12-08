using Serilog;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace FireAxe;

/// <summary>
/// Lightweight stage timing for startup / directory-open diagnostics.
/// Log-only: every stage lands in the existing Serilog file sink as
/// "[Perf] {Stage}: {ElapsedMs} ms". No UI, no behavior change.
/// </summary>
public static class PerformanceLog
{
    private static readonly ConcurrentDictionary<string, long> s_stageElapsedMs = new();
    private static readonly ConcurrentDictionary<string, Stopwatch> s_running = new();

    /// <summary>Measure a synchronous block: using (PerformanceLog.Measure("root-read")) { ... }</summary>
    public static IDisposable Measure(string stage)
    {
        return new Scope(stage);
    }

    /// <summary>Start a stage that ends in another call site (e.g. app-init).</summary>
    public static void Begin(string stage)
    {
        s_running[stage] = Stopwatch.StartNew();
    }

    /// <summary>Finish a stage started with <see cref="Begin"/>; no-op if not running.</summary>
    public static void End(string stage)
    {
        if (s_running.TryRemove(stage, out var stopwatch))
        {
            Record(stage, stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>Record an externally measured stage duration.</summary>
    public static void Record(string stage, long elapsedMs)
    {
        s_stageElapsedMs[stage] = elapsedMs;
        Log.Information("[Perf] {Stage}: {ElapsedMs} ms", stage, elapsedMs);
    }

    private static int s_summaryLogged;

    /// <summary>
    /// One summary line with all recorded stages plus caller-supplied context.
    /// Logged once per process: the summary is a startup diagnostic, and every
    /// later manual check would otherwise repeat it.
    /// </summary>
    public static void LogSummary(string context)
    {
        if (Interlocked.Exchange(ref s_summaryLogged, 1) != 0)
        {
            return;
        }
        var stages = string.Join(", ", s_stageElapsedMs
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}={pair.Value}ms"));
        Log.Information("[Perf] summary ({Context}): {Stages}", context, stages);
    }

    private sealed class Scope : IDisposable
    {
        private readonly string _stage;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private bool _disposed;

        public Scope(string stage)
        {
            _stage = stage;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Record(_stage, _stopwatch.ElapsedMilliseconds);
        }
    }
}

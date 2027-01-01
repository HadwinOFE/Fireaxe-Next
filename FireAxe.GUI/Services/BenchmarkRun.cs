using System.Diagnostics;
using AwAUI.UI;
using FireAxe.AwAUIApp.Views;
using Newtonsoft.Json;
using Kind = FireAxe.ViewModels.AddonNodeListItemViewKind;

namespace FireAxe.AwAUIApp.Services;

// Created only by the opt-in CLI. Each output line is one JSON object.
internal sealed class BenchmarkRun(TextWriter output)
{
    private bool _startup, _scroll, _memory, _completed;
    private int _delay = -1, _soak, _errors, _cycles;
    internal int ExitCode => _completed && _errors == 0 ? 0 : 1;
    internal void RecordError() => Interlocked.Increment(ref _errors);

    internal void Parse(string[] args, ref int i)
    {
        switch (args[i])
        {
            case "--bench-startup": _startup = true; break;
            case "--bench-scroll": _scroll = true; break;
            case "--bench-memory": _memory = true; break;
            case "--auto-exit-ms" or "--bench-soak-seconds":
                var option = args[i];
                if (++i >= args.Length || !int.TryParse(args[i], out int n) || n < 0)
                    throw new ArgumentException($"Invalid {option}");
                if (option == "--auto-exit-ms") _delay = n;
                else if (n > 0) _soak = n;
                else throw new ArgumentException("Expected positive soak duration");
                break;
            default: throw new ArgumentException(args[i]);
        }
    }

    internal void Validate(int count, bool incompatible)
    {
        int modes = (_startup ? 1 : 0) + (_scroll || _memory ? 1 : 0) + (_soak > 0 ? 1 : 0);
        if (modes != 1 || incompatible || !_startup && _delay >= 0 || count > 5000 || count < (_startup ? 0 : 1))
            throw new ArgumentException("Select one offline benchmark with a valid synthetic library. Only startup accepts --auto-exit-ms or an empty library.");
    }

    private void Emit(params (string Key, object Value)[] fields)
    {
        using var line = new StringWriter();
        using var writer = new JsonTextWriter(line);
        writer.WriteStartObject();
        foreach (var (key, value) in fields)
        {
            writer.WritePropertyName(key);
            writer.WriteValue(value);
        }
        writer.WriteEndObject();
        output.WriteLine(line);
        output.Flush();
    }

    private void Sample(string stage, MainAppShell shell, double seconds = 0)
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        Emit(("sample", stage), ("seconds", Math.Round(seconds, 3)), ("PrivateMemorySize64", p.PrivateMemorySize64),
            ("WorkingSet64", p.WorkingSet64), ("ManagedGcHeapBytes", GC.GetTotalMemory(false)), ("HandleCount", p.HandleCount),
            ("realized_rows", shell.RealizedRows), ("cycles", _cycles), ("errors", Volatile.Read(ref _errors)));
    }

    internal async void Start(UIHost host, MainAppShell shell, ToolWindowManager windows, int count, Action<Exception> crash)
    {
        try
        {
            if (shell.ResultCount != count || (count == 0) != (shell.RealizedRows == 0))
                throw new InvalidDataException($"Expected {count} items, got {shell.ResultCount}, realized {shell.RealizedRows}.");
            if (_startup) await Task.Delay(_delay < 0 ? 250 : _delay);
            else if (_soak > 0) await Soak(host, shell, windows);
            else
            {
                await Task.Delay(300);
                if (_memory) Sample("idle", shell);
                if (_scroll)
                {
                    await Sweep(host, shell, Kind.MediumTile);
                    await Sweep(host, shell, Kind.Grid);
                }
                if (_memory)
                {
                    Sample("post-scroll", shell);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    Sample("post-GC", shell);
                }
            }
            _completed = true;
        }
        catch (Exception ex)
        {
            crash(ex);
            Console.Error.WriteLine(ex);
        }
        finally
        {
            Emit(("completed", _completed), ("cycles", _cycles), ("errors", _errors));
            if (host.TopLevel is { } main) main.Close();
            else host.Window.Close();
        }
    }

    private static async Task<long> NextRender(UIHost host)
    {
        var frame = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Done(UIHost h)
        {
            if (h.LastFrame.Rendered) frame.TrySetResult(Stopwatch.GetTimestamp());
        }
        host.FrameCompleted += Done;
        try
        {
            host.RequestFrame();
            return await frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { host.FrameCompleted -= Done; }
    }

    private static void SetView(MainAppShell shell, Kind kind)
    {
        shell.Viewport.Scroller.JumpTo(0, 0);
        shell.State.ViewKind = kind;
        shell.State.NotifyChanged();
    }

    private async Task Sweep(UIHost host, MainAppShell shell, Kind kind)
    {
        const int steps = 240;
        var times = new double[steps];
        SetView(shell, kind);
        await Task.Delay(120); // Allow layout, view change and outstanding thumbnail completions to settle.
        var scroll = shell.Viewport.Scroller;
        double maximum = scroll.MaxOffset.Y;
        if (maximum <= 0) throw new InvalidOperationException($"No scrollable extent in {kind}");
        int high = 0;
        long previous = Stopwatch.GetTimestamp();
        for (int i = 1; i <= steps; i++)
        {
            double fraction = Math.Min(i, steps - i) / (steps / 2d);
            scroll.JumpTo(0, maximum * fraction);
            long now = await NextRender(host);
            times[i - 1] = Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds;
            previous = now;
            high = Math.Max(high, shell.RealizedRows);
            if (Math.Abs(scroll.OffsetY - maximum * fraction) > 1)
                throw new InvalidOperationException($"{kind} failed to scroll to {fraction:P0}.");
        }
        Array.Sort(times);
        double Quantile(double fraction) => Math.Round(times[(int)Math.Ceiling(fraction * steps) - 1], 3);
        Emit(("view", kind.ToString()), ("frames", steps), ("p50_ms", Quantile(.50)), ("p95_ms", Quantile(.95)),
            ("p99_ms", Quantile(.99)), ("dropped_ratio", times.Count(t => t > 1000d / 60) / (double)steps),
            ("realized_rows", high));
    }

    private async Task Soak(UIHost host, MainAppShell shell, ToolWindowManager windows)
    {
        (string Key, Action Open)[] tools =
        [
            ("settings", shell.OpenSettingsWindow), ("problems", shell.OpenProblemListWindow),
            ("conflicts", shell.OpenConflictListWindow), ("dependency-tree", () => shell.OpenDependencyTreeWindow()),
            ("resource-usage", shell.OpenResourceUsage)
        ];
        Kind[] views = [Kind.MediumTile, Kind.LargeTile, Kind.Grid];
        var watch = Stopwatch.StartNew();
        double interval = _soak < 30 ? Math.Max(0.25, _soak / 2d) : 30, next = interval;
        Sample("soak", shell);
        async Task Pause()
        {
            await Task.Delay(50);
            if (watch.Elapsed.TotalSeconds >= next && next < _soak)
            {
                Sample("soak", shell, watch.Elapsed.TotalSeconds);
                next += interval;
            }
        }

        do
        {
            foreach (var kind in views)
            {
                SetView(shell, kind);
                await Pause();
                var scroll = shell.Viewport.Scroller;
                if (scroll.MaxOffset.Y <= 0) throw new InvalidOperationException($"No scrollable extent in {kind}");
                for (int i = 1; i <= 4; i++)
                {
                    scroll.JumpTo(0, scroll.MaxOffset.Y * (i / 4d));
                    await NextRender(host);
                }
            }
            shell.BenchmarkFilter(true);
            var deadline = watch.Elapsed + TimeSpan.FromSeconds(5);
            do { await Pause(); } while (shell.Searching && watch.Elapsed < deadline);
            if (shell.Searching || shell.ResultCount == 0) throw new InvalidOperationException("Search/filter failed.");
            shell.BenchmarkFilter(false);
            await Pause();
            foreach (var (key, open) in tools)
            {
                open();
                var tool = windows.Find(key);
                if (tool is not { IsShown: true, Host: { } child }) throw new InvalidOperationException($"Missing {key}");
                await NextRender(child);
                await Pause();
                tool.Close();
                if (!tool.IsClosed) throw new InvalidOperationException($"Failed to close {key}");
            }
            _cycles++;
        } while (watch.Elapsed.TotalSeconds < _soak && _errors == 0);
        Sample("soak", shell, watch.Elapsed.TotalSeconds);
    }
}

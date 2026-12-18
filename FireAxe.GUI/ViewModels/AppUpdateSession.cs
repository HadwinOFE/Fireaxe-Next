using System;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

// The UI thread owns this session. Only the caller that starts a request reports its result.
internal sealed class AppUpdateSession(Action<bool> showProgress,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private sealed class Request
    {
        public readonly CancellationTokenSource Cancellation = new();
        public ProxyGenerationId Generation;
        public bool Manual;
        public bool Visible;
    }

    private Request? _current;

    public async Task<(AppUpdateCheckResult Result, bool Silent)?> CheckAsync(
        bool silent, Func<CancellationToken, Task<AppUpdateCheckResult>> check, ProxyGenerationId generation = default)
    {
        if (_current is { } old && old.Generation != generation)
        {
            if (old.Visible) showProgress(false);
            _current = null; // Old caller keeps its lease until the response finishes.
        }
        if (_current is { } pending)
        {
            // A manual click adopts a silent startup check, including its final feedback.
            if (!silent && !pending.Manual) _ = ShowWhenSlowAsync(pending);
            return null;
        }

        var request = _current = new Request { Generation = generation };
        using var cancellation = request.Cancellation;
        try
        {
            var task = check(cancellation.Token);
            if (!silent && !task.IsCompleted) _ = ShowWhenSlowAsync(request);
            var result = await task;
            return _current == request ? (result, silent && !request.Manual) : null;
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            // A canceled transport can finish with an I/O error after a retry has already started.
            return null;
        }
        finally
        {
            if (_current == request) Cancel();
        }
    }

    private async Task ShowWhenSlowAsync(Request request)
    {
        request.Manual = true;
        try
        {
            await (delay ?? Task.Delay)(TimeSpan.FromMilliseconds(250), request.Cancellation.Token);
            if (_current != request) return;
            request.Visible = true;
            showProgress(true);
        }
        catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested) { }
    }

    public void Cancel()
    {
        if (_current is not { } request) return;
        _current = null;
        if (request.Visible) showProgress(false);
        request.Cancellation.Cancel();
    }
}

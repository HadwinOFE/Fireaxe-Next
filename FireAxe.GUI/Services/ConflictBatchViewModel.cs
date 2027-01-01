using FireAxe.Resources;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.AwAUIApp.Services;

internal sealed class ConflictBatchViewModel(Action changed) : IDisposable
{
    private IReadOnlyCollection<ConflictFile> _files = [];
    private CancellationTokenSource? _run;
    private readonly int[] _counts = new int[3];
    public bool Running { get; private set; }
    public string? Progress { get; private set { field = value; ProgressChanged?.Invoke(); } }
    internal event Action? ProgressChanged;
    public string? Summary { get; private set; }
    public string[] Filters => [Texts.All, Texts.ConflictCompareDifferent, Texts.ConflictCompareIdentical, Texts.ConflictCompareUnreadable];
    public int Filter
    {
        get;
        set
        {
            field = value;
            foreach (var file in _files) ApplyFilter(file);
            changed();
        }
    }

    private void ApplyFilter(ConflictFile file) => file.Visible = Filter switch
    {
        1 => file.IsDifferent,
        2 => file.IsIdentical,
        3 => file.Status == ConflictContentComparisonStatus.Unreadable,
        _ => true
    };

    public IReadOnlyCollection<ConflictFile> Files => _files;

    public Task ResetAsync(IReadOnlyCollection<ConflictFile> files)
    {
        Cancel();
        foreach (var old in _files) old.Dispose();
        _files = files;
        Array.Clear(_counts);
        Summary = Progress = null;
        foreach (var file in files)
        {
            if (file.Status is { } status) _counts[(int)status]++;
            ApplyFilter(file);
        }
        UpdateSummary();
        return RunAsync(true);
    }

    private void UpdateSummary() => Summary = _counts[0] + _counts[1] + _counts[2] == 0 ? null :
        string.Format(Texts.ConflictBatchSummary, _counts[0], _counts[1], _counts[2]);

    public void Cancel() => _run?.Cancel();
    public Task CheckAllAsync() => Running ? Task.CompletedTask : RunAsync(false);

    private async Task RunAsync(bool cacheOnly)
    {
        Cancel();
        using var run = new CancellationTokenSource();
        _run = run;
        // One sequential consumer shares Core's VpkConflictComparisonCache and VpkConflictContentComparer budget.
        var batch = new VpkConflictBatch();
        int count = 0, total = _files.Count;
        Running = !cacheOnly;
        if (!cacheOnly) Progress = string.Format(Texts.ConflictBatchProgress, 0, total);
        changed();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            foreach (var file in _files)
            {
                if (run.IsCancellationRequested) break;
                if (cacheOnly && file.Status == null && !batch.MayHaveResult(file.File)) continue;
                var previous = file.Status;
                await file.CheckAsync(batch, cacheOnly, run.Token);
                if (run.IsCancellationRequested) break;
                if (previous != file.Status)
                {
                    if (previous.HasValue) _counts[(int)previous.Value]--;
                    if (file.Status is { } status) _counts[(int)status]++;
                    UpdateSummary();
                    ApplyFilter(file);
                }
                if (!cacheOnly) Progress = string.Format(Texts.ConflictBatchProgress, ++count, total);
                if (watch.ElapsedMilliseconds >= 100) { changed(); watch.Restart(); }
            }
        }
        finally
        {
            if (_run == run)
            {
                _run = null;
                Running = false;
                changed();
            }
        }
    }
    public void Dispose()
    {
        Cancel();
        foreach (var file in _files) file.Dispose();
    }
}

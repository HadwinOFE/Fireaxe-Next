using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public sealed class ConflictBatchViewModel : ViewModelBase
{
    private IReadOnlyCollection<ConflictingVpkFileWithAddonsViewModel> _files = [];
    private CancellationTokenSource? _run;
    private readonly int[] _counts = new int[3];
    public bool Running { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? Progress { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? Summary { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string[] Filters { get; } = [Texts.All, Texts.ConflictCompareDifferent, Texts.ConflictCompareIdentical, Texts.ConflictCompareUnreadable];
    public int Filter
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            foreach (var file in _files) ApplyFilter(file);
        }
    }

    private void ApplyFilter(ConflictingVpkFileWithAddonsViewModel file) => file.Visible = Filter switch
    {
        1 => file.IsDifferent,
        2 => file.IsIdentical,
        3 => file.Status == ConflictContentComparisonStatus.Unreadable,
        _ => true
    };

    public Task ResetAsync(IReadOnlyCollection<ConflictingVpkFileWithAddonsViewModel> files)
    {
        Cancel();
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
        var batch = new VpkConflictBatch();
        int count = 0, total = _files.Count;
        Running = !cacheOnly;
        if (!cacheOnly) Progress = string.Format(Texts.ConflictBatchProgress, 0, total);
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
            }
        }
        finally
        {
            if (_run == run)
            {
                _run = null;
                Running = false;
            }
        }
    }
}

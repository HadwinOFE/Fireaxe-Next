using Avalonia.Controls;
using Avalonia;
using Avalonia.Media;
using FireAxe.Resources;
using FireAxe.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FireAxe.Views;

// Lives in the window's status area. Cards are mounted in the explorer only
// while there is free space; both presentations use the same queue and clock.
public partial class ResultNoticeHost : UserControl, Motion.IMotionAware
{
    private readonly ResultNoticeQueue _results = new();
    private readonly Dictionary<ResultNoticeQueue.Entry, ResultNoticeCard> _cards = new();
    private readonly ScaleTransform _statusBar = new();
    private readonly Action<TimeSpan> _frame;
    private Window _owner = null!;
    private AddonNodeExplorerView _explorer = null!;
    private TimeSpan _enter, _exit;
    private TimeSpan? _lastFrame;
    private bool _pendingFrame;
    private int _slots;

    public ResultNoticeHost()
    {
        InitializeComponent();
        _frame = OnFrame;
        PropertyChanged += OnPauseChanged;
        statusTime.RenderTransform = _statusBar;
        dismissStatus.Click += (_, _) =>
        {
            if (_results.Shown > 0) Dismiss(_results[0]);
        };
        undoStatus.Click += (_, _) =>
        {
            if (_results.Shown > 0) Undo(_results[0]);
        };
        retryStatus.Click += (_, _) =>
        {
            if (_results.Shown > 0) Retry(_results[0]);
        };
        detailsStatus.Click += (_, _) =>
        {
            if (_results.Shown > 0) ShowDetails(_results[0]);
        };
    }

    internal void Initialize(Window owner, AddonNodeExplorerView explorer)
    {
        _owner = owner;
        _explorer = explorer;
        explorer.Notices = this;
        _enter = (TimeSpan)owner.FindResource("duration_slow")!;
        _exit = (TimeSpan)owner.FindResource("duration_normal")!;
        Motion.TrackMotionAware(this);
        explorer.ResultHost.LayoutUpdated += (_, _) => RefreshPlacement();
        owner.Activated += (_, _) => ScheduleFrame();
        owner.Deactivated += (_, _) => _lastFrame = null;
    }

    internal void Enqueue(string message, NoticeKind kind = NoticeKind.Success, string? details = null)
    {
        _results.Enqueue(message, kind, details);
        Present();
    }

    internal void ShowExport(string filePath)
    {
        var directory = System.IO.Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(directory)) return;
        _results.Enqueue(Texts.ExportSucceeded, actionLabel: Texts.OpenDirectory,
            open: () => Utils.ShowInFileExplorer(directory, openDir: true));
        Present();
    }

    internal void ShowImport(AddonRoot.ImportResult result)
    {
        var report = new AddonImportResultViewModel(result);
        var kind = report.HasFailure ? NoticeKind.Warning : result.Items.Count == 0 ? NoticeKind.Info : NoticeKind.Success;
        _results.Enqueue(report.Message, kind, open: result.Items.Count == 0 ? null :
            () => new AddonImportResultWindow { DataContext = report }.ShowDialog(_owner));
        Present();
    }

    internal void ShowOperation(NoticeOperation operation, string text, string? details = null, Action? retry = null)
    {
        _results.SetOperation(operation, text, details, retry);
        Present();
    }

    internal void ShowFailure(NoticeOperation operation, string text, string details, ICommand? command)
    {
        ShowOperation(operation, text, details, command is null ? null : () =>
        {
            if (command.CanExecute(null)) command.Execute(null);
        });
    }

    internal void ClearOperation(NoticeOperation operation)
    {
        if (_results.ClearOperation(operation)) Present(snap: true);
    }

    internal void DisableRetry(params ReadOnlySpan<NoticeOperation> operations)
    {
        if (_results.Count == 0) return;
        bool changed = false;
        foreach (var operation in operations) changed |= _results.DisableRetry(operation);
        if (changed) Present();
    }

    internal void Retry(ResultNoticeQueue.Entry entry)
    {
        if (_results.TakeRetry(entry) is not { } retry) return;
        Present();
        retry();
    }

    internal async void ShowDetails(ResultNoticeQueue.Entry entry)
    {
        if (entry.Closing || !_results.IsShown(entry)) return;
        if (entry.Open is { } open)
        {
            open();
            return;
        }
        if (entry.Details is not { } details) return;
        if (entry.Kind == NoticeKind.Warning)
            await CommonMessageBoxes.ShowError(_owner, details, entry.Text);
        else
            await CommonMessageBoxes.ShowInfo(_owner, details, entry.Text);
    }

    internal void ShowRecursive(string message, Action? undo, bool unchanged = false)
    {
        _results.SetRecursive(message, undo, unchanged);
        Present(snap: true);
    }

    internal void ClearRecursive()
    {
        _results.ClearRecursive();
        Present(snap: true);
    }

    internal void Undo(ResultNoticeQueue.Entry entry)
    {
        _results.Undo(entry);
        Present();
    }

    internal async void ShowDeletion(AddonDeletionQueue.Batch batch)
    {
        void OnClosed(object? sender, EventArgs e) => batch.Commit();
        _owner.Closed += OnClosed;
        try { await ShowDeletionAsync(batch); }
        catch (Exception ex)
        {
            batch.Undo();
            Serilog.Log.Error(ex, "Could not complete addon deletion.");
            if (_owner.IsVisible) await CommonMessageBoxes.ShowException(_owner, ex, Texts.DeletingAddons);
        }
        finally { _owner.Closed -= OnClosed; }
    }

    private async Task ShowDeletionAsync(AddonDeletionQueue.Batch batch)
    {
        ResultNoticeQueue.Entry? entry = null;
        if (batch.SupportsUndo)
        {
            string message = batch.Mode == DeletionMode.Permanent
                ? (batch.Count == 1 ? Texts.PendingPermanentItem.FormatNoThrow(batch.FirstName)
                    : Texts.PendingPermanentDeletion.FormatNoThrow(batch.Count, batch.FirstName))
                : RemovedMessage(batch);
            entry = _results.AddDeletion(message, () => batch.Undo(), batch.Commit,
                batch.Mode == DeletionMode.Permanent ? NoticeKind.Warning : NoticeKind.Success);
            Present(snap: true);
        }

        await batch.Decision;
        if (entry is { Closing: false } && _results.Remove(entry)) Present(snap: true);
        var result = await batch.Completion;
        if (!_owner.IsVisible) return;
        if (result.Undone)
            Enqueue(Texts.DeletionCancelled.FormatNoThrow(batch.Count), NoticeKind.Info);
        else if (result.Failures.Count != 0)
        {
            var lines = result.Failures.Select(f => Texts.OperationsProgress_Deletion_OperationFailed
                .FormatNoThrow(f.Path, ObjectExplanationManager.Default.Get(f.Error, ExceptionExplanationScene.Notice)));
            await CommonMessageBoxes.ShowError(_owner,
                Texts.DeletionIncomplete.FormatNoThrow(result.Deleted, result.Skipped, result.Failures.Count)
                + "\n" + string.Join("\n", lines), Texts.DeletingAddons);
        }
        else if (result.Skipped > 0)
            Enqueue(Texts.DeletionChanged.FormatNoThrow(result.Deleted, result.Skipped), NoticeKind.Warning);
        else if (batch.Mode == DeletionMode.Recycle)
            Enqueue(RemovedMessage(batch));
    }

    private static string RemovedMessage(AddonDeletionQueue.Batch batch) => batch.Count == 1
        ? Texts.RemovedItem.FormatNoThrow(batch.FirstName)
        : Texts.PendingDeletion.FormatNoThrow(batch.Count, batch.FirstName);

    internal void Dismiss(ResultNoticeQueue.Entry entry)
    {
        entry.Dismiss();
        Present();
    }

    void Motion.IMotionAware.OnMotionSettingChanged(bool enabled)
    {
        if (!enabled && _results.Count != 0) Present(snap: true);
    }

    internal void RefreshPlacement()
    {
        if (_results.Count == 0) return;
        int slots = _explorer.ResultSlots();
        if (_slots != slots) Present(slots < _slots, slots);
    }

    private void Present(bool snap = false, int? slots = null)
    {
        _slots = slots ?? _explorer.ResultSlots();
        _results.Advance(0, _slots, _owner.IsActive, Motion.IsEnabled,
            _enter.TotalMilliseconds, _exit.TotalMilliseconds);
        SyncControls(snap);
        ScheduleFrame();
    }

    private void ScheduleFrame()
    {
        if (_pendingFrame || _results.Count == 0 || !_owner.IsActive) return;
        _pendingFrame = true;
        _owner.RequestAnimationFrame(_frame);
    }

    private void OnPauseChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsPointerOverProperty || e.Property == IsKeyboardFocusWithinProperty)
            ScheduleFrame();
    }

    private void OnFrame(TimeSpan now)
    {
        _pendingFrame = false;
        if (!_owner.IsActive || _results.Count == 0) return;
        double elapsed = _lastFrame is { } last ? Math.Max(0, (now - last).TotalMilliseconds) : 0;
        _lastFrame = now;
        for (int i = 0; i < _results.Shown; i++)
        {
            var entry = _results[i];
            Control surface = _slots == 0 ? this : _cards[entry];
            entry.Paused = surface.IsPointerOver || surface.IsKeyboardFocusWithin;
        }
        if (_results.Advance(elapsed, _slots, true, Motion.IsEnabled,
            _enter.TotalMilliseconds, _exit.TotalMilliseconds))
            SyncControls(false);
        else
            UpdateTime();
        if (_results.NeedsFrame) ScheduleFrame();
        else _lastFrame = null;
    }

    private void SyncControls(bool snap)
    {
        var host = _explorer.ResultHost;
        foreach (var (entry, card) in _cards)
        {
            if (_slots == 0 || !_results.IsShown(entry))
            {
                host.Children.Remove(card);
                card.PropertyChanged -= OnPauseChanged;
                _cards.Remove(entry);
            }
        }

        IsVisible = _slots == 0 && _results.Shown > 0;
        if (_results.Count == 0)
        {
            _lastFrame = null;
            return;
        }
        if (IsVisible)
        {
            statusMessage.Text = _results[0].Text;
            undoStatus.IsVisible = _results[0].Undo != null;
            retryStatus.IsVisible = _results[0].Retry != null;
            ResultNoticeCard.SetDetailsButton(detailsStatus, _results[0]);
            ResultNoticeCard.ApplyKind(statusContent, _results[0].Kind);
        }
        else
        {
            for (int i = 0; i < _results.Shown; i++)
            {
                var entry = _results[i];
                if (!_cards.TryGetValue(entry, out var card))
                {
                    card = new ResultNoticeCard(entry, this);
                    card.PropertyChanged += OnPauseChanged;
                    _cards.Add(entry, card);
                    host.Children.Add(card);
                }
                if (!entry.Closing) card.SetRetryVisible(entry.Retry != null);
                card.Place(i, entry.Closing, snap, _enter, _exit);
            }
        }
        UpdateTime();
    }

    private void UpdateTime()
    {
        if (IsVisible)
        {
            var entry = _results[0];
            _statusBar.ScaleX = entry.Remaining / entry.Duration;
        }
        else
            foreach (var (entry, card) in _cards) card.UpdateTime(entry);
    }
}

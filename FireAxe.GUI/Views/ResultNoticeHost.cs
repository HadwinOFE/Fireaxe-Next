using Avalonia.Controls;
using Avalonia;
using FireAxe.Resources;
using FireAxe.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FireAxe.Views;

internal sealed class ResultNoticeHost : Motion.IMotionAware
{
    private readonly ResultNoticeQueue _results = new();
    private readonly Dictionary<ResultNoticeQueue.Entry, ResultNoticeCard> _cards = new();
    private readonly Action<TimeSpan> _frame;
    private readonly Window _owner;
    private readonly Canvas _layer;
    private readonly TimeSpan _enter, _exit;
    private TimeSpan? _lastFrame;
    private bool _pendingFrame;
    private int _slots;

    internal ResultNoticeHost(Window owner, Canvas layer)
    {
        _owner = owner;
        _layer = layer;
        _frame = OnFrame;
        _enter = (TimeSpan)owner.FindResource("duration_slow")!;
        _exit = (TimeSpan)owner.FindResource("duration_normal")!;
        Motion.TrackMotionAware(this);
        layer.SizeChanged += (_, _) => RefreshPlacement();
        owner.Activated += (_, _) => ScheduleFrame();
        owner.PropertyChanged += (_, change) =>
        {
            if (change.Property != Visual.IsVisibleProperty) return;
            if (owner.IsVisible) ScheduleFrame();
            else _lastFrame = null;
        };
    }

    internal void Enqueue(string message, NoticeKind kind = NoticeKind.Success, string? details = null)
    {
        _results.Enqueue(message, kind, details);
        Present();
    }

    internal void ShowAutoPush(AutoPushPause reason, string message, MainWindowViewModel main)
    {
        if (reason == AutoPushPause.User)
        {
            _results.Enqueue(message, NoticeKind.Info);
        }
        else if (reason == AutoPushPause.None)
        {
            _results.ClearOperation(NoticeOperation.AutoPushWarning);
            _results.SetOperation(NoticeOperation.AutoPush, message);
        }
        else
        {
            _results.ClearOperation(NoticeOperation.AutoPush);
            bool missing = reason == AutoPushPause.MissingFiles;
            bool manualSync = main.AutoPush.NeedsManualSync && reason != AutoPushPause.InvalidGamePath;
            ICommand open = missing ? main.OpenDownloadListWindowCommand
                : manualSync ? main.PushCommand
                : main.OpenSettingsWindowCommand;
            string actionLabel = missing ? Texts.DownloadList
                : manualSync ? Texts.Push
                : Texts.OpenSettings;
            _results.SetOperation(NoticeOperation.AutoPushWarning, MainWindowViewModel.PauseSummary(reason), message, openDetails: () =>
            {
                if (open.CanExecute(null)) open.Execute(null);
                return Task.CompletedTask;
            }, actionLabel: actionLabel);
        }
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
            async () =>
            {
                try { await new AddonImportResultWindow { DataContext = report }.ShowDialog(_owner); }
                catch (Exception ex) { await CommonMessageBoxes.ReportEventError(_owner, ex); }
            });
        Present();
    }

    internal void ShowOperation(NoticeOperation operation, string text, string? details = null,
        Action? retry = null, Func<Task>? openDetails = null)
    {
        _results.SetOperation(operation, text, details, retry, openDetails);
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
        try { await ShowDetailsAsync(entry); }
        catch (Exception ex) { await CommonMessageBoxes.ReportEventError(_owner, ex); }
    }

    private async Task ShowDetailsAsync(ResultNoticeQueue.Entry entry)
    {
        if (entry.Closing || !_results.IsShown(entry)) return;
        if (entry.OpenDetails is { } openDetails)
        {
            await openDetails();
            return;
        }
        if (entry.Open is { } open)
        {
            open();
            return;
        }
        if (entry.Details is not { } details) return;
        if (entry.Kind == NoticeKind.Warning)
            await CommonMessageBoxes.ShowWarning(_owner, details, entry.Text);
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
            await CommonMessageBoxes.ReportEventError(_owner, ex, Texts.DeletingAddons);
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

    private ResultNoticeQueue.Entry? _update;
    internal bool HasDownload => _update != null;

    internal void ShowDownload(AppUpdateViewModel model, Action view)
    {
        var entry = _update ??= _results.AddUpdate(Texts.ViewUpdate, view);
        entry.Text = model.IsReady ? Texts.UpdateReadyNotice.FormatNoThrow(model.Tag)
            : Texts.UpdateInBackground.FormatNoThrow(model.Tag, model.NoticeProgress);
        entry.Progress = model.IsReady ? 1 : Math.Clamp(model.ProgressPercent / 100, 0, 1);
        entry.Kind = model.IsReady ? NoticeKind.Success : NoticeKind.Info;
        entry.Install = model.IsReady ? model.InstallAsync : null;
        if (!_cards.ContainsKey(entry)) Present();
        else _cards[entry].UpdateDownload(entry);
    }

    internal void ShowDownloadWarning(string text, Action view)
    {
        _results.SetOperation(NoticeOperation.Update, text, text, openDetails: () =>
        {
            view();
            return Task.CompletedTask;
        }, actionLabel: Texts.ViewUpdate);
        Present();
    }

    internal void ClearDownload()
    {
        if (_update == null) return;
        _results.Remove(_update);
        _update = null;
        Present(snap: true);
    }

    internal void Dismiss(ResultNoticeQueue.Entry entry)
    {
        if (!entry.CanDismiss) return;
        entry.Dismiss();
        Present();
    }

    void Motion.IMotionAware.OnMotionSettingChanged(bool enabled)
    {
        if (!enabled && _results.Count != 0) Present(snap: true);
    }

    private void RefreshPlacement()
    {
        if (_results.Count == 0) return;
        int slots = ResultNoticeQueue.Slots(_layer.Bounds.Height);
        if (_slots != slots) Present(slots < _slots, slots);
    }

    private void Present(bool snap = false, int? slots = null)
    {
        _slots = slots ?? ResultNoticeQueue.Slots(_layer.Bounds.Height);
        _results.Advance(0, _slots, active: true, Motion.IsEnabled,
            _enter.TotalMilliseconds, _exit.TotalMilliseconds);
        SyncControls(snap);
        ScheduleFrame();
    }

    private void ScheduleFrame()
    {
        if (_pendingFrame || _results.Count == 0 || !_owner.IsVisible) return;
        _pendingFrame = true;
        _owner.RequestAnimationFrame(_frame);
    }

    private void OnPauseChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Control.IsPointerOverProperty || e.Property == Control.IsKeyboardFocusWithinProperty)
            ScheduleFrame();
    }

    private void OnFrame(TimeSpan now)
    {
        _pendingFrame = false;
        if (!_owner.IsVisible || _results.Count == 0) return;
        double elapsed = _lastFrame is { } last ? Math.Max(0, (now - last).TotalMilliseconds) : 0;
        _lastFrame = now;
        for (int i = 0; i < _results.Shown; i++)
        {
            var entry = _results[i];
            Control surface = _cards[entry];
            entry.Paused = surface.IsPointerOver || surface.IsKeyboardFocusWithin;
        }
        if (_results.Advance(elapsed, _slots, active: true, Motion.IsEnabled,
            _enter.TotalMilliseconds, _exit.TotalMilliseconds))
            SyncControls(false);
        else
            UpdateTime();
        if (_results.NeedsFrame) ScheduleFrame();
        else _lastFrame = null;
    }

    private void SyncControls(bool snap)
    {
        foreach (var (entry, card) in _cards)
        {
            if (!_results.IsShown(entry))
            {
                _layer.Children.Remove(card);
                card.PropertyChanged -= OnPauseChanged;
                _cards.Remove(entry);
            }
        }

        if (_results.Count == 0)
        {
            _lastFrame = null;
            return;
        }
        for (int i = 0; i < _results.Shown; i++)
        {
            var entry = _results[i];
            if (!_cards.TryGetValue(entry, out var card))
            {
                card = new ResultNoticeCard(entry, this);
                card.PropertyChanged += OnPauseChanged;
                _cards.Add(entry, card);
                _layer.Children.Add(card);
            }
            if (entry.IsPersistent) card.UpdateDownload(entry);
            else if (entry.Operation == NoticeOperation.AutoPush) card.UpdateMessage(entry);
            if (!entry.Closing) card.SetRetryVisible(entry.Retry != null);
            card.Place(i, entry.Closing, snap, _enter, _exit);
        }
        UpdateTime();
    }

    private void UpdateTime()
    {
        foreach (var (entry, card) in _cards) card.UpdateTime(entry);
    }
}

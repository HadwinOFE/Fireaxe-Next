using System.ComponentModel;
using System.Collections.Specialized;
using AwAUI;
using FireAxe.Views;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell
{
    private readonly DeploymentGate _deployments = new();
    private readonly AutoPushCoordinator _autoPush;
    private bool _treeDirty, _pushKeyDown;
    private DateTime? LastPushDateTime { get; set; }
    internal AutoPushCoordinator AutoPush => _autoPush;
    internal int PushRequests { get; private set; }

    private void RootChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AddonRoot.GamePath)) Post(() => { RefreshGamePath(); Invalidate(); });
        if (e.PropertyName is nameof(AddonRoot.ProblemCount) or nameof(AddonRoot.CheckTask))
            Post(() => { Viewport.Refresh(); Invalidate(); });
    }

    private void AttachPlan()
    {
        var root = _session.Library;
        RefreshGamePath();
        var current = root.ComputeEffectivePushPlanSignature();
        _pushedPlanSignature = root.TryComputeInstalledGamePushPlanSignature() ?? current;
        _errorPlanSignature = null;
        LastPushDateTime = null;
        WatchPlan(root);
        RefreshPushSnapshot();
        _autoPush.Attach(root, _session.Imports, _state.AutoPushMode, _state.AutoPushDelay);
        UpdateAutoPush();
    }

    private enum PushState { Synced, Dirty, Pushing, Error }

    private PushState _pushState;
    private string? _pushedPlanSignature;
    private string? _errorPlanSignature;
    private readonly HashSet<AddonNode> _watchedNodes = [];
    private readonly HashSet<INotifyCollectionChanged> _watchedCollections = [];
    private bool _planRefreshQueued;
    private bool _treeChanged;

    public bool IsPushDirty => _pushState == PushState.Dirty;
    public bool IsPushing => _pushState == PushState.Pushing;
    public bool IsPushError => IsAutoPushMode ? IsAutoPushError : _pushState == PushState.Error;
    public bool HasPushSnapshot { get; private set; }
    public bool CanRollbackPush => !IsAutoPushMode && HasPushSnapshot && !IsPushing && !_closed && !_disposed;

    private void RefreshPushSnapshot()
    {
        HasPushSnapshot = _session.Root?.TryGetLastPushSnapshot() != null;
    }

    private void SetPushState(PushState state)
    {
        if (_pushState == state) return;
        _pushState = state;
        if (!_disposed) Invalidate();
    }

    private AddonRoot? _watchedRoot;

    private void WatchPlan(AddonRoot root)
    {
        _watchedRoot = root;
        root.PropertyChanged += RootChanged;
        root.DescendantNodeCreated += OnPlanNodeCreated;
        root.DescendantNodeDestroyed += OnPlanNodeChanged;
        if (root.Nodes is INotifyCollectionChanged rootNodes && _watchedCollections.Add(rootNodes))
            rootNodes.CollectionChanged += OnPlanTreeChanged;
        foreach (var node in root.GetDescendants()) WatchNode(node);
    }

    private void StopWatchingPlan()
    {
        if (_watchedRoot is { } root)
        {
            root.PropertyChanged -= RootChanged;
            root.DescendantNodeCreated -= OnPlanNodeCreated;
            root.DescendantNodeDestroyed -= OnPlanNodeChanged;
            _watchedRoot = null;
        }
        foreach (var node in _watchedNodes) node.PropertyChanged -= OnPlanPropertyChanged;
        foreach (var nodes in _watchedCollections) nodes.CollectionChanged -= OnPlanTreeChanged;
        _watchedCollections.Clear();
        _watchedNodes.Clear();
        _treeChanged = false;
    }

    private void OnPlanTreeChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPlanNodeChanged(null);

    private void WatchNode(AddonNode node)
    {
        if (_watchedNodes.Add(node))
        {
            node.PropertyChanged += OnPlanPropertyChanged;
        }
        if (node is IAddonNodeContainer group && group.Nodes is INotifyCollectionChanged nodes && _watchedCollections.Add(nodes))
        {
            nodes.CollectionChanged += OnPlanTreeChanged;
        }
    }

    private void OnPlanNodeCreated(AddonNode node)
    {
        WatchNode(node);
        OnPlanNodeChanged(node);
    }

    private void OnPlanNodeChanged(AddonNode? node)
    {
        _autoPush.Observe(node, null);
        _treeChanged = _treeDirty = true;
        QueuePlanRefresh();
    }

    private void OnPlanPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AddonNode.IsEnabled) or nameof(AddonNode.IsEnabledInHierarchy)
            or nameof(AddonNode.Priority) or nameof(AddonNode.FullFilePath)
            or nameof(AddonNode.PriorityInHierarchy) or nameof(AddonNode.IsPendingDeletion)
            or nameof(AddonNode.Name) or nameof(AddonNode.FileSize) or nameof(VpkAddon.VpkFilePath)
            or nameof(RefAddonNode.SourceAddonId) or nameof(RefAddonNode.ActualSourceAddon)
            or nameof(WorkshopVpkAddon.PublishedFileId))
        {
            _autoPush.Observe(sender as AddonNode, e.PropertyName);
            QueuePlanRefresh();
        }
    }

    // Coalesce cascading enable changes and collection moves into one traversal per UI batch.
    private void QueuePlanRefresh()
    {
        if (_planRefreshQueued) return;
        _planRefreshQueued = true;
        Post(() =>
        {
            _planRefreshQueued = false;
            if (_closed || _leaving) return;
            var root = _session.Library;
            if (_treeChanged)
            {
                StopWatchingPlan();
                WatchPlan(root);
            }
            if (!IsPushing && !IsAutoPushMode) ReconcilePlan(root.ComputeEffectivePushPlanSignature());
            if (_treeDirty) { _treeDirty = false; Refresh(); }
            else { Viewport.Refresh(); Invalidate(); }
        });
    }

    private void ReconcilePlan(string current)
    {
        if (current != _errorPlanSignature) _errorPlanSignature = null;
        SetPushState(_errorPlanSignature != null ? PushState.Error :
            current == _pushedPlanSignature ? PushState.Synced : PushState.Dirty);
    }


    public string PushSideName => IsAutoPushMode ? AutoPushAction : Texts.PushRollbackTip;
    public string PushSideHint => IsAutoPushMode ? AutoPushActionHint : Texts.PushRollbackTip;
    public bool IsAutoPushMode => _autoPush.IsAutomatic;
    public bool CanToggleAutoPushPause => _autoPush.Enabled && !_closed;
    public bool CanPreviewDeployment => (!IsAutoPushMode || _autoPush.NeedsManualSync) && !_closed && !_disposed;
    public bool IsAutoPushPaused => _autoPush.Paused;
    public bool IsAutoPushError => _autoPush.Pause is AutoPushPause.PushFailed or AutoPushPause.RecoveryRequired
        or AutoPushPause.Restored or AutoPushPause.PermissionRequired;
    public bool IsAutoPushWarning => IsAutoPushPaused && !IsAutoPushError && _autoPush.Pause != AutoPushPause.User;
    public bool AnimateAutoPush => CanToggleAutoPushPause && !IsAutoPushPaused;
    public bool UseAutoPushColor => IsAutoPushMode && !_autoPush.IsCommitting && !IsAutoPushError
        && !(_autoPush.Pause == AutoPushPause.User && _autoPush.Pending);
    public string DeploymentToolTip => IsAutoPushMode && !_autoPush.NeedsManualSync ? Texts.AutoPushNoPreview : Texts.DeploymentTitle;
    public string AutoPushAction => IsAutoPushPaused ? Texts.AutoPushResumeAction : Texts.AutoPushPauseAction;
    public string AutoPushActionHint => Texts.AutoPushActionHint.FormatNoThrow(AutoPushAction,
        IsAutoPushPaused ? AutoPushStatus : Texts.AutoPushManualHelp);
    public string PushShortcutHelp => IsAutoPushMode ? Texts.AutoPushShortcut : Texts.PushTip;
    public string PushToolTip => IsAutoPushMode && (IsAutoPushWarning || IsAutoPushError)
        ? PauseText(_autoPush.Pause) : PushShortcutHelp;
    public string PushActionName => IsAutoPushMode && !_autoPush.NeedsManualSync ? Texts.AutoPushNow : Texts.Push;
    public string AutoPushStatus => _autoPush.Phase == AutoPushPhase.Finishing ? Texts.AutoPushFinishing
        : _autoPush.IsCommitting ? IsAutoPushPaused ? Texts.AutoPushPausedWorking : Texts.AutoPushWorking
        : IsAutoPushPaused ? PauseSummary(_autoPush.Pause)
        : _autoPush.Pending ? Texts.AutoPushWaiting
        : _autoPush.Phase == AutoPushPhase.Preflight ? Texts.AutoPushChecking
        : _autoPush.Verified ? Texts.AutoPushStatus.FormatNoThrow(Texts.AutoPushSynced) : Texts.AutoPush;
    public string AutoPushStatusWithTime => LastPushDateTime is { } time
        ? Texts.AutoPushWithTime.FormatNoThrow(AutoPushStatus, time) : AutoPushStatus;

    internal static string PauseSummary(AutoPushPause reason) => reason switch
    {
        AutoPushPause.PendingChanges => Texts.AutoPushOtherStatus,
        AutoPushPause.PermissionRequired => Texts.AutoPushPermissionStatus,
        AutoPushPause.RecoveryRequired => Texts.AutoPushRecoveryStatus,
        AutoPushPause.ExternalDrift => Texts.AutoPushChangedStatus,
        AutoPushPause.InspectionUnavailable => Texts.AutoPushInspectionStatus,
        AutoPushPause.SourceBusy => Texts.AutoPushBusyStatus,
        AutoPushPause.Restored => Texts.AutoPushRestoredStatus,
        _ => PauseText(reason)
    };

    private static string PauseText(AutoPushPause reason) => reason switch
    {
        AutoPushPause.User => Texts.AutoPushPaused,
        AutoPushPause.PendingChanges => Texts.AutoPushOtherChanges,
        AutoPushPause.MissingFiles => Texts.AutoPushMissing,
        AutoPushPause.ExternalDrift => Texts.AutoPushExternal,
        AutoPushPause.InvalidGamePath => Texts.AutoPushInvalidGame,
        AutoPushPause.PermissionRequired => Texts.AutoPushPermission,
        AutoPushPause.InspectionUnavailable => Texts.AutoPushInspection,
        AutoPushPause.SourceBusy => Texts.AutoPushSourcesBusy,
        AutoPushPause.Restored => Texts.AutoPushRestored,
        AutoPushPause.RecoveryRequired => Texts.AutoPushRecovery,
        _ => Texts.AutoPushFailed
    };


    private NoticeService.Notice? _autoWarning;
    internal SyncIconMotion SyncMotion { get; } = new(TimeProvider.System);
    private readonly Ref<Element> _syncIcon = new();
    private IDisposable? _syncFrame;
    private bool _active, _minimized;

    private void Activated(bool active) { _active = active; UpdateSyncMotion(); }
    private void WindowStateChanged(WindowState state) { _minimized = state == WindowState.Minimized; UpdateSyncMotion(); }

    private void UpdateSyncMotion()
    {
        if (!_disposed && _active && !_minimized && _state.Animations && AnimateAutoPush)
        {
            SyncMotion.Start(IsPushing);
            _syncFrame ??= Root!.Clock!.ScheduleFrame(AdvanceSyncIcon);
            return;
        }
        SyncMotion.Stop();
        _syncFrame?.Dispose();
        _syncFrame = null;
        if (!_disposed && (!_state.Animations || !AnimateAutoPush)) _syncIcon.Current?.ClearVisualOverride();
    }

    private void AdvanceSyncIcon()
    {
        if (!SyncMotion.IsRunning) return;
        SyncMotion.Advance();
        _syncIcon.Current?.SetVisualOverride(new VisualProps { RotationRad = (float)(SyncMotion.Angle * Math.PI / 180) });
        _syncFrame = Root!.Clock!.ScheduleFrame(AdvanceSyncIcon);
    }

    private void ShowAutoWarning(AutoPushPause reason)
    {
        if (_closed || _disposed) return;
        _autoWarning?.Dismiss();
        bool missing = reason == AutoPushPause.MissingFiles;
        bool sync = _autoPush.NeedsManualSync && reason != AutoPushPause.InvalidGamePath;
        _autoWarning = _notices?.ShowAction(PauseText(reason),
            missing ? Texts.DownloadList : sync ? Texts.Push : Texts.OpenSettings,
            missing ? OpenDownloads : sync ? Push : OpenSettingsWindow, Fallback, NoticeKind.Warning,
            sync && !missing ? NoticeActionStyle.Primary : NoticeActionStyle.Ghost);
    }

    private void ConnectAutoPush()
    {
        var host = Root!.Host!;
        _active = host.Window.IsActive;
        _minimized = host.Window.WindowState == WindowState.Minimized;
        host.WindowActivated += Activated;
        host.WindowStateChanged += WindowStateChanged;
        _autoPush.Changed += UpdateAutoPush;
        _autoPush.Blocked += ShowAutoWarning;
        _autoPush.NothingToPush += () => Notify(Texts.PushNoChanges, NoticeKind.Info);
        _autoPush.Committed += (after, diff, manual) =>
        {
            if (_disposed) return;
            _pushedPlanSignature = after.Signature;
            _errorPlanSignature = null;
            LastPushDateTime = DateTime.Now;
            HasPushSnapshot = true;
            if (!_closed && !IsAutoPushWarning && !IsAutoPushError && _session.Settings.IsPushSuccessMessageVisible)
            {
                var size = ProductionText.Bytes(after.TotalFileSize);
                var message = manual
                    ? Texts.PushSuccessMessage.FormatNoThrow(after.LinkedFileCount, size)
                    : diff.OrderChanged > 0
                        ? Texts.AutoPushReordered.FormatNoThrow(diff.ToAdd, diff.ToRemove, diff.OrderChanged, after.LinkedFileCount, size)
                        : Texts.AutoPushDone.FormatNoThrow(diff.ToAdd, diff.ToRemove, after.LinkedFileCount, size);
                if (manual) Notify(message);
                else _notices?.ShowAutoPushSuccess(message, Fallback);
            }
        };
    }

    private void UpdateAutoPush()
    {
        if (_disposed) return;
        if (!_autoPush.Paused)
        {
            _autoWarning?.Dismiss();
            _autoWarning = null;
        }
        if (IsAutoPushMode)
            SetPushState(_autoPush.IsCommitting ? PushState.Pushing :
                _autoPush.Verified ? PushState.Synced : PushState.Dirty);
        else if (!_closed)
        {
            RefreshPushSnapshot();
            ReconcilePlan(_session.Library.ComputeEffectivePushPlanSignature());
        }
        UpdateSyncMotion();
        Invalidate();
    }

    private void Push()
    {
        if (_closed || _leaving || _disposed || IsPushing) return;
        PushRequests++;
        if (IsAutoPushMode && !_autoPush.NeedsManualSync) _ = _autoPush.PushNowAsync();
        else _ = ManualPushAsync();
    }

    internal Task ManualPushAsync()
    {
        if (!CanPreviewDeployment || _leaving) return Task.CompletedTask;
        return _deployments.RunAsync(async () =>
        {
            var root = _session.Library;
            var game = root.GamePath;
            bool reanchor = IsAutoPushMode;
            using var hold = _session.Settings.HoldManualDecision();
            if (_session.Settings.ShowPushPreview)
            {
                try
                {
                    var decision = await _toolWindows.ShowDialogAsync<DeploymentDecision>(
                        new("deployment-confirm", Texts.DeploymentTitle, 900, 620, 640, 420, root),
                        close => new DeploymentWindow(_session, _state, _thumbs, LocateNode, ManualPushAsync, RollbackAsync,
                            () => false, close, () => CanPreviewDeployment), _lifetime.Token);
                    if (decision == DeploymentDecision.Cancel || !CanPreviewDeployment || root != _session.Root ||
                        game != root.GamePath || !root.IsValid) return;
                    if (decision == DeploymentDecision.DisableAndPush)
                    {
                        _session.Settings.ShowPushPreview = false;
                        if (!_session.Settings.TrySave()) { _session.Settings.ShowPushPreview = true; Notify(Texts.ProxySaveFailed, NoticeKind.Warning); return; }
                        _state.NotifyChanged();
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Error(ex); return; }
            }
            SetPushState(PushState.Pushing);
            string? published = null;
            try
            {
                root.Check();
                var (result, signature) = await root.PushAsync();
                if (!result.HasFailures)
                {
                    published = signature;
                    if (reanchor && !_closed && !_disposed && root == _session.Root) _autoPush.Reanchor(root);
                    LastPushDateTime = DateTime.Now;
                    if (_session.Settings.IsPushSuccessMessageVisible) Notify(Texts.PushSuccessMessage.FormatNoThrow(result.LinkedFileCount, ProductionText.Bytes(result.TotalFileSize)));
                }
                else Notify(Texts.PushPartialFailureMessage.FormatNoThrow(result.LinkedFileCount,
                    ProductionText.Bytes(result.TotalFileSize), result.FailedItems.Count), NoticeKind.Warning);
            }
            catch (PushPermissionException) { await OfferElevationAsync(root); }
            catch (PushRecoveryException ex) { await ShowRecoveryAsync(ex); }
            catch (Exception error) { Error(error); }
            finally
            {
                if (!_disposed)
                {
                    string current = root.ComputeEffectivePushPlanSignature();
                    RefreshPushSnapshot();
                    if (published != null) _pushedPlanSignature = published;
                    _errorPlanSignature = published == null ? current : null;
                    ReconcilePlan(current);
                }
            }
        });
    }

    internal Task RollbackAsync()
    {
        if (!CanRollbackPush || _leaving) return Task.CompletedTask;
        return _deployments.RunAsync(async () =>
        {
            var root = _session.Library;
            try
            {
                using var hold = _session.Settings.HoldManualDecision();
                var game = root.GamePath;
                var s = root.TryGetLastPushSnapshot();
                if (s == null) { Notify(Texts.PushRollbackMissingSnapshot, NoticeKind.Warning); return; }
                if (!await Confirm(Texts.PushRollbackTip, Texts.PushRollbackConfirm.FormatNoThrow(
                    s.SavedAtUtc.ToLocalTime(), s.WillAddCount, s.WillRemoveCount, s.WillKeepCount)) ||
                    !CanRollbackPush || root != _session.Root || game != root.GamePath) return;
                SetPushState(PushState.Pushing);
                await root.RollbackPushAsync(s);
                _pushedPlanSignature = root.TryComputeInstalledGamePushPlanSignature();
                _errorPlanSignature = null;
                LastPushDateTime = DateTime.Now;
                Notify(Texts.PushRollbackSuccess);
            }
            catch (PushRollbackRefusedException ex)
            {
                Notify(ex.Reason switch
                {
                    PushRollbackRefusalReason.MissingSnapshot => Texts.PushRollbackMissingSnapshot,
                    PushRollbackRefusalReason.InvalidSnapshot => Texts.PushRollbackInvalidSnapshot,
                    PushRollbackRefusalReason.SnapshotChanged => Texts.PushRollbackSnapshotChanged,
                    PushRollbackRefusalReason.MissingSources => Texts.PushRollbackMissingSources,
                    PushRollbackRefusalReason.ListChanged => Texts.PushRollbackListChanged,
                    PushRollbackRefusalReason.LinksChanged => Texts.PushRollbackLinksChanged,
                    PushRollbackRefusalReason.NameCollision => Texts.PushRollbackNameCollision,
                    PushRollbackRefusalReason.UncertainList => Texts.PushRollbackUncertainList,
                    _ => Texts.PushRollbackSnapshotChanged
                }, NoticeKind.Warning);
            }
            catch (PushPermissionException) { await OfferElevationAsync(root); }
            catch (PushRecoveryException ex) { await ShowRecoveryAsync(ex); }
            catch (Exception error) { Error(error); }
            finally
            {
                if (!_disposed)
                {
                    RefreshPushSnapshot();
                    ReconcilePlan(root.ComputeEffectivePushPlanSignature());
                }
            }
        });
    }

    private async Task ShowRecoveryAsync(PushRecoveryException error)
    {
        if (_disposed) return;
        try
        {
            await new AwAuiDialogService(Platform, _toolWindows).ShowMessageAsync(Texts.Warning,
                Texts.PushRecoveryPaused.FormatNoThrow(error.Journal), _lifetime.Token);
        }
        catch (OperationCanceledException) { }
    }

    internal Func<LibrarySession, bool> RestartElevated { get; set; } = Program.RestartElevated;

    private async Task OfferElevationAsync(AddonRoot root)
    {
        if (_disposed || !OperatingSystem.IsWindows()) return;
        try
        {
            var restart = await _toolWindows.ShowDialogAsync<bool>(new("push-permission", Texts.Warning, 520, 160, 320, 120, root, CompactDialog: true),
                finish => new PushPermissionWindow(_state, finish), _lifetime.Token);
            // The permission dialog runs inside the deployment gate. Release it before draining.
            if (restart && !_disposed && root == _session.Root && HostWindow is { } owner)
                Post(() => _ = CloseWindowAsync(owner, () => root == _session.Root && RestartElevated(_session)));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private Div PushControls()
    {
        string tone = (IsPushDirty ? " push-dirty" : "") + (IsPushError ? " push-error" : "")
            + (IsPushing ? " push-pushing" : "") + (UseAutoPushColor ? " auto-tone" : "")
            + (IsAutoPushPaused ? " auto-paused" : "");
        var icon = Icons.Make(!IsAutoPushMode ? Icons.Undo : IsAutoPushPaused ? Icons.Pause : Icons.AutoPush,
            18, "var(--fa-text-on-accent)", AnimateAutoPush ? "fa-auto-spin" : "");
        icon.Ref = _syncIcon;
        var side = Button("fa-push-side" + tone, PushSideName,
            () => { if (IsAutoPushMode) _autoPush.TogglePause(); else _ = RollbackAsync(); }, icon);
        side.AriaDisabled = !CanToggleAutoPushPause && !CanRollbackPush;
        var main = Button("fa-push-main" + tone, PushActionName, Push, new TextBlock(PushActionName));
        main.AriaDisabled = IsPushing || _closed;
        if (!IsPushing || _state.Animations)
        {
            main.Children = new NodeList();
            main.Children.Add(IsPushing ? Box("fa-spinner") : Icons.Make(Icons.ArrowUpCircle, 20, "var(--fa-text-on-accent)"));
            main.Children.Add(new TextBlock(PushActionName));
        }
        return Box("fa-push-split", Tip(PushSideHint, side), Box("fa-push-divider"), Tip(PushToolTip, main));
    }

    private readonly Ref<Element> _noticeArea = new();

    private void MeasureNoticeArea()
    {
        if (_noticeArea.Current is { } body)
            _notices?.SetAvailableHeight(body.BoundingRect.Height);
    }

    private void AddFooterAndNotices(Div root, Div body)
    {
        Root?.RequestAfterLayout(MeasureNoticeArea);
        int count = _session.Root?.ProblemCount ?? 0;
        var fallback = _notices?.Active.LastOrDefault(n => !n.Closing && (n.StatusBarFallback || Fallback));
        var checking = _session.Root?.CheckTask is not null;
        root.Children.Add(new StatusFooter
        {
            CheckLabel = Texts.Check,
            Checking = checking ? Texts.Checking : "",
            StatusText = _closed ? "" : count > 0 ? Texts.ProblemsFoundWithCount.FormatNoThrow(count) : Texts.NoProblemFound,
            StatusColorStyle = count > 0 ? "color:var(--fa-warning);" : "color:var(--fa-success);",
            RightText = fallback?.Text ?? (IsAutoPushMode ? AutoPushStatusWithTime :
                LastPushDateTime.HasValue ? Texts.LastPushedAt.FormatNoThrow(LastPushDateTime.Value.ToString("HH:mm:ss")) : ""),
            RightClass = "fa-status-text" + (IsAutoPushError ? " error" : IsAutoPushWarning ? " warning" : ""),
            UndoLabel = fallback?.CanUndo == true ? fallback.ActionLabel ?? Texts.UndoRecursive : "",
            OnUndoClick = fallback == null ? null : fallback.Undo,
            OnCheckClick = TriggerRootCheck, OnProblemsClick = () => { if (!_closed) OpenProblemListWindow(); },
            Metrics = $"v{AppGlobal.VersionString} · {_visible.Length}"
        });
        if (_notices is not { Active.Count: > 0 } || Fallback) return;
        var stack = Box("fa-toast-host");
        int row = 0;
        foreach (var n in _notices.Active)
            if (!n.StatusBarFallback)
                stack.Children.Add(new NoticeToast { Key = n, Notice = n, Row = row++, UndoLabel = Texts.UndoRecursive, Animations = _state.Animations });
        body.Children.Add(stack);
    }
}

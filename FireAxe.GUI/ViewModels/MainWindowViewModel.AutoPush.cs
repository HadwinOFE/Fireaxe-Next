using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FireAxe.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool _deferGamePath, _wasAutomatic;
    private IDisposable? _finishingMode;
    internal AutoPushCoordinator AutoPush => _autoPush;
    internal Task CurrentDeployment => _deployments.Running;
    internal event Action<AutoPushPause, string>? AutoPushNotice;

    public ReactiveCommand<RxVoid, RxVoid> ToggleAutoPushPauseCommand { get; }
    public ICommand PushSideCommand => IsAutoPushMode ? ToggleAutoPushPauseCommand : RollbackPushCommand;
    public string PushSideName => IsAutoPushMode ? AutoPushAction : Texts.PushRollbackTip;
    public string PushSideHint => IsAutoPushMode ? AutoPushActionHint : Texts.PushRollbackTip;
    public bool IsAutoPushMode => _autoPush.IsAutomatic;
    public bool CanToggleAutoPushPause => _autoPush.Enabled && AddonRoot != null && !_leavingDirectory;
    public bool CanPreviewDeployment => (!IsAutoPushMode || _autoPush.NeedsManualSync) && AddonRoot != null && !_disposed && !_leavingDirectory;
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

    private void ConnectAutoPush()
    {
        _autoPush.Changed += UpdateAutoPush;
        _autoPush.Blocked += reason => AutoPushNotice?.Invoke(reason, PauseText(reason));
        _autoPush.NothingToPush += () => AutoPushNotice?.Invoke(AutoPushPause.User, Texts.PushNoChanges);
        _autoPush.Committed += (after, diff, manual) =>
        {
            if (_disposed) return;
            _pushedPlanSignature = after.Signature;
            _errorPlanSignature = null;
            LastPushDateTime = DateTime.Now;
            HasPushSnapshot = true;
            if (_appSettings.IsPushSuccessMessageVisible && !_leavingDirectory && !IsAutoPushWarning && !IsAutoPushError)
            {
                var size = Utils.GetReadableBytes(after.TotalFileSize);
                var message = manual
                    ? Texts.PushSuccessMessage.FormatNoThrow(after.LinkedFileCount, size)
                    : diff.OrderChanged > 0
                        ? Texts.AutoPushReordered.FormatNoThrow(diff.ToAdd, diff.ToRemove, diff.OrderChanged, after.LinkedFileCount, size)
                        : Texts.AutoPushDone.FormatNoThrow(diff.ToAdd, diff.ToRemove, after.LinkedFileCount, size);
                AutoPushNotice?.Invoke(AutoPushPause.None, message);
            }
        };
        _appSettings.WhenAnyValue(x => x.IsAutoPushEnabled, x => x.AutoPushDebounceMilliseconds)
            .Subscribe(pair =>
            {
                var (enabled, delay) = pair;
                _autoPush.Configure(enabled, delay);
            })
            .DisposeWith(_disposables);
    }

    private void UpdateAutoPush()
    {
        if (!_autoPush.IsCommitting)
        {
            _finishingMode?.Dispose();
            _finishingMode = null;
        }
        else if (!_autoPush.Enabled) _finishingMode ??= _appSettings.HoldManualDecision();
        if (_disposed) return;

        if (IsAutoPushMode)
        {
            SetPushState(_autoPush.IsCommitting ? PushState.Pushing :
                _autoPush.Verified ? PushState.Synced : PushState.Dirty);
        }
        else if (_wasAutomatic && _addonRoot is { } root)
        {
            RefreshPushSnapshot();
            ReconcilePlan(root.ComputeEffectivePushPlanSignature());
        }
        _wasAutomatic = IsAutoPushMode;
        this.RaisePropertyChanged(nameof(IsAutoPushMode));
        this.RaisePropertyChanged(nameof(IsAutoPushPaused));
        this.RaisePropertyChanged(nameof(IsAutoPushError));
        this.RaisePropertyChanged(nameof(IsPushError));
        this.RaisePropertyChanged(nameof(IsAutoPushWarning));
        this.RaisePropertyChanged(nameof(AnimateAutoPush));
        this.RaisePropertyChanged(nameof(UseAutoPushColor));
        this.RaisePropertyChanged(nameof(CanToggleAutoPushPause));
        this.RaisePropertyChanged(nameof(CanPreviewDeployment));
        this.RaisePropertyChanged(nameof(CanRollbackPush));
        this.RaisePropertyChanged(nameof(DeploymentToolTip));
        this.RaisePropertyChanged(nameof(AutoPushAction));
        this.RaisePropertyChanged(nameof(AutoPushActionHint));
        this.RaisePropertyChanged(nameof(PushSideCommand));
        this.RaisePropertyChanged(nameof(PushSideName));
        this.RaisePropertyChanged(nameof(PushSideHint));
        this.RaisePropertyChanged(nameof(AutoPushStatus));
        this.RaisePropertyChanged(nameof(AutoPushStatusWithTime));
        this.RaisePropertyChanged(nameof(PushToolTip));
        this.RaisePropertyChanged(nameof(PushShortcutHelp));
        this.RaisePropertyChanged(nameof(PushActionName));
    }

    private void ChangeGamePath(AddonRoot root, string gamePath)
    {
        root.GamePath = gamePath;
        LastPushDateTime = null;
        _pushedPlanSignature = root.TryComputeInstalledGamePushPlanSignature();
        _errorPlanSignature = null;
        _autoPush.Attach(root, AddonNodeExplorerViewModel?.Imports, _appSettings.IsAutoPushEnabled,
            _appSettings.AutoPushDebounceMilliseconds);
        QueuePlanRefresh();
    }

    private void ApplyDeferredGamePath()
    {
        if (!_deferGamePath || _addonRoot == null || _disposed || _leavingDirectory) return;
        _deferGamePath = false;
        ChangeGamePath(_addonRoot, _appSettings.GamePath);
        RefreshPushSnapshot();
        this.RaisePropertyChanged(nameof(IsGamePathValid));
        this.RaisePropertyChanged(nameof(IsGamePathBannerVisible));
        this.RaisePropertyChanged(nameof(GamePathBannerMessage));
    }
}

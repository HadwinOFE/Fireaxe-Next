using Avalonia.Controls;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using FireAxe.ViewModels;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Linq;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Reactive.Disposables;
using System.Reactive;
using System.Reactive.Linq;
using ReactiveUI.Avalonia;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class MainWindow : ReactiveWindow<MainWindowViewModel>, Motion.IMotionAware
{
    private readonly ResultNoticeHost _notices;
    private readonly HeaderMenuHover _headerHover;
    private bool _pushKeyDown;

    private bool CanUseHeader() => IsActive && IsEffectivelyEnabled && IsVisible
        && !OwnedWindows.Any(w => w.IsVisible && (w.IsDialog || w.IsActive));

    internal void RestoreAndActivate()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } platform &&
            GetForegroundWindow() != platform.Handle)
        {
            var flash = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = platform.Handle,
                Flags = 2, // FLASHW_TRAY
                Count = 3,
            };
            FlashWindowEx(ref flash);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    public void OnMotionSettingChanged(bool enabled) => UpdatePushMotion();

    private readonly RotateTransform _syncTransform = new();
    private readonly Action<TimeSpan> _syncFrame;
    private bool _syncFramePending;
    internal SyncIconMotion SyncMotion { get; } = new(TimeProvider.System);

    internal sealed class SyncIconMotion(TimeProvider clock)
    {
        private const double Idle = 45, Busy = 360;
        private long? _last;
        private double _acceleration;
        public bool IsRunning => _last.HasValue;
        public bool IsPushing { get; private set; }
        public double Angle { get; private set; }
        public double Speed { get; private set; } = Idle;

        public void Stop() => _last = null;

        public void Start(bool pushing)
        {
            if (IsRunning && pushing == IsPushing) return;
            // Finish the previous interval even if a short push fits between two frames.
            if (IsRunning) Advance();
            else _last = clock.GetTimestamp();
            IsPushing = pushing;
        }

        public void Advance()
        {
            if (_last is not { } last) return;
            long now = clock.GetTimestamp();
            double dt = clock.GetElapsedTime(last, now).TotalSeconds;
            _last = now;
            if (dt <= 0) return;

            double target = IsPushing ? Busy : Idle;
            double offset = Speed - target;
            double degrees = target * dt;
            if (offset != 0 || _acceleration != 0)
            {
                // Exact damped spring on angular speed. Equal decay and oscillation rates
                // give a small (~4.3%) overshoot, keeping the arrows clockwise on slowdown.
                const double rate = 16;
                var (sin, cos) = Math.SinCos(rate * dt);
                double decay = Math.Exp(-rate * dt);
                double slope = _acceleration / rate;
                double next = decay * (offset * cos + (slope + offset) * sin);
                double nextSlope = decay * (slope * cos - (slope + 2 * offset) * sin);
                // Integrate the same curve over the frame, independent of refresh rate.
                degrees += (offset - next + (slope - nextSlope) / 2) / rate;
                if (Math.Abs(next) + Math.Abs(nextSlope) < 0.001) next = nextSlope = 0;
                Speed = target + next;
                _acceleration = rate * nextSlope;
            }
            Angle = (Angle + degrees) % 360;
        }
    }

    private void ScheduleSyncFrame()
    {
        if (_syncFramePending || !SyncMotion.IsRunning) return;
        _syncFramePending = true;
        RequestAnimationFrame(_syncFrame);
    }

    private void OnSyncFrame(TimeSpan _)
    {
        _syncFramePending = false;
        if (!SyncMotion.IsRunning) return;
        SyncMotion.Advance();
        _syncTransform.Angle = SyncMotion.Angle;
        ScheduleSyncFrame();
    }

    private void UpdatePushMotion()
    {
        bool pushing = ViewModel?.IsPushing == true;
        bool showSpinner = pushing && Motion.IsEnabled;
        pushSpinner.IsVisible = showSpinner;
        bool visible = Motion.IsEnabled && IsVisible && WindowState != WindowState.Minimized;
        pushSpinner.Classes.Set("motion-on", pushing && visible && pushSpinner.IsAttachedToVisualTree());
        bool syncIcon = Motion.IsEnabled && ViewModel?.AnimateAutoPush == true;
        if (syncIcon && visible && IsActive && pushSideIcon.IsAttachedToVisualTree())
        {
            SyncMotion.Start(pushing);
            ScheduleSyncFrame();
        }
        else SyncMotion.Stop();
        // Pause and rollback glyphs stay upright. A focus change freezes the sync glyph in place.
        _syncTransform.Angle = syncIcon ? SyncMotion.Angle : 0;
        pushContentWithIcon.Opacity = pushing && !Motion.IsEnabled ? 0 : 1;
        pushTextOnly.IsVisible = pushing && !Motion.IsEnabled;
    }

    public static readonly StyledProperty<AppAnnouncement?> DisplayedAnnouncementProperty =
        AvaloniaProperty.Register<MainWindow, AppAnnouncement?>(nameof(DisplayedAnnouncement));

    public AppAnnouncement? DisplayedAnnouncement
    {
        get => GetValue(DisplayedAnnouncementProperty);
        private set => SetValue(DisplayedAnnouncementProperty, value);
    }

    private sealed class AnnouncementBannerAnimator(MainWindow window) : Motion.IMotionAware
    {
        private readonly Border host = window.announcementHost;
        private readonly Border banner = window.announcementBanner;
        private readonly TranslateTransform transform = (TranslateTransform)window.announcementBanner.RenderTransform!;
        private readonly Avalonia.Animation.Easings.SplineEasing easing = new(0.16, 1, 0.3, 1);
        private System.Threading.CancellationTokenSource? animation;
        private AppAnnouncement? current;

        public void OnMotionSettingChanged(bool enabled)
        {
            if (!enabled) Settle();
        }

        private void Cancel()
        {
            animation?.Cancel();
            animation?.Dispose();
            animation = null;
        }

        private void Settle()
        {
            Cancel();
            host.IsVisible = current != null;
            window.DisplayedAnnouncement = current;
            host.MaxHeight = double.PositiveInfinity;
            banner.Opacity = 1;
            transform.Y = 0;
        }

        public void Reset()
        {
            current = null;
            Settle();
        }

        public void Update(AppAnnouncement? next)
        {
            bool wasOpen = current != null;
            current = next;
            bool opening = next != null;
            if (opening)
            {
                window.DisplayedAnnouncement = next;
                banner.Classes.Set("warning", next!.Severity == "warning");
                if (wasOpen) return;
            }
            if (!Motion.IsEnabled || window.Bounds.Width <= 0 ||
                !opening && (!host.IsVisible || host.Bounds.Height <= 0))
            {
                Settle();
                return;
            }

            Cancel();
            animation = new();
            var token = animation.Token;
            if (!host.IsVisible)
            {
                host.MaxHeight = 0;
                banner.Opacity = 0;
                transform.Y = -8;
                host.IsVisible = true;
            }
            double start = host.Bounds.Height;
            if (opening && banner.Opacity == 0) start = 0;
            host.MaxHeight = start;
            double opacity = banner.Opacity, offset = transform.Y;
            banner.Measure(new Size(window.Bounds.Width, double.PositiveInfinity));
            double target = opening ? banner.DesiredSize.Height : 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Frame(TimeSpan time)
            {
                if (token.IsCancellationRequested) return;
                double progress = clock.Elapsed.TotalMilliseconds / (opening ? 220 : 180);
                if (progress >= 1)
                {
                    Settle();
                    return;
                }
                double t = easing.Ease(progress);
                host.MaxHeight = start + (target - start) * t;
                banner.Opacity = opacity + ((opening ? 1 : 0) - opacity) * t;
                transform.Y = offset + ((opening ? 0 : -6) - offset) * t;
                window.RequestAnimationFrame(Frame);
            }
            window.RequestAnimationFrame(Frame);
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        _syncFrame = OnSyncFrame;
        pushSideIcon.RenderTransform = _syncTransform;
        pushSideIcon.AttachedToVisualTree += (_, _) => UpdatePushMotion();
        pushSideIcon.DetachedFromVisualTree += (_, _) => SyncMotion.Stop();
        pushSpinner.AttachedToVisualTree += (_, _) => UpdatePushMotion();
        pushSpinner.DetachedFromVisualTree += (_, _) => pushSpinner.Classes.Remove("motion-on");
        Motion.TrackMotionAware(this);
        var announcements = new AnnouncementBannerAnimator(this);
        Motion.TrackMotionAware(announcements);
        var feed = new SerialDisposable();
        var subscription = this.WhenAnyValue(x => x.ViewModel).Subscribe(vm =>
        {
            feed.Disposable = null;
            announcements.Reset();
            if (vm != null) feed.Disposable = vm.WhenAnyValue(x => x.CurrentAnnouncement).Subscribe(announcements.Update);
        });
        Closed += (_, _) =>
        {
            ReleaseUpdate();
            subscription.Dispose();
            feed.Dispose();
            announcements.Reset();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty || e.Property == IsActiveProperty)
                UpdatePushMotion();
        };
        UpdatePushMotion();
        explorer.Notices = _notices = new ResultNoticeHost(this, noticeLayer);
        _headerHover = new HeaderMenuHover(this, headerMenuBar, CanUseHeader);
        Deactivated += (_, _) =>
        {
            _pushKeyDown = false;
            _headerHover.Dismiss();
        };
        Closed += (_, _) => _headerHover.Close();
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.P or Key.LeftCtrl or Key.RightCtrl) _pushKeyDown = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape || !IsTextInput(e.Source)) _headerHover.WindowKeyDown(e);
            else _headerHover.CancelPending();
        }, RoutingStrategies.Tunnel);
        ConfigureHeaderMenus();
#if DEBUG
        debugCrashSeparator.IsVisible = true;
        debugCrashMenuItem.IsVisible = true;
#endif

        MinWidth = WindowLayout.MinimumWidth;
        MinHeight = WindowLayout.MinimumHeight;
        this.WhenAnyValue(x => x.ViewModel).Subscribe(vm =>
        {
            if (vm is null) return;
            var settings = vm.AppSettings;
            FitToScreen(SavedBounds(settings));
            if (settings.IsMainWindowMaximized) WindowState = WindowState.Maximized;
        });

        Opened += (_, _) =>
        {
            Screens.Changed += OnScreensChanged;
            ScalingChanged += (_, _) => QueueBoundsUpdate(refit: true);
            PositionChanged += (_, _) => QueueBoundsUpdate();
            Resized += (_, _) => QueueBoundsUpdate();
            this.WhenAnyValue(x => x.WindowState).Subscribe(_ => QueueBoundsUpdate());
        };
        Closed += (_, _) => Screens.Changed -= OnScreensChanged;
        SizeChanged += (_, e) =>
        {
            // Only scale the compact UI when even the minimum cannot fit this desktop.
            var scale = Math.Min(e.NewSize.Width / WindowLayout.MinimumWidth, e.NewSize.Height / WindowLayout.MinimumHeight);
            shell.LayoutTransform = scale is > 0 and < 1 ? new ScaleTransform(scale, scale) : null;
        };

        // Opening the last directory can immediately report a read or backup failure.
        this.RegisterViewModelConnection(ConnectViewModel);
        this.WhenActivated((MultipleDisposable disposables) => ViewModel?.InitIfNot());
    }

    private WorkArea? _lastArea;
    private bool _boundsUpdatePending;
    private bool _refitPending;
    private (Avalonia.Controls.Primitives.PopupFlyoutBase Flyout, Action<double, double> ApplyLayout)[] _openHeaderMenus = [];

    private void ConfigureHeaderMenus()
    {
        var menus = new (
            HeaderMenuButton Button,
            Avalonia.Controls.Primitives.PopupFlyoutBase? Flyout,
            Action<Action> SetClose,
            Action<double, double> PrepareOpen,
            Action<double, double> ApplyLayout,
            Func<bool> FocusFirst,
            Func<bool> WasLaunched)[]
        {
            (
                fileMenuButton,
                fileMenuButton.Flyout as Avalonia.Controls.Primitives.PopupFlyoutBase,
                close => fileMenuPanel.RequestClose = close,
                (w, h) => fileMenuPanel.PrepareOpen(w, h),
                (w, h) => fileMenuPanel.ApplyResponsiveLayout(w, h),
                () => fileMenuPanel.FocusFirstEnabled(),
                () => fileMenuPanel.LaunchedAction
            ),
            (
                toolsMenuButton,
                toolsMenuButton.Flyout as Avalonia.Controls.Primitives.PopupFlyoutBase,
                close => toolsPanel.RequestClose = close,
                (w, h) => toolsPanel.PrepareOpen(w, h),
                (w, h) => toolsPanel.ApplyResponsiveLayout(w, h),
                () => toolsPanel.FocusFirstEnabled(),
                () => toolsPanel.LaunchedTool
            ),
            (
                operationsMenuButton,
                operationsMenuButton.Flyout as Avalonia.Controls.Primitives.PopupFlyoutBase,
                close => operationsMenuPanel.RequestClose = close,
                (w, h) => operationsMenuPanel.PrepareOpen(w, h),
                (w, h) => operationsMenuPanel.ApplyResponsiveLayout(w, h),
                () => operationsMenuPanel.FocusFirstEnabled(),
                () => operationsMenuPanel.LaunchedAction
            ),
            (
                helpMenuButton,
                helpMenuButton.Flyout as Avalonia.Controls.Primitives.PopupFlyoutBase,
                close => helpMenuPanel.RequestClose = close,
                (w, h) => helpMenuPanel.PrepareOpen(w, h),
                (w, h) => helpMenuPanel.ApplyResponsiveLayout(w, h),
                () => helpMenuPanel.FocusFirstEnabled(),
                () => helpMenuPanel.LaunchedAction
            )
        };

        _openHeaderMenus = menus
            .Where(m => m.Flyout is not null)
            .Select(m => (m.Flyout!, m.ApplyLayout))
            .ToArray();

        foreach (var menu in menus)
        {
            if (menu.Flyout is not Flyout flyout) continue;
            _headerHover.Attach(menu.Button, flyout, menu.FocusFirst, menu.WasLaunched);
            menu.SetClose(() => flyout.Hide());
            flyout.Opening += (_, _) =>
            {
                var (availWidth, availHeight) = GetAvailableToolsPanelSpace();
                menu.PrepareOpen(availWidth, availHeight);
            };
        }

        operationsMenuPanel.ResetTransientState = () => debugCrashActionButton.IsVisible = false;
        debugCrashMenuItem.Click += (_, _) =>
        {
            debugCrashActionButton.IsVisible = !debugCrashActionButton.IsVisible;
            var (availWidth, availHeight) = GetAvailableToolsPanelSpace();
            operationsMenuPanel.ApplyResponsiveLayout(availWidth, availHeight);
            if (debugCrashActionButton.IsVisible) debugCrashActionButton.Focus();
        };
    }

    private void CloseOpenHeaderMenus()
    {
        _headerHover.CancelPending();
        foreach (var (flyout, _) in _openHeaderMenus)
        {
            if (flyout.IsOpen) flyout.Hide();
        }
    }

    private (double WidthDip, double HeightDip) GetAvailableToolsPanelSpace()
    {
        if (Screens.ScreenFromWindow(this) is { } screen)
        {
            double scale = double.IsFinite(screen.Scaling) && screen.Scaling > 0 ? screen.Scaling : 1;
            var area = screen.WorkingArea;
            return (area.Width / scale, area.Height / scale);
        }
        return (ClientSize.Width > 0 ? ClientSize.Width : 800, ClientSize.Height > 0 ? ClientSize.Height : 600);
    }

    private static WindowBounds SavedBounds(AppSettings settings) =>
        new(settings.MainWindowX, settings.MainWindowY, settings.MainWindowWidth, settings.MainWindowHeight);

    private void OnScreensChanged(object? sender, EventArgs args) => QueueBoundsUpdate(refit: true);

    // Native resize/position notifications can precede the state change on maximize.
    // Read the final state once, after the platform event has finished.
    private void QueueBoundsUpdate(bool refit = false)
    {
        _refitPending |= refit;
        if (_boundsUpdatePending) return;
        _boundsUpdatePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _boundsUpdatePending = false;
            if (!IsVisible || ViewModel is not { } vm || WindowState == WindowState.Minimized) return;
            var settings = vm.AppSettings;
            settings.IsMainWindowMaximized = WindowState == WindowState.Maximized;
            var normal = WindowState == WindowState.Normal;
            var bounds = WindowLayout.Remember(SavedBounds(settings),
                new(Position.X, Position.Y, ClientSize.Width, ClientSize.Height), normal);
            if (normal && Screens.ScreenFromWindow(this) is { } screen)
            {
                // Use the monitor containing most of the live window during a drag.
                // Moving to another monitor at the same DPI need not raise ScalingChanged.
                if (_refitPending || ToWorkArea(screen) != _lastArea)
                    FitToScreen(bounds, screen);
                _refitPending = false;
            }
            settings.MainWindowX = bounds.X;
            settings.MainWindowY = bounds.Y;
            settings.MainWindowWidth = bounds.Width;
            settings.MainWindowHeight = bounds.Height;
            foreach (var (flyout, applyLayout) in _openHeaderMenus)
            {
                if (flyout.IsOpen)
                {
                    var (availWidth, availHeight) = GetAvailableToolsPanelSpace();
                    applyLayout(availWidth, availHeight);
                }
            }
        });
    }

    private static WorkArea ToWorkArea(Screen screen)
    {
        var area = screen.WorkingArea;
        return new(area.X, area.Y, area.Width, area.Height, screen.Scaling);
    }

    private void FitToScreen(WindowBounds bounds, Screen? liveScreen = null)
    {
        var screen = liveScreen ?? Screens.All.FirstOrDefault(s => bounds.X is int x && bounds.Y is int y
            && s.Bounds.Contains(new PixelPoint(x, y))) ?? Screens.Primary;
        if (screen is null) return;

        var area = ToWorkArea(screen);
        _lastArea = area;
        var frame = FrameSize ?? ClientSize;
        var layout = WindowLayout.Restore(bounds, area,
            Math.Max(0, frame.Width - ClientSize.Width), Math.Max(0, frame.Height - ClientSize.Height));
        MinWidth = layout.MinWidth;
        MinHeight = layout.MinHeight;
        // Don't fight the pointer when crossing the seam between connected monitors.
        if (liveScreen is null || !Screens.All.Any(s => s.Bounds.Contains(Position)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(layout.X, layout.Y);
        }
        Width = layout.Width;
        Height = layout.Height;
    }

    private void ConnectViewModel(MainWindowViewModel viewModel, CompositeDisposable disposables)
    {
        // ReactiveUI delivers command failures separately on the UI scheduler,
        // sometimes after the key event has returned.
        Observable.Merge(viewModel.OpenDirectoryCommand.ThrownExceptions,
            viewModel.OpenSettingsWindowCommand.ThrownExceptions)
            .Subscribe(ex => _ = CommonMessageBoxes.ReportEventError(this, ex))
            .DisposeWith(disposables);

        viewModel.WhenAnyValue(x => x.IsPushing, x => x.AnimateAutoPush)
            .Subscribe(_ => UpdatePushMotion())
            .DisposeWith(disposables);
        void ShowAutoPushNotice(AutoPushPause reason, string message)
        {
            _notices.ShowAutoPush(reason, message, viewModel);
            if (reason == AutoPushPause.RecoveryRequired && viewModel.IsPushing && IsVisible)
                _ = CommonMessageBoxes.ShowWarning(this, message, Texts.AutoPushFailed);
        }
        viewModel.AutoPushNotice += ShowAutoPushNotice;
        Disposable.Create(() =>
        {
            viewModel.AutoPushNotice -= ShowAutoPushNotice;
            pushSpinner.Classes.Remove("motion-on");
            SyncMotion.Stop();
        }).DisposeWith(disposables);

        viewModel.SaveFailureInteraction.RegisterHandler(async context =>
        {
            var (settings, error) = context.Input;
            var owner = OwnedWindows.FirstOrDefault(w => w is AppUpdateWindow) ?? this;
            context.SetOutput(await CommonMessageBoxes.GetSaveFailureChoice(owner, settings, error));
        }).DisposeWith(disposables);
        viewModel.ChooseOpenDirectoryInteraction.RegisterHandler(async (context) =>
        {
            context.SetOutput(await CommonMessageBoxes.ChooseDirectory(this, new ChooseDirectoryOptions { Title = Texts.OpenDirectory }));
        }).DisposeWith(disposables);
        viewModel.ChooseAddonRootFileToImportInteraction.RegisterHandler(async context =>
        {
            _notices.ClearOperation(NoticeOperation.Import);
            context.SetOutput(await CommonMessageBoxes.ChooseFile(this, new ChooseFileOptions
            {
                Title = Texts.ImportAddonRootFile,
                FilePatterns = ["*.addonroot"]
            }));
        }).DisposeWith(disposables);
        viewModel.SaveAddonRootFileInteraction.RegisterHandler(async context =>
        {
            _notices.ClearOperation(NoticeOperation.Export);
            context.SetOutput(await CommonMessageBoxes.SaveFile(this, new SaveFileOptions
            {
                Title = Texts.SaveAddonRootFile,
                FilePatterns = ["*.addonroot"],
                DefaultFileExtension = ".addonroot"
            }));
        }).DisposeWith(disposables);

        viewModel.ShowAddonRootDeserializationExceptionInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input, Texts.AddonRootDeserializationExceptionMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowImportResultInteraction.RegisterHandler(context =>
        {
            _notices.ShowImport(context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowImportErrorInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input, Texts.ImportErrorMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowPushSuccessInteraction.RegisterHandler(async (context) =>
        {
            var result = context.Input;
            if (!result.HasFailures)
            {
                _notices.ClearOperation(NoticeOperation.AutoPushWarning);
                _notices.Enqueue(Texts.PushSuccessMessage.FormatNoThrow(result.LinkedFileCount, Utils.GetReadableBytes(result.TotalFileSize)));
            }
            else
            {
                var lines = new System.Collections.Generic.List<string>();
                int limit = Math.Min(10, result.FailedItems.Count);
                for (int i = 0; i < limit; i++)
                {
                    var item = result.FailedItems[i];
                    lines.Add($"• {item.AddonName}: {item.ErrorMessage}");
                }
                if (result.FailedItems.Count > limit)
                {
                    lines.Add($"… ({result.FailedItems.Count})");
                }
                string message = Texts.PushPartialFailureMessage.FormatNoThrow(
                    result.LinkedFileCount,
                    Utils.GetReadableBytes(result.TotalFileSize),
                    result.FailedItems.Count,
                    string.Join('\n', lines));
                await CommonMessageBoxes.ShowWarning(this, message, Texts.Warning);
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ConfirmRollbackInteraction.RegisterHandler(async context =>
        {
            var summary = context.Input;
            var message = Texts.PushRollbackConfirm.FormatNoThrow(summary.SavedAtUtc.ToLocalTime(),
                summary.WillAddCount, summary.WillRemoveCount, summary.WillKeepCount);
            context.SetOutput(await CommonMessageBoxes.ConfirmAction(this, message,
                Texts.PushRollbackAction, Texts.Cancel, Texts.PushRollbackTip));
        }).DisposeWith(disposables);
        viewModel.RollbackRefusedInteraction.RegisterHandler(async context =>
        {
            var error = context.Input;
            var message = error.Reason switch
            {
                PushRollbackRefusalReason.MissingSnapshot => Texts.PushRollbackMissingSnapshot,
                PushRollbackRefusalReason.InvalidSnapshot => Texts.PushRollbackInvalidSnapshot,
                PushRollbackRefusalReason.SnapshotChanged => Texts.PushRollbackSnapshotChanged,
                PushRollbackRefusalReason.MissingSources => Texts.PushRollbackMissingSources,
                PushRollbackRefusalReason.ListChanged => Texts.PushRollbackListChanged,
                PushRollbackRefusalReason.LinksChanged => Texts.PushRollbackLinksChanged,
                PushRollbackRefusalReason.NameCollision => Texts.PushRollbackNameCollision,
                PushRollbackRefusalReason.UncertainList => Texts.PushRollbackUncertainList,
                _ => Texts.PushRollbackInvalidSnapshot
            };
            if (error.Details.Count > 0) message += "\n\n" + string.Join("\n", error.Details);
            await CommonMessageBoxes.ShowWarning(this, message, Texts.Warning);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.RollbackSucceededInteraction.RegisterHandler(context =>
        {
            _notices.Enqueue(Texts.PushRollbackSuccess);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.RequestPushElevationInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await CommonMessageBoxes.RequestPushElevation(this));
        }).DisposeWith(disposables);
        viewModel.ShowPushErrorInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input, Texts.PushErrorMessage,
                context.Input is PushRecoveryException ? Texts.Warning : null);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowInvalidGamePathInteraction.RegisterHandler(async (context) =>
        {
            string msg = string.Format(Texts.InvalidGamePathMessage, context.Input);
            bool openSettings = await CommonMessageBoxes.ConfirmAction(
                this, msg, Texts.OpenSettings, Texts.Cancel, Texts.Error);
            context.SetOutput(openSettings);
        }).DisposeWith(disposables);

        viewModel.ShowScanFailureInteraction.RegisterHandler(context =>
        {
            var (error, selected) = context.Input;
            _notices.ShowFailure(selected ? NoticeOperation.ScanSelection : NoticeOperation.ScanAll,
                selected ? Texts.VpkSelectionScanFailed : Texts.VpkLibraryScanFailed,
                ObjectExplanationManager.Default.Get(error, ExceptionExplanationScene.Notice),
                selected ? viewModel.DeleteRedundantVpkFilesForSelectedItemsCommand : viewModel.DeleteRedundantVpkFilesCommand);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ConfirmDeleteRedundantVpkFilesInteraction.RegisterHandler(async context =>
        {
            var (report, selected) = context.Input;
            _notices.ClearOperation(selected ? NoticeOperation.ScanSelection : NoticeOperation.ScanAll);
            context.SetOutput(await CommonMessageBoxes.ConfirmRedundantVpkDeletion(this, _notices, report));
        }).DisposeWith(disposables);
        viewModel.ShowDeleteRedundantVpkFilesSuccessInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowRedundantVpkDeletionResult(this, _notices, context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowExceptionInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ResumeUpdate = ResumeUpdate;
        Disposable.Create(() => viewModel.ResumeUpdate = null).DisposeWith(disposables);
        void ClearUpdate() => _notices.ClearOperation(NoticeOperation.Update);
        viewModel.ManualUpdateRequested += ClearUpdate;
        Disposable.Create(() => viewModel.ManualUpdateRequested -= ClearUpdate)
            .DisposeWith(disposables);

        static string CheckFailureDetails(AppUpdateFailure? failure, System.Net.HttpStatusCode? status)
            => failure switch
            {
                AppUpdateFailure.RateLimited => Texts.UpdateCheckRateLimited,
                AppUpdateFailure.Http when status is { } code => Texts.UpdateCheckHttpError.FormatNoThrow((int)code),
                AppUpdateFailure.Network => Texts.NetworkRequestExceptionMessage,
                AppUpdateFailure.Timeout => Texts.UpdateCheckTimeout,
                AppUpdateFailure.InvalidResponse => Texts.UpdateCheckInvalidResponse,
                _ => Texts.UpdateCheckUnexpected,
            };

        void ClearAnnouncements() => _notices.ClearOperation(NoticeOperation.Announcement);
        viewModel.ManualAnnouncementsRequested += ClearAnnouncements;
        Disposable.Create(() => viewModel.ManualAnnouncementsRequested -= ClearAnnouncements)
            .DisposeWith(disposables);
        viewModel.ShowNoActiveAnnouncementsInteraction.RegisterHandler(context =>
        {
            _notices.Enqueue(Texts.NoActiveAnnouncements, NoticeKind.Info);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowCheckAnnouncementsFailedInteraction.RegisterHandler(context =>
        {
            string details = CheckFailureDetails(context.Input.Failure, context.Input.ResponseStatus);
            _notices.ShowOperation(NoticeOperation.Announcement, Texts.FailedToGetAnnouncements, details,
                viewModel.CheckAnnouncements);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowCheckUpdateFailedInteraction.RegisterHandler(context =>
        {
            string details = CheckFailureDetails(context.Input.Failure, context.Input.ResponseStatus);
            _notices.ShowOperation(NoticeOperation.Update, Texts.FailedToGetLatestVersion, details,
                () => viewModel.CheckUpdate(false), () => CommonMessageBoxes.ShowUpdateFailure(this, details));
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowUpdateRequestInteraction.RegisterHandler(async (context) =>
        {
            var settings = viewModel.AppSettings;
            if (_activeAppUpdate == null)
            {
                TrackUpdate(new AppUpdateViewModel(context.Input, settings.Routes, settings.GitHubMirrorMode,
                    settings.CustomGitHubMirrorPrefix, launch => settings.HostApp.ApplyUpdateAsync(launch)));
            }
            context.SetOutput(await ShowActiveUpdateAsync());
        })
        .DisposeWith(disposables);
        viewModel.ShowCurrentVersionLatestInteraction.RegisterHandler(context =>
        {
            _notices.ShowOperation(NoticeOperation.Update, Texts.CurrentVersionLatestMessage);
            context.SetOutput(Unit.Default);
        })
        .DisposeWith(disposables);

        viewModel.ShowDontOpenGameAddonsDirectoryInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowWarning(this, Texts.DontOpenGameAddonsDirectory, Texts.Warning);
            context.SetOutput(Unit.Default);
        })
        .DisposeWith(disposables);

        viewModel.ReviewDependenciesInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await WorkshopDependencyWindow.ReviewAsync(this, context.Input));
        }).DisposeWith(disposables);

        viewModel.ShowAutoDetectWorkshopItemLinkDialogInteraction.RegisterHandler(async (context) =>
        {
            var link = context.Input;
            bool confirm = await CommonMessageBoxes.ConfirmAutoDetectWorkshopLink(this, link);
            context.SetOutput(confirm);
        })
        .DisposeWith(disposables);

        viewModel.ConfirmOpenHigherVersionFileInteraction.RegisterHandler(async (context) =>
        {
            context.SetOutput(await CommonMessageBoxes.ConfirmOpenHigherVersionDirectory(this,
                context.Input.DirectoryPath, context.Input.FileVersion, AppGlobal.Version));
        })
        .DisposeWith(disposables);

        viewModel.ShowFileImportedInteraction.RegisterHandler(context =>
        {
            _notices.Enqueue(Texts.ImportCompletedSuccessfullyWithCount.FormatNoThrow(context.Input));
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowImportFileFailureInteraction.RegisterHandler(context =>
        {
            var (filePath, error) = context.Input;
            var reason = error is AddonRootDeserializationException
                ? Texts.InvalidImportFile : ObjectExplanationManager.Default.Get(error, ExceptionExplanationScene.Notice);
            _notices.ShowFailure(NoticeOperation.Import, Texts.ImportErrorMessage,
                $"{filePath}\n{reason}", viewModel.ImportAddonRootFileCommand);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowExportResultInteraction.RegisterHandler(context =>
        {
            var (filePath, error, canRetry) = context.Input;
            if (error is null)
                _notices.ShowExport(filePath);
            else
                _notices.ShowFailure(NoticeOperation.Export, Texts.ExportFailed,
                    $"{filePath}\n{ObjectExplanationManager.Default.Get(error, ExceptionExplanationScene.Notice)}",
                    canRetry ? viewModel.ExportSelectedItemsAsAddonRootFile : null);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowItemsRandomSelectedInteraction.RegisterHandler(context =>
        {
            int count = context.Input;
            if (count == 0)
            {
                _notices.Enqueue(Texts.NoItemRandomSelected, NoticeKind.Info);
            }
            else
            {
                _notices.Enqueue(Texts.ItemsRandomSelectedWithCount.FormatNoThrow(count));
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ConfirmDeleteAddonsWithMissingFilesInteraction.RegisterHandler(async context =>
        {
            int count = context.Input;
            bool confirm = await CommonMessageBoxes.ConfirmDanger(this, Texts.ConfirmDeleteAddonsWithMissingFilesWithCount.FormatNoThrow(count));
            context.SetOutput(confirm);
        }).DisposeWith(disposables);
        viewModel.ShowAddonsWithMissingFilesNotFoundInteraction.RegisterHandler(context =>
        {
            _notices.Enqueue(Texts.AddonsWithMissingFilesNotFound, NoticeKind.Info);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowWorkshopUpdatePromptInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await CommonMessageBoxes.GetWorkshopUpdatePromptReply(this, context.Input));
        }).DisposeWith(disposables);
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        try { HandleKeyDown(e); }
        catch (Exception ex) { await CommonMessageBoxes.ReportEventError(this, ex); }
    }

    private static bool IsTextInput(object? input) => input is Visual visual &&
        visual.GetSelfAndVisualAncestors().Any(v => v is TextBox or AutoCompleteBox or NumericUpDown);

    private void HandleKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || ViewModel is not { } vm)
        {
            return;
        }

#if DEBUG
        // Exercise queue overflow and placement without checking GitHub or pushing mods.
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.F8)
        {
            e.Handled = true;
            for (int i = 1; i <= 4; i++)
            {
                string message = i % 2 == 0 ? Texts.PushSuccessMessage.FormatNoThrow(12, "45 MB")
                                             : Texts.CurrentVersionLatestMessage;
                _notices.Enqueue($"[Debug {i}/4] {message}");
            }
            return;
        }
#endif
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.P)
        {
            if (!CanUseHeader() || IsTextInput(e.Source) || IsTextInput(FocusManager?.GetFocusedElement())) return;
            if (_pushKeyDown) { e.Handled = true; return; }
            _pushKeyDown = true;
            ICommand command = vm.PushCommand;
            if (vm.IsPushing || vm.IsOpeningDirectory || !command.CanExecute(null)) return;
            e.Handled = true;
            CloseOpenHeaderMenus();
            command.Execute(null);
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O)
        {
            if (!vm.IsOpeningDirectory && ((ICommand)vm.OpenDirectoryCommand).CanExecute(null))
            {
                e.Handled = true;
                CloseOpenHeaderMenus();
                ((ICommand)vm.OpenDirectoryCommand).Execute(null);
            }
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.OemComma)
        {
            if (((ICommand)vm.OpenSettingsWindowCommand).CanExecute(null))
            {
                e.Handled = true;
                CloseOpenHeaderMenus();
                ((ICommand)vm.OpenSettingsWindowCommand).Execute(null);
            }
        }
    }
}

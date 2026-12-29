extern alias Gui;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Avalonia;
using Xunit;
using Models = Gui::FireAxe.ViewModels;
using GuiViews = Gui::FireAxe.Views;
using Texts = Gui::FireAxe.Resources.Texts;
using AppSettings = Gui::FireAxe.AppSettings;
using Path = System.IO.Path;

namespace FireAxe.Core.Tests;

public sealed partial class AuditGuiUxTests
{
    [Fact]
    public void AutoPushToolbarSettingsAndKeyboardUseOneDeploymentGate() => RunOnSta(nameof(CheckAutoPushUi));

    [Fact]
    public void AutoPushReportsDeployedTotalsAfterAddsAndRemovals() => RunOnSta(nameof(CheckAutoPushTotals));

    [Fact]
    public void AutoPushChecksTheOriginOfTreeEditsAndKeepsSelection() => RunOnSta(nameof(CheckAutoPushOrigins));

    [Fact]
    public void AutoPushAcceptsTheDependencyButtonButNeverAnAutomaticRepair() => RunOnSta(nameof(CheckAutoPushDependencies));

    [Fact]
    public void AutoPushDrainsBeforeChangingGameOrLibrary() => RunOnSta(nameof(CheckAutoPushDrain));

    [Fact]
    public void AutoPushBlocksMixedLibraryOperationsAndRequiresResumeForDownloads() => RunOnSta(nameof(CheckAutoPushChanges));

    [Fact]
    public void AutoPushPreservesVirtualizedViewsAndManualRollback() => RunOnSta(nameof(CheckAutoPushViews));

    [Fact]
    public void AutoPushPausedAfterArchiveImportAndDeletionRecoversViaManualPush() => RunOnSta(nameof(CheckAutoPushArchiveImportRecovery));

    [Fact]
    public void AutoPushCoalescesSuccessCardsAndPreservesWarnings()
    {
        var queue = new GuiViews.ResultNoticeQueue();
        queue.SetOperation(GuiViews.NoticeOperation.AutoPushWarning, "failed", "reason");
        queue.SetOperation(GuiViews.NoticeOperation.AutoPush, "+1 -0");
        queue.Advance(0, 2, true, false);
        var first = queue[1];
        queue.Advance(500, 2, true, false);
        Assert.True(first.Remaining < first.Duration);
        queue.SetOperation(GuiViews.NoticeOperation.AutoPush, "+0 -2");
        Assert.Equal(2, queue.Count);
        Assert.Equal(GuiViews.NoticeKind.Warning, queue[0].Kind);
        Assert.Equal("reason", queue[0].Details);
        Assert.Same(first, queue[1]);
        Assert.Equal("+0 -2", first.Text);
        Assert.Equal(first.Duration, first.Remaining);
    }

    private sealed class HeldDeployment : Models.AutoPushDeployment
    {
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Fail;
        public int Attempts;

        public override Task<AddonRoot.AutoPushCheck> CommitAsync(AddonRoot root, AddonRoot.AutoPushCheck check,
            Func<Task<bool>> beginCommit, CancellationToken token)
        {
            Attempts++;
            if (Fail) throw new PushPermissionException(new UnauthorizedAccessException());
            return base.CommitAsync(root, check, async () =>
            {
                if (!await beginCommit()) return false;
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return true;
            }, token);
        }
    }

    private static void SetupAutoPushApp(string directory)
    {
        // Load the production styles without starting the desktop lifetime, reading personal
        // preferences, or opening the previously visited library.
        AppBuilder.Configure<Gui::FireAxe.App>(() => new Gui::FireAxe.App(directory))
            .UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        Texts.Culture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hans");
        typeof(GuiViews.MainWindow).Assembly.GetType("FireAxe.Program")!.GetMethod("RegisterObjectExplanations",
            BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
    }

    private static void WithAutoPush(Action<GuiViews.MainWindow, Models.MainWindowViewModel, Gui::FireAxe.AppWindowManager,
        HeldDeployment, LocalVpkAddon, LocalVpkAddon> check)
    {
        using var dir = new TempDirectory();
        SetupAutoPushApp(dir.Path);
        using var settings = new AppSettings((Gui::FireAxe.App)Application.Current!);
        using var services = new ServiceCollection().AddSingleton(settings).BuildServiceProvider();
        typeof(Gui::FireAxe.App).GetField("_services", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(Application.Current, services);
        settings.IsAutoCheckAppUpdateEnabled = settings.IsAutoDetectWorkshopItemLinkInClipboard = false;
        settings.GamePath = Path.Join(dir.Path, "game");
        settings.ShowPushPreview = true;
        settings.IsUiAnimationEnabled = true;
        settings.IsPushSuccessMessageVisible = true;
        Directory.CreateDirectory(GamePathUtils.GetAddonsPath(settings.GamePath));
        GuiViews.Motion.Register(() => settings.IsUiAnimationEnabled, () => settings.IsPropertyPanelAnimationEnabled);
        var deployment = new HeldDeployment();
        WithDeployment(settings, new AnnouncementHandler(), deployment, (window, main, manager) =>
        {
            using var errors = main.ShowExceptionInteraction.RegisterHandler(context => throw context.Input);
            AwaitOnDispatcher(main.OpenDirectoryAsync(Directory.CreateDirectory(Path.Join(dir.Path, "mods")).FullName));
            var root = main.AddonRoot!;
            using var block = root.BlockAutoCheck();
            LocalVpkAddon Add(string name)
            {
                var item = AddonNode.Create<LocalVpkAddon>(root);
                item.Name = name;
                item.IsEnabled = false;
                File.WriteAllBytes(item.FullFilePath, [1, 3, 5]);
                return item;
            }
            var a = Add("Alpha");
            var b = Add("Beta");
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            try { check(window, main, manager, deployment, a, b); }
            finally
            {
                deployment.Release.TrySetResult();
                AwaitOnDispatcher(main.CurrentDeployment);
            }
        });
    }

    private static void CheckAutoPushUi() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var settings = main.AppSettings;
        var side = window.FindControl<Button>("pushSideButton")!;
        var push = window.FindControl<Button>("pushMainButton")!;
        var preview = window.FindControl<Button>("deploymentPreviewButton")!;
        var icon = window.FindControl<PathIcon>("pushSideIcon")!;
        var arc = window.FindControl<Arc>("pushSpinner")!;
        var initial = (side.Bounds.Size, push.Bounds.Size, preview.Bounds.Size);
        var alerts = new List<string>();
        main.AutoPushNotice += (_, message) => alerts.Add(message);
        Assert.Same(main.RollbackPushCommand, side.Command);
        Assert.False(side.IsEffectivelyEnabled);
        Assert.True(preview.IsEffectivelyEnabled);
        Assert.False(settings.IsAutoPushEnabled);
        Assert.Null(main.LastPushDateTime);

        GuiViews.DeploymentWindow? PreviewWindow() =>
            (typeof(Gui::FireAxe.AppWindowManager).GetField("_deployment", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(manager) as Gui::FireAxe.WindowReference<GuiViews.DeploymentWindow>)?.Get();
        Click(preview);
        var open = Assert.IsType<GuiViews.DeploymentWindow>(PreviewWindow());
        open.Opacity = 0;
        try
        {
            Assert.False(settings.CanChangeAutoPushMode);
            Assert.Throws<InvalidOperationException>(() => settings.SaveAutoPush(true, 600));
        }
        finally { open.Close(); }
        Assert.True(settings.CanChangeAutoPushMode);
        var editor = new Models.AppSettingsViewModel(settings, main);
        var preferences = new GuiViews.AppSettingsWindow { DataContext = editor };
        ShowHidden(preferences);
        try
        {
            var toggle = preferences.FindControl<ToggleSwitch>("autoPushToggle")!;
            var delay = preferences.FindControl<NumericUpDown>("autoPushDelay")!;
            var manual = preferences.FindControl<ToggleSwitch>("manualPushPreview")!;
            Assert.False(delay.IsEffectivelyEnabled);
            Assert.True(manual.IsEffectivelyEnabled);
        Assert.Equal(2000m, delay.Value);
        Assert.Contains(preferences.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == Texts.AutoPushDelayRecommended && t.Text.Contains("2000"));
            if (OperatingSystem.IsWindows())
            {
                settings.Save();
                using var locked = File.Open(settings.SettingsFilePath, FileMode.Open, FileAccess.Read, FileShare.None);
                toggle.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Texts.ProxySaveFailed, editor.AutoPushError);
                Assert.False(settings.IsAutoPushEnabled);
                Assert.False(main.IsAutoPushMode);
                Assert.False(toggle.IsChecked);
                toggle.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                Assert.False(toggle.IsChecked);
                Assert.True(manual.IsEffectivelyEnabled);
            }
            toggle.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            AwaitOnDispatcher(main.CurrentDeployment);
            Assert.True(settings.IsAutoPushEnabled);
            Assert.True(delay.IsEffectivelyEnabled);
            Assert.False(manual.IsEffectivelyEnabled);
            Assert.True(manual.IsChecked);
            Assert.Equal(100m, delay.Increment);
            Assert.Equal(200m, delay.Minimum);
            Assert.Equal(5000m, delay.Maximum);
            var apply = preferences.FindControl<Button>("applyAutoPushDelay")!;
            var input = delay.GetVisualDescendants().OfType<TextBox>().First();
            Assert.False(apply.IsEffectivelyEnabled);
            input.Text = "2100";
            Assert.True(apply.IsEffectivelyEnabled);
            input.Text = "02000";
            Assert.False(apply.IsEffectivelyEnabled);
            void Edit(Key key, string value)
            {
                input.Text = value;
                input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                Dispatcher.UIThread.RunJobs();
            }
            Edit(Key.Escape, "800");
            Assert.Equal("2000", delay.Text);
            Assert.False(apply.IsEffectivelyEnabled);
            Edit(Key.Enter, "200");
            Assert.Equal(200, settings.AutoPushDebounceMilliseconds);
            Assert.False(apply.IsEffectivelyEnabled);
            Edit(Key.Enter, "600");
            Assert.Equal(600, settings.AutoPushDebounceMilliseconds);
            foreach (var invalid in new[] { "0", "12.8", "5001", "invalid", "2147483648" })
            {
                input.Text = invalid;
                Assert.True(apply.IsEffectivelyEnabled);
                Click(apply);
                Assert.False(apply.IsEffectivelyEnabled);
                Assert.Equal(Texts.AutoPushDelayRange, editor.AutoPushError);
                Assert.Equal(600, settings.AutoPushDebounceMilliseconds);
                Assert.Equal("600", delay.Text);
            }
            delay.Value = 5000;
            Assert.Equal(600, settings.AutoPushDebounceMilliseconds);
            Assert.True(apply.IsEffectivelyEnabled);
            Click(apply);
            Assert.False(apply.IsEffectivelyEnabled);
            Assert.Equal(5000, settings.AutoPushDebounceMilliseconds);
            Assert.Equal("", editor.AutoPushError);
            if (OperatingSystem.IsWindows())
            {
                using var locked = File.Open(settings.SettingsFilePath, FileMode.Open, FileAccess.Read, FileShare.None);
                Edit(Key.Enter, "200");
                Assert.Equal("5000", delay.Text);
                Assert.False(apply.IsEffectivelyEnabled);
                Assert.Equal(5000, settings.AutoPushDebounceMilliseconds);
                toggle.IsChecked = false;
                Dispatcher.UIThread.RunJobs();
                Assert.True(toggle.IsChecked);
                Assert.True(main.IsAutoPushMode);
                Assert.False(manual.IsEffectivelyEnabled);
            }
        }
        finally { preferences.Close(); }

        void CheckBlocked()
        {
            Assert.False(preview.IsEffectivelyEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(preview));
            Assert.Equal(Texts.AutoPushNoPreview, ToolTip.GetTip(preview));
            Assert.False(((ICommand)main.OpenDeploymentWindowCommand).CanExecute(null));
            Assert.False(((ICommand)main.RollbackPushCommand).CanExecute(null));
            ((ICommand)main.OpenDeploymentWindowCommand).Execute(null);
            ((ICommand)main.RollbackPushCommand).Execute(null);
            manager.OpenDeploymentWindow();
            Assert.Null(PreviewWindow());
            Assert.Equal(Models.DeploymentDecision.Cancel, manager.ConfirmDeploymentAsync(a.Root).GetAwaiter().GetResult());
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(window.OwnedWindows);
            Assert.True(settings.ShowPushPreview);
        }
        void CheckColor(string key)
        {
            window.UpdateLayout();
            Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var brush));
            var expected = Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
            foreach (var button in new[] { side, push })
            {
                var content = button.GetVisualDescendants().OfType<ContentPresenter>()
                    .First(x => x.Name == "PART_ContentPresenter");
                try { WaitForFrame(() => content.Background is ISolidColorBrush actual && expected == actual.Color); }
                catch (Xunit.Sdk.TrueException ex)
                {
                    throw new InvalidOperationException($"{button.Name} [{string.Join(',', button.Classes)}] " +
                        $"enabled={button.IsEffectivelyEnabled} expected {expected} actual {content.Background}", ex);
                }
            }
        }
        CheckBlocked();
        Assert.Same(main.ToggleAutoPushPauseCommand, side.Command);
        Assert.DoesNotContain("Rollback", side.Classes);
        Assert.Equal(Texts.AutoPushPauseAction, AutomationProperties.GetName(side));
        Assert.Same(window.FindResource("icon_auto_push"), icon.Data);
        CheckColor("color_auto_push_button");
        Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(push.Foreground).Color);
        Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(icon.Foreground).Color);
        SetActive(window, true);
        Assert.True(window.SyncMotion.IsRunning && !window.SyncMotion.IsPushing);
        Assert.DoesNotContain("motion-on", arc.Classes);
        var rotation = Assert.IsType<RotateTransform>(icon.RenderTransform);
        WaitForFrame(() => rotation.Value.M12 > 0.01);
        var frozen = rotation.Angle;
        SetActive(window, false);
        Assert.False(window.SyncMotion.IsRunning);
        AwaitOnDispatcher(Task.Delay(80));
        Assert.Equal(frozen, rotation.Angle);
        SetActive(window, true);
        Assert.Equal(frozen, rotation.Angle);
        Assert.True(window.SyncMotion.IsRunning && !window.SyncMotion.IsPushing);
        Assert.Equal(initial, (side.Bounds.Size, push.Bounds.Size, preview.Bounds.Size));
        Click(push);
        Assert.Equal(0, backend.Attempts);
        Assert.Empty(alerts);
        var tools = window.FindControl<GuiViews.ToolsPanel>("toolsPanel")!;
        var toolsButton = window.FindControl<Button>("toolsMenuButton")!;
        var menu = (Flyout)toolsButton.Flyout!;
        menu.ShowAt(toolsButton);
        Dispatcher.UIThread.RunJobs();
        var menuPreview = tools.GetVisualDescendants().OfType<Button>().Single(x => x.Command == main.OpenDeploymentWindowCommand);
        Assert.False(menuPreview.IsEffectivelyEnabled);
        Assert.Equal(Texts.AutoPushNoPreview, ToolTip.GetTip(menuPreview));
        menu.Hide();

        var toggleA = new Models.AddonNodeSimpleViewModel(a);
        ((ICommand)toggleA.ToggleEnabledCommand).Execute(null);
        Assert.True(a.IsEnabled);
        Assert.Equal(Texts.AutoPushWaiting, main.AutoPushStatus);
        Assert.False(window.SyncMotion.IsPushing);
        var search = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "searchTextBox");
        SetActive(window, true);
        Assert.True(window.SyncMotion.IsRunning && !window.SyncMotion.IsPushing);
        Assert.True(search.Focus());
        void Shortcut(InputElement target)
        {
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.P, KeyModifiers = KeyModifiers.Control });
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.P, KeyModifiers = KeyModifiers.Control });
        }
        Shortcut(search);
        Assert.Equal(0, backend.Attempts);
        Assert.True(push.Focus());
        Shortcut(window);
        Shortcut(window);
        WaitForFrame(() => main.IsPushing);
        Assert.Equal(1, backend.Attempts);
        Assert.False(push.IsEffectivelyEnabled);
        Assert.True(side.IsEffectivelyEnabled);
        Assert.True(window.SyncMotion.IsRunning && window.SyncMotion.IsPushing);
        Assert.Contains("motion-on", arc.Classes);
        Assert.Same(rotation, icon.RenderTransform);
        WaitForFrame(() => window.SyncMotion.Speed > 300);
        SetActive(window, false);
        Assert.False(window.SyncMotion.IsRunning);
        SetActive(window, true);
        Assert.True(window.SyncMotion.IsRunning && window.SyncMotion.IsPushing);
        CheckColor("color_pushing_button");
        settings.IsUiAnimationEnabled = false;
        GuiViews.Motion.NotifySettingChanged(false);
        Assert.False(window.SyncMotion.IsRunning);
        Assert.DoesNotContain("motion-on", arc.Classes);
        Assert.True(window.FindControl<TextBlock>("pushTextOnly")!.IsVisible);
        settings.IsUiAnimationEnabled = true;
        GuiViews.Motion.NotifySettingChanged(true);
        Assert.True(window.SyncMotion.IsRunning && window.SyncMotion.IsPushing);
        window.WindowState = WindowState.Minimized;
        Assert.False(window.SyncMotion.IsRunning);
        Assert.DoesNotContain("motion-on", arc.Classes);
        window.WindowState = WindowState.Normal;
        SetActive(window, true);
        Assert.True(window.SyncMotion.IsRunning && window.SyncMotion.IsPushing);
        window.Hide();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.SyncMotion.IsRunning);
        Assert.DoesNotContain("motion-on", arc.Classes);
        ShowHidden(window);
        SetActive(window, true);
        Assert.True(window.SyncMotion.IsRunning && window.SyncMotion.IsPushing);
        Assert.Contains("motion-on", arc.Classes);
        Click(side);
        Assert.Equal(Texts.AutoPushPausedWorking, main.AutoPushStatus);
        Assert.Equal(Texts.AutoPushResumeAction, AutomationProperties.GetName(side));
        Assert.Same(window.FindResource("icon_pause"), icon.Data);
        Assert.Equal(0, rotation.Angle);
        Assert.False(window.SyncMotion.IsRunning);
        Assert.Contains("motion-on", arc.Classes);
        CheckBlocked();
        var toggleB = new Models.AddonNodeSimpleViewModel(b);
        ((ICommand)toggleB.ToggleEnabledCommand).Execute(null);
        Assert.True(b.IsEnabled);
        Assert.True(search.Focus());
        backend.Release.SetResult();
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.True(search.IsFocused);
        Assert.True(main.IsAutoPushPaused);
        Assert.True(main.HasPushSnapshot);
        Assert.NotNull(main.LastPushDateTime);
        Assert.Equal(string.Format(Texts.PushSuccessMessage, 1, Gui::FireAxe.Utils.GetReadableBytes(3)), Assert.Single(alerts));
        Assert.Single(Directory.GetFiles(GamePathUtils.GetAddonsPath(settings.GamePath)));
        CheckColor("color_warning_button");
        CheckBlocked();
        Click(push);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.True(main.IsAutoPushPaused);
        Assert.Equal(string.Format(Texts.PushSuccessMessage, 2, Gui::FireAxe.Utils.GetReadableBytes(6)), alerts.Last());
        CheckColor("color_auto_push_paused");
        Assert.False(window.SyncMotion.IsRunning);
        alerts.Clear();
        Click(push);
        Assert.Equal("没有要新增或移除的项", Assert.Single(alerts));
        alerts.Clear();
        settings.IsPushSuccessMessageVisible = false;
        Click(push);
        Assert.Equal(Texts.PushNoChanges, Assert.Single(alerts));
        Assert.Equal(2, backend.Attempts);
        ((ICommand)toggleB.ToggleEnabledCommand).Execute(null);
        CheckColor("color_warning_button");
        ((ICommand)toggleB.ToggleEnabledCommand).Execute(null);
        CheckColor("color_auto_push_paused");
        ((ICommand)toggleB.ToggleEnabledCommand).Execute(null);
        Click(push);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.Single(Directory.GetFiles(GamePathUtils.GetAddonsPath(settings.GamePath)));
        WaitForFrame(() => push.IsEffectivelyEnabled);
        ((ICommand)toggleB.ToggleEnabledCommand).Execute(null);
        CheckColor("color_warning_button");
        Click(push);
        AwaitOnDispatcher(main.CurrentDeployment);
        WaitForFrame(() => push.IsEffectivelyEnabled);
        Assert.True(main.IsAutoPushPaused);
        Assert.Equal(2, Directory.GetFiles(GamePathUtils.GetAddonsPath(settings.GamePath)).Length);
        Assert.Single(alerts);
        var time = main.LastPushDateTime;
        var id = a.Root.TryGetLastPushSnapshot()!.Digest;
        Click(side);
        AwaitOnDispatcher(main.CurrentDeployment);
        Click(push);
        Assert.Equal(time, main.LastPushDateTime);
        Assert.Single(alerts);

        backend.Fail = true;
        ((ICommand)toggleB.ToggleEnabledCommand).Execute(null);
        Click(push);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.True(main.IsPushError);
        Assert.True(main.IsAutoPushPaused);
        Assert.Equal(Texts.AutoPushPermission, alerts.Last());
        Assert.Equal(time, main.LastPushDateTime);
        Assert.Equal(id, a.Root.TryGetLastPushSnapshot()!.Digest);
        CheckBlocked();
        CheckColor("color_danger_button");
        settings.SaveAutoPush(false, 5000);
        Dispatcher.UIThread.RunJobs();
        Assert.True(main.CanRollbackPush);
        Assert.True(preview.IsEffectivelyEnabled);
        Assert.Same(main.RollbackPushCommand, side.Command);
        Assert.Same(window.FindResource("icon_undo"), icon.Data);
        Assert.Equal(0, rotation.Angle);
        Assert.False(window.SyncMotion.IsRunning);
        Assert.True(settings.ShowPushPreview);
        Assert.False(main.IsPushError);
        Click(push);
        WaitForFrame(() => window.OwnedWindows.Count > 0);
        var manualPreview = Assert.IsType<GuiViews.DeploymentWindow>(Assert.Single(window.OwnedWindows));
        Assert.False(settings.CanChangeAutoPushMode);
        manualPreview.Close(Models.DeploymentDecision.Cancel);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.True(settings.CanChangeAutoPushMode);
    });

    private static void CheckAutoPushTotals() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var alerts = new List<string>();
        main.AutoPushNotice += (_, message) => alerts.Add(message);
        main.AppSettings.SaveAutoPush(true, 200);
        AwaitOnDispatcher(main.CurrentDeployment);
        SetActive(window, true);
        var icon = window.FindControl<PathIcon>("pushSideIcon")!;
        var rotation = Assert.IsType<RotateTransform>(icon.RenderTransform);
        void Toggle(LocalVpkAddon addon, int added, int removed, int deployed)
        {
            var previous = backend.Attempts;
            ((ICommand)new Models.AddonNodeSimpleViewModel(addon).ToggleEnabledCommand).Execute(null);
            if (previous == 0)
            {
                WaitForFrame(() => main.IsPushing && window.SyncMotion.Speed >= 350);
                Assert.Same(rotation, icon.RenderTransform);
                backend.Release.SetResult();
            }
            WaitForFrame(() => backend.Attempts > previous && main.CurrentDeployment.IsCompleted);
            if (previous == 0)
            {
                Assert.Same(rotation, icon.RenderTransform);
                Assert.True(window.SyncMotion.IsRunning && !window.SyncMotion.IsPushing);
                var angle = rotation.Angle;
                WaitForFrame(() => window.SyncMotion.Speed == 45);
                Assert.NotEqual(angle, rotation.Angle);
            }
            Assert.Equal(string.Format(Texts.AutoPushDone, added, removed, deployed,
                Gui::FireAxe.Utils.GetReadableBytes(3 * deployed)), Assert.Single(alerts));
            alerts.Clear();
        }
        Toggle(a, 1, 0, 1);
        Toggle(b, 1, 0, 2);
        Toggle(b, 0, 1, 1);
        Toggle(a, 0, 1, 0);
    });

    private static void CheckAutoPushDependencies() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var settings = main.AppSettings;
        settings.IsAutoEnableDependenciesOnCheck = true;
        a.AddDependentAddon(b.Id);
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        // Deliberately invoke a real synchronous repair inside the command boundary.
        Models.AutoPushCoordinator.Edit(a.Root, () => { a.IsEnabled = true; a.CheckDependencies(); });
        Assert.True(b.IsEnabled);
        Assert.Equal(Models.AutoPushPause.PendingChanges, main.AutoPush.Pause);
        AwaitOnDispatcher(main.AutoPush.PushNowAsync());
        Assert.Equal(0, backend.Attempts);

        settings.SaveAutoPush(false, 5000);
        settings.IsAutoEnableDependenciesOnCheck = false;
        a.IsEnabled = b.IsEnabled = false;
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        var view = new GuiViews.AddonNodeDependenciesView { DataContext = new Models.AddonNodeDependenciesViewModel(a) };
        var owner = new Window { Content = view };
        ShowHidden(owner);
        try
        {
            ((ICommand)new Models.AddonNodeSimpleViewModel(a).ToggleEnabledCommand).Execute(null);
            Assert.False(b.IsEnabled);
            Click(view.FindControl<Button>("enableAllDependenciesButton")!);
            Assert.True(b.IsEnabled);
            Assert.Equal(Models.AutoPushPhase.Debouncing, main.AutoPush.Phase);
            backend.Release.SetResult();
            Click(window.FindControl<Button>("pushMainButton")!);
            AwaitOnDispatcher(main.CurrentDeployment);
            Assert.True(main.AutoPush.Verified);
            Assert.Equal(1, backend.Attempts);
            Assert.Equal(2, Directory.GetFiles(GamePathUtils.GetAddonsPath(settings.GamePath)).Length);
        }
        finally { owner.Close(); }
    });

    private static void CheckAutoPushDrain() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var settings = main.AppSettings;
        var root = a.Root;
        var game = root.GamePath;
        var newGame = game + "-B";
        Directory.CreateDirectory(GamePathUtils.GetAddonsPath(newGame));
        var newLibrary = Directory.CreateDirectory(root.DirectoryPath + "-B").FullName;
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        ((ICommand)new Models.AddonNodeSimpleViewModel(a).ToggleEnabledCommand).Execute(null);
        Click(window.FindControl<Button>("pushMainButton")!);
        WaitForFrame(() => main.IsPushing);
        ((ICommand)new Models.AddonNodeSimpleViewModel(b).ToggleEnabledCommand).Execute(null);
        settings.GamePath = newGame;
        Assert.Equal(game, root.GamePath);
        Assert.Equal(Models.AutoPushPhase.Finishing, main.AutoPush.Phase);
        var switching = main.OpenDirectoryAsync(newLibrary);
        Dispatcher.UIThread.RunJobs();
        Assert.False(switching.IsCompleted);
        Assert.True(root.IsValid);
        Assert.Same(root, main.AddonRoot);
        backend.Release.SetResult();
        AwaitOnDispatcher(switching);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.Equal(newLibrary, main.AddonRoot!.DirectoryPath);
        Assert.Equal(newGame, main.AddonRoot.GamePath);
        Assert.False(main.AutoPush.Pending);
        Assert.True(main.AutoPush.Verified);
        Assert.Null(main.LastPushDateTime);
        Assert.Equal(1, backend.Attempts);
        Assert.Single(Directory.GetFiles(GamePathUtils.GetAddonsPath(game)));
        Assert.Empty(Directory.GetFiles(GamePathUtils.GetAddonsPath(newGame)));
    });

    private static void CheckAutoPushViews() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var settings = main.AppSettings;
        var explorer = main.AddonNodeExplorerViewModel!;
        settings.IsTileVirtualizationEnabled = true;
        settings.IsUiAnimationEnabled = false;
        GuiViews.Motion.NotifySettingChanged(false);
        for (int i = 0; i < 100; i++)
        {
            var mod = AddonNode.Create<LocalVpkAddon>(a.Root);
            mod.IsEnabled = false;
            mod.Name = $"Track {i:000}";
            File.WriteAllBytes(mod.FullFilePath, [1, 2, 3]);
        }
        explorer.SearchText = "Track";
        WaitForFrame(() => explorer.CurrentNodes.Count == 100);
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        backend.Release.SetResult();
        var search = window.GetVisualDescendants().OfType<TextBox>().First(x => x.Name == "searchTextBox");
        var push = window.FindControl<Button>("pushMainButton")!;
        SetActive(window, true);
        void CheckList(Models.AddonNodeListItemViewKind kind, string name)
        {
            settings.AddonNodeListItemViewKind = kind;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var list = window.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == name);
            var selected = explorer.CurrentNodes[70];
            explorer.SelectNode(selected);
            list.ScrollIntoView(70);
            WaitForFrame(() => list.ContainerFromIndex(70) != null);
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            WaitForFrame(() => scroll.Offset.Y > 0);
            var cell = list.ContainerFromIndex(70)!;
            var toggle = cell.GetVisualDescendants().OfType<GuiViews.AddonNodeEnableButton>().First();
            var details = window.GetVisualDescendants().OfType<GuiViews.AddonNodeView>().First(v => v.Name == "addonNodeView");
            var selectedDetails = details.DataContext;
            var items = list.ItemsSource;
            var offset = scroll.Offset;
            Assert.NotNull(selectedDetails);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 99);
            Click(toggle.FindControl<Button>("button")!);
            Assert.True(main.AutoPush.Pending);
            Assert.True(search.Focus());
            ((ICommand)main.PushCommand).Execute(null);
            AwaitOnDispatcher(main.CurrentDeployment);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(main.AutoPush.Verified);
            Assert.True(search.IsFocused);
            Assert.Equal("Track", explorer.SearchText);
            Assert.Same(selected, explorer.SelectedNode);
            Assert.Same(selectedDetails, details.DataContext);
            Assert.Same(items, list.ItemsSource);
            Assert.Same(cell, list.ContainerFromIndex(70));
            Assert.Equal(offset, scroll.Offset);
        }
        CheckList(Models.AddonNodeListItemViewKind.MediumTile, "tileListBox");
        CheckList(Models.AddonNodeListItemViewKind.Grid, "gridListBox");
        Assert.Equal(2, backend.Attempts);
        var gameDir = GamePathUtils.GetAddonsPath(a.Root.GamePath);
        Assert.Empty(Directory.GetFiles(gameDir));
        settings.SaveAutoPush(false, 5000);
        using var decision = main.ConfirmRollbackInteraction.RegisterHandler(context =>
        {
            Assert.False(settings.CanChangeAutoPushMode);
            Assert.Throws<InvalidOperationException>(() => settings.SaveAutoPush(true, 5000));
            context.SetOutput(true);
        });
        Click(window.FindControl<Button>("pushSideButton")!);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.Single(Directory.GetFiles(gameDir));
        Assert.False(main.CanRollbackPush);
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.Equal(Models.AutoPushPause.PendingChanges, main.AutoPush.Pause);
        AwaitOnDispatcher(main.AutoPush.PushNowAsync());
        Assert.Equal(2, backend.Attempts);
        Assert.Single(Directory.GetFiles(gameDir));
    });

    private static void CheckAutoPushChanges() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var settings = main.AppSettings;
        var root = a.Root;
        var group = AddonNode.Create<AddonGroup>(root);
        group.Name = "Destination";
        group.IsEnabled = false;
        Directory.CreateDirectory(group.FullFilePath);
        var enabledGroup = AddonNode.Create<AddonGroup>(root);
        enabledGroup.Name = "EnabledDestination";
        enabledGroup.IsEnabled = true;
        Directory.CreateDirectory(enabledGroup.FullFilePath);
        var reference = AddonNode.Create<RefAddonNode>(root);
        reference.Name = "Reference";
        reference.SourceAddonId = a.Id;
        reference.IsEnabled = false;
        var enabledReference = AddonNode.Create<RefAddonNode>(root);
        enabledReference.Name = "EnabledReference";
        enabledReference.SourceAddonId = b.Id;
        enabledReference.IsEnabled = false;
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root);
        workshop.Name = "Workshop";
        workshop.IsEnabled = false;
        Directory.CreateDirectory(workshop.FullFilePath);
        Dispatcher.UIThread.RunJobs();
        var toggle = (ICommand)new Models.AddonNodeSimpleViewModel(a).ToggleEnabledCommand;
        void Unchanged(Action edit)
        {
            settings.SaveAutoPush(true, 5000);
            AwaitOnDispatcher(main.CurrentDeployment);
            Assert.True(main.AutoPush.Verified);
            toggle.Execute(null);
            Assert.True(main.AutoPush.Pending);
            edit();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Models.AutoPushPause.None, main.AutoPush.Pause);
            Assert.True(main.AutoPush.Pending);
            settings.SaveAutoPush(false, 5000);
            a.IsEnabled = false;
        }
        Unchanged(() => b.Name = "RenamedDisabled");
        Unchanged(() => b.MoveTo(group));
        Unchanged(() => reference.SourceAddonId = b.Id);
        Unchanged(() => AddonNode.Create<AddonGroup>(root).IsEnabled = false);
        Unchanged(() => AwaitOnDispatcher(reference.DestroyAsync()));

        void Mixed(Action edit, Action? cleanup = null)
        {
            settings.SaveAutoPush(true, 5000);
            AwaitOnDispatcher(main.CurrentDeployment);
            Assert.True(main.AutoPush.Verified);
            var listPath = GamePathUtils.GetAddonListPath(root.GamePath);
            var listBefore = File.Exists(listPath) ? File.ReadAllText(listPath) : null;
            toggle.Execute(null);
            Assert.True(main.AutoPush.Pending);
            edit();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Models.AutoPushPause.PendingChanges, main.AutoPush.Pause);
            AwaitOnDispatcher(main.AutoPush.PushNowAsync());
            Assert.Equal(0, backend.Attempts);
            Assert.Null(main.LastPushDateTime);
            Assert.Equal(listBefore, File.Exists(listPath) ? File.ReadAllText(listPath) : null);
            settings.SaveAutoPush(false, 5000);
            a.IsEnabled = false;
            cleanup?.Invoke();
        }
        Mixed(() => a.Name = "RenamedEnabled");
        Mixed(() => a.MoveTo(enabledGroup), () => a.MoveTo(null));
        Mixed(() => enabledReference.IsEnabled = true, () => enabledReference.IsEnabled = false);
        enabledReference.IsEnabled = true;
        Dispatcher.UIThread.RunJobs();
        root.Push();
        Mixed(() => enabledReference.SourceAddonId = a.Id, () =>
        {
            enabledReference.SourceAddonId = b.Id;
            enabledReference.IsEnabled = false;
            root.Push();
        });
        enabledReference.IsEnabled = true;
        Dispatcher.UIThread.RunJobs();
        root.Push();
        Mixed(() => AwaitOnDispatcher(enabledReference.DestroyAsync()), () => root.Push());
        LocalVpkAddon? extra = null;
        Mixed(() =>
        {
            extra = AddonNode.Create<LocalVpkAddon>(root);
            extra.Name = "ExtraEnabled";
            File.WriteAllBytes(extra.FullFilePath, [9, 8, 7]);
            extra.IsEnabled = true;
        }, () =>
        {
            if (extra is { IsValid: true })
            {
                extra.IsEnabled = false;
                AwaitOnDispatcher(extra.DestroyAsync());
            }
            root.Push();
        });
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        ((ICommand)new Models.AddonNodeSimpleViewModel(workshop).ToggleEnabledCommand).Execute(null);
        Assert.Equal(Models.AutoPushPause.MissingFiles, main.AutoPush.Pause);
        File.WriteAllBytes(Path.Join(workshop.FullFilePath, "download.vpk"), [2, 4, 6]);
        typeof(WorkshopVpkAddon).GetProperty("CurrentVpkFileName", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(workshop, "download.vpk");
        Dispatcher.UIThread.RunJobs();
        ((ICommand)main.PushCommand).Execute(null);
        Assert.Equal(0, backend.Attempts);
        Assert.Equal(Models.AutoPushPause.MissingFiles, main.AutoPush.Pause);
        backend.Release.SetResult();
        Click(window.FindControl<Button>("pushSideButton")!);
        Click(window.FindControl<Button>("pushMainButton")!);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.True(main.AutoPush.Verified);
        Assert.Equal(1, backend.Attempts);
        var link = Assert.Single(Directory.GetFiles(GamePathUtils.GetAddonsPath(root.GamePath)));
        Assert.Equal(workshop.VpkFilePath, new FileInfo(link).LinkTarget);
    });

    private static void CheckAutoPushOrigins() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var explorer = main.AddonNodeExplorerViewModel!;
        var settings = main.AppSettings;
        settings.ShowPushPreview = false;
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        var nodes = explorer.CurrentNodes;
        explorer.SelectNodes([a, b]);
        Dispatcher.UIThread.RunJobs();
        ((ICommand)explorer.EnableCommand).Execute(null);
        Assert.True(a.IsEnabled && b.IsEnabled);
        Assert.True(main.AutoPush.Pending);
        Assert.Equal(Models.AutoPushPhase.Debouncing, main.AutoPush.Phase);
        Assert.Same(nodes, explorer.CurrentNodes);
        Assert.Equal([a, b], explorer.SelectedNodes.ToArray());
        a.Priority++;
        Assert.Equal(Models.AutoPushPause.PendingChanges, main.AutoPush.Pause);
        AwaitOnDispatcher(main.AutoPush.PushNowAsync());
        Assert.Equal(0, backend.Attempts);
        Assert.Null(main.LastPushDateTime);
        Assert.Empty(window.OwnedWindows);
        ((ICommand)main.PushCommand).Execute(null);
        WaitForFrame(() => main.AutoPush.Verified);
        Assert.NotNull(main.LastPushDateTime);
        Assert.True(main.AutoPush.Verified);
        settings.SaveAutoPush(false, 5000);
        Assert.False(settings.ShowPushPreview);
        a.IsEnabled = b.IsEnabled = false;
        main.AddonRoot!.Push();
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        a.IsEnabled = true;
        Assert.True(main.IsAutoPushPaused);
        Assert.Equal(0, backend.Attempts);
        settings.SaveAutoPush(false, 5000);
        Assert.True(main.IsPushDirty);
    });

    private static void CheckAutoPushArchiveImportRecovery() => WithAutoPush((window, main, manager, backend, a, b) =>
    {
        var settings = main.AppSettings;
        var explorer = main.AddonNodeExplorerViewModel!;
        var root = a.Root;
        var addonsDir = GamePathUtils.GetAddonsPath(root.GamePath);
        settings.ShowPushPreview = true;
        settings.SaveAutoPush(true, 5000);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.True(main.AutoPush.Verified);

        using var sourceDir = new TempDirectory();
        var zipPath = Path.Join(sourceDir.Path, "ImportedPack.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("packed_mod.vpk");
            using var stream = entry.Open();
            stream.Write([1, 2, 3, 4]);
        }

        using var importNotice = explorer.ShowImportResultInteraction.RegisterHandler(context => context.SetOutput(System.Reactive.Unit.Default));
        using var summaryNotice = explorer.ShowDropImportSummaryInteraction.RegisterHandler(context => context.SetOutput(System.Reactive.Unit.Default));
        AwaitOnDispatcher(explorer.ImportDroppedFilesAsync([zipPath]));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Models.AutoPushPause.None, main.AutoPush.Pause);
        Assert.True(main.AutoPush.Verified);

        var imported = root.GetDescendants().OfType<LocalVpkAddon>().Single(n => n.Name == "packed_mod");
        Models.AutoPushCoordinator.Edit(root, () =>
        {
            if (imported.Group is { } importedGroup) importedGroup.IsEnabled = true;
            imported.IsEnabled = true;
        });
        Dispatcher.UIThread.RunJobs();
        Assert.True(imported.IsEnabledInHierarchy);
        Assert.True(main.AutoPush.Pending);

        var push = window.FindControl<Button>("pushMainButton")!;
        var side = window.FindControl<Button>("pushSideButton")!;
        backend.Release.TrySetResult();
        Click(push);
        AwaitOnDispatcher(main.CurrentDeployment);
        WaitForFrame(() => main.AutoPush.Verified);
        Assert.True(main.AutoPush.Verified);
        Assert.Single(Directory.GetFiles(addonsDir));

        AwaitOnDispatcher(b.DestroyAsync());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Models.AutoPushPause.None, main.AutoPush.Pause);
        Assert.True(main.AutoPush.Verified);

        Button DialogButton(GuiViews.DeploymentWindow dialog, string label) =>
            dialog.GetVisualDescendants().OfType<Button>().First(btn => Equals(btn.Content, label));

        void RunPreview(string buttonLabel)
        {
            Click(push);
            WaitForFrame(() => window.OwnedWindows.OfType<GuiViews.DeploymentWindow>().Any());
            var dialog = window.OwnedWindows.OfType<GuiViews.DeploymentWindow>().Single();
            WaitForFrame(() => DialogButton(dialog, buttonLabel).IsEffectivelyEnabled);
            Click(DialogButton(dialog, buttonLabel));
            AwaitOnDispatcher(main.CurrentDeployment);
        }

        File.Delete(imported.FullFilePath);
        AwaitOnDispatcher(imported.DestroyAsync());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Models.AutoPushPause.PendingChanges, main.AutoPush.Pause);
        Assert.True(main.AutoPush.NeedsManualSync);
        Assert.True(main.CanPreviewDeployment);

        Click(side);
        AwaitOnDispatcher(main.CurrentDeployment);
        Assert.Equal(Models.AutoPushPause.PendingChanges, main.AutoPush.Pause);

        RunPreview(Texts.Cancel);
        Assert.Equal(Models.AutoPushPause.PendingChanges, main.AutoPush.Pause);
        Assert.Single(Directory.GetFiles(addonsDir));

        RunPreview(Texts.Push);
        WaitForFrame(() => main.AutoPush.Verified);
        Assert.True(main.AutoPush.Verified);
        Assert.Empty(Directory.GetFiles(addonsDir));
    });
}

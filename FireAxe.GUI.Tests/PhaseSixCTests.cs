using AwAUI;
using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using FireAxe.Views;
using Xunit;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Tests;

internal sealed partial class NoticeHarness(bool animations, ManualUIClock? clock = null) : Component
{
    internal NoticeService Service { get; private set; } = null!;
    internal int Builds { get; private set; }
    protected override void OnMount()
    {
        if (clock != null) Root!.Clock = clock;
        Service = new NoticeService(Root!.Clock!);
        Service.Changed += Invalidate;
    }
    protected override void OnUnmount() => Service.Dispose();
    protected override Node Build()
    {
        Builds++;
        var host = new Div { Class = "fa-toast-host" };
        if (Service != null)
            foreach (var item in Service.Active)
                host.Children.Add(new NoticeToast
                {
                    Notice = item, Key = item, Row = host.Children.Count,
                    UndoLabel = Texts.UndoRecursive, Animations = animations
                });
        return new Div { Class = "fa-root dark", Children = { host } };
    }
}

public sealed class PhaseSixCTests
{
    private static Element Find(HeadlessView view, string css) => Assert.Single(view.Elements, e => e.HasClass(css));
    private static SvgElement Icon(Element badge) => Assert.IsType<SvgElement>(Assert.Single(badge.Children));

    [Fact]
    public void SemanticCardsHaveAccessibleActionsAndDismissWithoutInvokingThem()
    {
        var host = new NoticeHarness(false);
        using var view = new HeadlessView(host);
        int invoked = 0;
        foreach (var kind in Enum.GetValues<NoticeKind>())
        {
            var primary = kind == NoticeKind.Warning;
            var item = host.Service.ShowAction("Result", primary ? Texts.Retry : Texts.Details, () => invoked++,
                false, kind, primary ? NoticeActionStyle.Primary : NoticeActionStyle.Ghost, "Full details");
            view.Frame();
            var card = Find(view, "fa-toast");
            Assert.True(card.HasClass("fa-toast-" + kind.ToString().ToLowerInvariant()));
            Assert.Equal(336, card.BoundingRect.Width);
            Assert.Equal(80, card.BoundingRect.Height);
            Assert.Equal(28, Find(view, "fa-toast-badge").BoundingRect.Width);
            var svg = Icon(Find(view, "fa-toast-badge"));
            Assert.Same(kind switch { NoticeKind.Success => Icons.Checkmark, NoticeKind.Info => Icons.Info, _ => Icons.Warning }, svg.Document);
            Assert.Equal(16, svg.BoundingRect.Height);
            Assert.True(Find(view, "fa-toast-action").HasClass(primary ? "primary" : "ghost"));
            var dismiss = Find(view, "fa-toast-dismiss");
            Assert.Equal(Role.Button, dismiss.Role);
            Assert.Equal(Texts.Dismiss, dismiss.AriaLabel);
            Assert.Equal(26, dismiss.BoundingRect.Width);
            Assert.Equal(2, Find(view, "fa-toast-track").BoundingRect.Height);
            view.Click(dismiss);
            item.Undo();
            Assert.Empty(host.Service.Active);
        }
        Assert.Equal(0, invoked);
        host.Service.Show("Undo", () => invoked++);
        view.Frame();
        Assert.True(Find(view, "fa-toast-action").HasClass("primary"));
        Assert.True(Find(view, "fa-toast").Focus());
        view.Window.TypeKey(PhysicalKey.Enter);
        view.Frame();
        Assert.Equal(1, invoked);
        Assert.Empty(host.Service.Active);
    }

    [Fact]
    public void FillTracksTimeWithoutRebuildingAndWaitsForBothHoverAndFocusToLeave()
    {
        var host = new NoticeHarness(false);
        using var view = new HeadlessView(host);
        host.Service.Show("One", () => { }, duration: TimeSpan.FromSeconds(10));
        view.Frame();
        var card = Find(view, "fa-toast");
        var fill = Find(view, "fa-toast-fill");
        int builds = host.Builds;
        view.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, fill.VisualOverride.OriginX);
        Assert.InRange(fill.VisualOverride.ScaleX, .79f, .81f);
        Assert.Equal(builds, host.Builds);
        Assert.Same(fill, Find(view, "fa-toast-fill"));
        var pos = card.GetBoundingClientRect();
        view.Pointer(RawPointerEventType.Move, new Point(pos.Left + 12, pos.Top + 12), PointerButtons.None, PointerButtons.None);
        var item = Assert.Single(host.Service.Active);
        Assert.True(item.Paused);
        Assert.True(Find(view, "fa-toast-action").Focus());
        view.Pointer(RawPointerEventType.Move, new Point(1, 1), PointerButtons.None, PointerButtons.None);
        float paused = fill.VisualOverride.ScaleX;
        view.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(paused, fill.VisualOverride.ScaleX);
        Assert.True(item.Paused);
        view.Root.FocusManager.ClearFocus();
        view.Advance(TimeSpan.FromSeconds(1));
        Assert.InRange(fill.VisualOverride.ScaleX, paused - .101f, paused - .099f);
        item.SetProgress(1.4);
        Assert.Equal(1, fill.VisualOverride.ScaleX);
        item.SetProgress(.42);
        Assert.Equal(.42f, fill.VisualOverride.ScaleX);
        item.SetProgress(-1);
        Assert.Equal(0, fill.VisualOverride.ScaleX);
        view.Advance(TimeSpan.FromSeconds(8));
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-toast"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExitOwnsSlotUntilReflowAndNeverDispatchesTwice(bool motion)
    {
        var host = new NoticeHarness(motion);
        using var view = new HeadlessView(host);
        int invoked = 0;
        host.Service.Show("First", () => invoked++);
        host.Service.Show("Second", kind: NoticeKind.Info);
        view.Frame();
        var first = Find(view, "fa-toast-success");
        var other = Find(view, "fa-toast-info");
        var y = other.BoundingRect.Top;
        if (motion)
        {
            Assert.InRange(first.VisualOverride.TranslateX, 10, 20);
            view.Advance(TimeSpan.FromMilliseconds(100));
            Assert.InRange(first.VisualOverride.Opacity, .82f, .99f);
            view.Advance(TimeSpan.FromMilliseconds(110));
            Assert.Equal(0, first.VisualOverride.TranslateX);
        }
        var original = host.Service.Active[0];
        Assert.True(first.Focus());
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Frame();
        original.Undo();
        Assert.Equal(0, invoked);
        if (motion)
        {
            Assert.True(first.HasClass("exiting"));
            view.Advance(TimeSpan.FromMilliseconds(60));
            Assert.InRange(first.VisualOverride.Opacity, .5f, .99f);
            Assert.Equal(y, other.BoundingRect.Top);
            view.Advance(TimeSpan.FromMilliseconds(100));
            view.Frame();
            Assert.True(other.VisualOverride.TranslateY > 0);
            view.Advance(TimeSpan.FromMilliseconds(210));
        }
        Assert.Same(other, Find(view, "fa-toast"));
        Assert.Equal(0, other.VisualOverride.TranslateY);
        Assert.Equal(90, y - other.BoundingRect.Top);
    }

    [Fact]
    public void ShrunkSlotsRetainRemainingTimeAndDisposalCancelsQueuedActions()
    {
        var clock = new ManualUIClock();
        using var service = new NoticeService(clock);
        service.Show("A");
        service.Show("B");
        service.Show("C");
        var queued = service.ShowAction("D", "Details", () => Assert.Fail("Queued callback fired"), false);
        clock.Advance(TimeSpan.FromSeconds(1));
        service.SetAvailableHeight(120);
        Assert.Single(service.Active);
        clock.Advance(TimeSpan.FromSeconds(2));
        service.SetAvailableHeight(202);
        Assert.Equal(["A", "B"], service.Active.Select(n => n.Text));
        Assert.Equal(TimeSpan.FromSeconds(4), service.Active[1].Remaining);
        service.SetAvailableHeight(800);
        Assert.Equal(["A", "B", "C"], service.Active.Select(n => n.Text));
        Assert.Equal(TimeSpan.FromSeconds(8), queued.Remaining);
        queued.Undo();
        service.Dispose();
        Assert.Equal(0, clock.PendingCount);
        Assert.False(queued.CanUndo);
        queued.Undo();
    }

    [Fact]
    public void HiddenOrUnmountedCardsReleaseFrameCallbacksAndTimers()
    {
        var clock = new ManualUIClock();
        var host = new NoticeHarness(true, clock);
        using (var view = new HeadlessView(host))
        {
            host.Service.Show("Visible");
            view.Frame();
            Assert.True(clock.PendingCount >= 2);
            view.Window.SendStateChanged(WindowState.Minimized);
            view.Frame();
            clock.Advance(TimeSpan.FromMilliseconds(60));
            Assert.Equal(1, clock.PendingCount); // Only the lifetime deadline remains.
            view.Window.SendStateChanged(WindowState.Normal);
            view.Frame();
            Assert.True(clock.PendingCount >= 2);
            host.Service.Active[0].Dismiss();
            Assert.True(clock.PendingCount > 0);
        }
        Assert.Equal(0, clock.PendingCount);
    }

    [Fact]
    public void RenewKeepsTheSameFocusedCardAndClampsLongText()
    {
        var host = new NoticeHarness(false);
        using var view = new HeadlessView(host);
        host.Service.ShowAutoPushSuccess("Short", false);
        view.Frame();
        var card = Find(view, "fa-toast");
        Assert.True(card.Focus());
        string summary = string.Join(" ", Enumerable.Repeat("long text", 40));
        host.Service.ShowAutoPushSuccess(summary, false);
        view.Frame();
        Assert.Same(card, Find(view, "fa-toast"));
        Assert.Same(card, view.Root.FocusManager.FocusedElement);
        Assert.Equal(summary, Find(view, "fa-toast-text").TextContent);
        Assert.InRange(Find(view, "fa-toast-text").BoundingRect.Height, 55, 58);
        Assert.Equal(3, Find(view, "fa-toast-text").ComputedStyle!.WebkitLineClamp);
        Assert.Equal(1, Find(view, "fa-toast-fill").VisualOverride.ScaleX);
    }

    [Fact]
    public void NonDismissibleCardHasNoCloseAndExpiresOnItsOwnClock()
    {
        var host = new NoticeHarness(false);
        using var view = new HeadlessView(host);
        host.Service.Show("Status", canDismiss: false);
        view.Frame();
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-toast-dismiss"));
        Find(view, "fa-toast").Focus();
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Frame();
        Assert.Single(host.Service.Active);
        view.Root.FocusManager.ClearFocus();
        view.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(host.Service.Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DialogSemanticsFocusAndCloseAreImmediateWithoutDesktopHandle(bool motion)
    {
        foreach (var semantic in Enum.GetValues<FireAxeDialogSemantic>())
        {
            var replies = new List<bool>();
            using var view = new HeadlessView(new FireAxeDialogContent(new AppState { Animations = motion },
                "Title", "Body", semantic, replies.Add));
            Assert.Equal("Title", Find(view, "fa-dialog-title").TextContent);
            var close = Find(view, "fa-dialog-close");
            Assert.Equal(Role.Button, close.Role);
            Assert.Equal(Texts.Close, close.AriaLabel);
            Assert.Equal(28, close.BoundingRect.Width);
            var badge = Find(view, "fa-dialog-badge");
            Assert.Equal(32, badge.BoundingRect.Width);
            Assert.Equal(32, badge.BoundingRect.Height);
            var icon = Icon(badge);
            Assert.Equal(18, icon.BoundingRect.Width);
            Assert.Same(semantic switch
            {
                FireAxeDialogSemantic.Confirm => Icons.Question,
                FireAxeDialogSemantic.Success => Icons.Enabled,
                FireAxeDialogSemantic.Warning or FireAxeDialogSemantic.Danger => Icons.Warning,
                FireAxeDialogSemantic.Error or FireAxeDialogSemantic.Exception => Icons.Dismiss,
                _ => Icons.Info
            }, icon.Document);
            var buttons = Find(view, "fa-dialog-footer").Children.ToArray();
            Assert.All(buttons, b =>
            {
                Assert.Equal(Role.Button, b.Role);
                Assert.True(b.HasClass("fa-dialog-btn"));
                Assert.True(b.BoundingRect.Width >= 80);
            });
            Assert.Same(Assert.Single(buttons, b => b.HasClass("primary")), view.Root.FocusManager.FocusedElement);
            if (semantic == FireAxeDialogSemantic.Danger) Assert.True(buttons[0].HasClass("danger"));
            if (semantic == FireAxeDialogSemantic.Confirm) Assert.False(buttons[1].HasClass("primary"));
            Assert.False(Find(view, "fa-dialog").HasVisualOverride);
            view.Window.TypeKey(PhysicalKey.Enter);
            view.Window.TypeKey(PhysicalKey.Escape);
            view.Click(close);
            Assert.Equal([semantic != FireAxeDialogSemantic.Danger, false, false], replies);
        }
    }

    [Fact]
    public void DialogMotionUsesOneResultAndReleasesPendingFrames()
    {
        using var view = new HeadlessView(new Div { Class = "surface" });
        var surface = Find(view, "surface");
        var clock = new ManualUIClock();
        using var animation = new DialogAnimation(clock, surface);
        animation.Enter();
        Assert.Equal(.98f, surface.VisualOverride.ScaleX);
        Assert.Equal(0, surface.VisualOverride.Opacity);
        clock.Advance(TimeSpan.FromMilliseconds(95));
        Assert.InRange(surface.VisualOverride.Opacity, .75f, .96f);
        clock.Advance(TimeSpan.FromMilliseconds(120));
        Assert.False(surface.HasVisualOverride);
        var results = new List<int>();
        animation.Exit(() => results.Add(42));
        animation.Exit(() => results.Add(-1));
        clock.Advance(TimeSpan.FromMilliseconds(70));
        Assert.Empty(results);
        Assert.InRange(surface.VisualOverride.ScaleX, .99f, 1);
        clock.Advance(TimeSpan.FromMilliseconds(90));
        Assert.Equal([42], results);
        Assert.Equal(0, clock.PendingCount);
        using var interrupted = new DialogAnimation(clock, surface);
        interrupted.Enter();
        interrupted.Exit(() => results.Add(-2));
        interrupted.Dispose();
        Assert.Equal(0, clock.PendingCount);
        Assert.Equal([42], results);
    }

    [Fact]
    public void CompactOptionsClampWorkAreaAndLeaveToolWindowsResizable()
    {
        using var profile = new TestProfile();
        var router = new ToolWindowManager(new AppState(), null, profile.Paths);
        foreach (var key in new[] { "confirm", "message", "zip-encoding", "save-error", "exception", "push-permission",
            "announcement-retry", "update-error", "startup-error", "dependency-unlink", "workshop-addon", "add-tag" })
        {
            var spec = new AppWindowSpec(key, key, 520, 160, 320, 120, CompactDialog: true);
            var options = router.OptionsFor(spec, new Rect(0, 0, 480, 420));
            Assert.False(options.Resizable);
            Assert.False(options.ShowInTaskbar);
            Assert.Equal(WindowCornerPreference.Round, options.CornerPreference);
            Assert.Equal(WindowDecorations.None, options.Decorations);
            Assert.Equal(WindowStartupLocation.CenterOwner, options.StartupLocation);
            Assert.Equal(SizeToContent.Height, options.SizeToContent);
            Assert.Equal(320, options.MinWidth);
            Assert.Equal(416, options.MaxWidth);
            Assert.Equal(356, options.MaxHeight);
            Assert.Equal(416, options.Size.Width);
        }
        foreach (var key in new[] { "licenses", "settings-key", "node-picker", "deployment-confirm", "workshop-dependencies",
            "workshop-collection", "workshop-updates", "conflict-picker", "import-result", "operations-progress" })
        {
            var options = router.OptionsFor(new(key, key, 700, 500, 480, 320));
            Assert.True(options.Resizable);
            Assert.True(options.ShowInTaskbar);
            Assert.Equal(WindowDecorations.System, options.Decorations);
        }
        var unattended = new ToolWindowManager(new AppState(), null, profile.Paths, true);
        Assert.Equal(WindowStartupLocation.Manual, unattended.OptionsFor(new AppWindowSpec("confirm", "", 520, 160, 320, 120, CompactDialog: true)).StartupLocation);
    }

    [Fact]
    public void NativeRouterSizesShortAndLongDialogsAndNeverStoresCompactPlacement()
    {
        using var profile = new TestProfile();
        var router = new ToolWindowManager(new AppState(), null, profile.Paths);
        var backend = new HeadlessPlatform();
        using var builder = AwAppBuilder.Create().UsePlatform(backend).UseSoftwareRenderer()
            .UseStyleSheet(FluentTheme.StyleSheet).UseStyleSheet(FireAxeTheme.CreateStyleSheet())
            .UseShutdownMode(ShutdownMode.OnExplicitShutdown).UseSynchronizationContext(false);
        var app = new WindowTests.TestApplication(router, backend, (main, windows) =>
        {
            var dialogs = new AwAuiDialogService(main.Platform, router);
            var task = dialogs.ConfirmAsync("Question", "Short?");
            var confirm = Assert.IsType<Window>(windows.Find("confirm"));
            backend.RunFrame();
            backend.RunFrame();
            Assert.False(confirm.Resizable);
            Assert.False(confirm.ShowInTaskbar);
            Assert.InRange(confirm.ClientSize.Height, 135, 195);
            confirm.Close(true);
            Assert.True(task.GetAwaiter().GetResult());
            var message = dialogs.ShowMessageAsync("Message", string.Join("\n", Enumerable.Repeat("Long line", 90)));
            var large = Assert.IsType<Window>(windows.Find("message"));
            backend.RunFrame();
            backend.RunFrame();
            Assert.InRange(large.ClientSize.Height, 420, 530);
            large.Close();
            Assert.True(main.IsShown);
        });
        Assert.Equal(0, builder.RunApplication(app, []));
        app.ThrowIfFailed();
        var store = new WindowPlacementStore(profile.Paths);
        Assert.Null(store.Load("confirm"));
        Assert.Null(store.Load("message"));
    }

    [Fact]
    public void ZipDialogPreviewsNamesAndReturnsReuseChoice()
    {
        ZipNameSelection? result = null;
        var prompt = new ZipNamePrompt("archive.zip", [new(936, "GBK", "武器.vpk"), new(65001, "UTF-8", "utf8.vpk")]);
        var dialog = new ZipNameDialog(new AppState(), prompt, choice => result = choice);
        using var view = new HeadlessView(dialog);
        Assert.Equal("武器.vpk", Assert.Single(view.Elements, e => e.Id == "zipPreview").TextContent);
        Assert.True(Find(view, "fa-dialog-extra").BoundingRect.Height > 60);
        view.Click(view.Elements.First(e => e.AriaLabel == Texts.ZipReuseEncoding));
        Assert.False(dialog.Reuse);
        view.Click(Find(view, "primary"));
        Assert.Equal(new ZipNameSelection(936, false), result);
    }
}

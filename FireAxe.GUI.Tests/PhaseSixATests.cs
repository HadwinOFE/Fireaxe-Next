using System.Xml.Linq;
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
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseSixATests : IDisposable
{
    private readonly TestProfile _profile = new();
    private readonly PhaseThreeRouter _router = new();
    private readonly AppState _state = new() { English = true, Animations = false };
    private readonly bool _english = AppLocalization.IsEnglish;
    private string SettingsFile => Path.Join(_profile.Paths.SettingsDirectory, AppSettings.SettingsFileName);
    private MainAppShell Shell(LibrarySession session, bool unattended = false) =>
        new(session, _state, _router, (_, _) => { }, unattended: unattended);

    public void Dispose()
    {
        _router.Dispose();
        _profile.Dispose();
        AppLocalization.SetEnglish(_english);
    }

    private sealed class FailingSave : ISaveable
    {
        public bool RequestSave { get; set; } = true;
        public int Attempts { get; private set; }
        public void Save()
        {
            if (++Attempts == 1) throw new IOException("disk full");
        }
    }

    [Theory]
    [InlineData(SaveFailureChoice.Discard)]
    [InlineData(SaveFailureChoice.Retry)]
    [InlineData(SaveFailureChoice.Cancel)]
    [InlineData(SaveFailureChoice.Cancel, PhysicalKey.Enter)]
    [InlineData(SaveFailureChoice.Cancel, PhysicalKey.Escape)]
    public async Task SaveFailureActionsRespectExitAndReleaseTheLeaveGate(SaveFailureChoice choice, PhysicalKey? key = null)
    {
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 0);
        using var shell = Shell(session);
        using var saves = new SaveManager();
        var file = new FailingSave();
        saves.Bind(file, null);
        SaveFailureChoice? result = null;
        var leaving = saves.PrepareToLeaveAsync(async (item, error) =>
        {
            var selected = await shell.SaveFailed(item, error);
            result = selected;
            return selected;
        });
        using (var view = new HeadlessView(Assert.IsType<FireAxeDialogContent>(_router.Get<FireAxeDialogContent>())))
        {
            Element Button(string label) => Assert.Single(view.Elements, e => e.AriaLabel == label);
            Assert.True(Button(Texts.DiscardChanges).HasClass("danger"));
            Assert.False(Button(Texts.Retry).HasClass("primary"));
            Assert.True(Button(Texts.Cancel).HasClass("primary"));
            Assert.Contains(view.Elements, e => e.TextContent?.Contains("disk full") == true);
            if (key.HasValue) view.Window.TypeKey(key.Value);
            else view.Click(Button(choice switch
            {
                SaveFailureChoice.Discard => Texts.DiscardChanges,
                SaveFailureChoice.Retry => Texts.Retry,
                _ => Texts.Cancel
            }));
        }
        Assert.Equal(choice != SaveFailureChoice.Cancel, await leaving.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(choice, result);
        Assert.Equal(choice == SaveFailureChoice.Retry ? 2 : 1, file.Attempts);
        Assert.True(await saves.PrepareToLeaveAsync(shell.SaveFailed));
    }

    [Theory]
    [InlineData("protected", false)]
    [InlineData("invalid", false)]
    [InlineData("decrypt", false)]
    [InlineData("protected", true)]
    [InlineData("invalid", true)]
    [InlineData("decrypt", true)]
    public void StartupAlertsRespectInteractiveMode(string reason, bool unattended)
    {
        if (reason == "protected") Directory.CreateDirectory(SettingsFile);
        else File.WriteAllText(SettingsFile, reason == "invalid"
            ? """{"WebProxyAddress":"socks5://localhost:1080"}"""
            : """{"WebProxyAddress":"http://localhost:8080","WebProxyCredentialPassword":"dpapi:invalid"}""");
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 0);
        Assert.Equal(reason != "protected", session.Settings.CanSave);
        Assert.Equal(reason != "protected", session.Settings.Proxy.Invalid);
        Assert.Equal(reason == "decrypt", session.Settings.Proxy.DecryptionFailed);
        using var shell = Shell(session, unattended);
        using var view = new HeadlessView(shell);
        view.Frame();
        var alert = _router.Get<FireAxeDialogContent>();
        if (unattended) { Assert.Null(alert); return; }
        Assert.NotNull(alert);
        Assert.Equal(FireAxeDialogSemantic.Error, alert.Semantic);
        using var dialog = new HeadlessView(alert);
        string expected = reason switch
        {
            "protected" => Texts.SettingsWriteProtected,
            "decrypt" => Texts.WebProxyCredentialPasswordDecryptFailed,
            _ => Texts.ProxyInvalid
        };
        Assert.Contains(dialog.Elements, e => e.TextContent == expected);
        dialog.Click(dialog.Elements.Single(e => e.AriaLabel == Texts.Ok));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HeaderCanAdoptAndCancelSilentCheck(bool closed)
    {
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 0);
        using var shell = Shell(session);
        using var view = new HeadlessView(shell);
        if (closed) view.WaitForMutation(shell.CloseLibraryAsync());
        Assert.Equal(closed, session.Root == null);
        view.Window.SetClientSize(new Size(760, 460));
        shell.Resize(760, 460);
        var pending = new TaskCompletionSource<AppUpdateCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken request = default;
        var check = shell.CheckUpdatesAsync(true, token => pending.Task.WaitAsync(request = token));
        view.Frame();
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-update-pill"));
        await shell.CheckUpdatesAsync(false, _ => throw new InvalidOperationException("Unexpected second request"));
        view.Until(() => view.Elements.Any(e => e.HasClass("fa-update-pill")));
        var pill = Assert.Single(view.Elements, e => e.HasClass("fa-update-pill"));
        Assert.Contains(Texts.CheckingForUpdatesMessage, pill.TextContent);
        var cancel = Assert.Single(view.Elements, e => e.AriaLabel == Texts.CancelUpdateCheck);
        Assert.Equal(Texts.Cancel, cancel.TextContent);
        if (!closed)
        {
            var push = Assert.Single(view.Elements, e => e.HasClass("fa-push-main")).GetBoundingClientRect();
            Assert.InRange(push.Right, 0, 760);
            Assert.True(cancel.GetBoundingClientRect().Right < push.Left);
        }
        view.Click(cancel);
        Assert.True(request.IsCancellationRequested);
        view.Until(() => check.IsCompleted);
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-update-pill"));
        await check;
    }

    [Theory]
    [InlineData(AppSelfUpdatePrepareStatus.Ready)]
    [InlineData(AppSelfUpdatePrepareStatus.RequiresMirrorIntegrityConfirmation)]
    [InlineData(AppSelfUpdatePrepareStatus.IntegrityCheckFailed)]
    public void BackgroundProgressSurvivesToastDismissalAndReopensUpdate(AppSelfUpdatePrepareStatus status)
    {
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 0);
        using var shell = Shell(session);
        using var view = new HeadlessView(shell);
        view.WaitForMutation(shell.CloseLibraryAsync());
        var pending = new TaskCompletionSource<AppSelfUpdatePrepareResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new AppUpdateCheckResult(AppUpdateCheckStatus.UpdateAvailable, "v0.9.1",
            PackageDownloadUrl: "https://example.invalid/test.zip", IsMetadataFromOfficialSource: true);
        var model = new AppUpdateViewModel(session, release, (_, progress, token) =>
        {
            progress.Report(new(42, 100, 1));
            return pending.Task.WaitAsync(token);
        });
        shell.OpenUpdate(model);
        var first = Assert.IsType<AppUpdateWindow>(_router.Get<AppUpdateWindow>());
        var download = model.DownloadAsync();
        first.Dispose();
        view.Until(() => view.Elements.Any(e => e.HasClass("fa-update-link")));
        Element Link() => Assert.Single(view.Elements, e => e.HasClass("fa-update-link"));
        Assert.Contains("42%", Link().TextContent);
        Assert.Single(view.Elements, e => e.HasClass("fa-toast")).Focus();
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Frame();
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-toast"));
        view.Click(Link());
        var reopened = Assert.IsType<AppUpdateWindow>(_router.Get<AppUpdateWindow>());
        Assert.NotSame(first, reopened);
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-update-link"));
        reopened.Dispose();
        pending.SetResult(new(status));
        view.WaitForMutation(download);
        string label = status == AppSelfUpdatePrepareStatus.Ready ? Texts.RestartAndUpdate : Texts.ViewUpdate;
        view.Until(() => view.Elements.Any(e => e.HasClass("fa-update-link") && e.TextContent.Contains(label)));
        view.Click(Link());
        var result = Assert.IsType<AppUpdateWindow>(_router.Get<AppUpdateWindow>());
        Assert.NotSame(reopened, result);
        result.Dispose();
        view.Until(() => view.Elements.Any(e => e.HasClass("fa-update-link") && e.TextContent.Contains(label)));
    }

    [Fact]
    public void LightWindowOptionsAreCorrectBeforeOpening()
    {
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 0);
        _state.Dark = false;
        var windows = new ToolWindowManager(_state, null, _profile.Paths);
        using var shell = new MainAppShell(session, _state, windows, (_, _) => { });
        var app = new FireAxeApplication(session, _state, windows, shell, null, FluentTheme.StyleSheet,
            FireAxeTheme.CreateStyleSheet(), false, null);
        app.Initialize();
        Assert.Equal(WindowTheme.Light, app.MainWindowOptions.Theme);
        Assert.Equal(Color.FromRgb(0xF7, 0xF8, 0xFA), app.MainWindowOptions.TitleBarColor);
        Assert.Equal(Color.FromRgb(0x1D, 0x21, 0x29), app.MainWindowOptions.TitleBarTextColor);
    }

    [Theory]
    [InlineData(false, 150, 90, 100, 60)]
    [InlineData(false, -9000, 90, 220, 150)]
    [InlineData(false, null, null, 220, 150)]
    [InlineData(true, 150, 90, 40, 30)]
    public void FirstUpgradeUsesLegacyPixelPositionUnlessPlacementExists(bool saved, int? x, int? y, int left, int top)
    {
        var placements = new WindowPlacementStore(_profile.Paths);
        if (saved) placements.Save("main", new WindowPlacement(new Point(40, 30), new Size(960, 580), WindowState.Normal));
        else Assert.Null(placements.Load("main"));
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 0);
        session.Settings.MainWindowX = x;
        session.Settings.MainWindowY = y;
        session.Settings.MainWindowWidth = 1000;
        session.Settings.MainWindowHeight = 600;
        var windows = new ToolWindowManager(_state, null, _profile.Paths);
        using var shell = new MainAppShell(session, _state, windows, (_, _) => { });
        var platform = new HeadlessPlatform();
        var area = new Rect(0, 0, 1440, 900);
        platform.HeadlessScreens.SetScreens(new Screen("test", area, area, 1.5, true));
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSoftwareRenderer()
            .UseShutdownMode(ShutdownMode.OnExplicitShutdown).UseSynchronizationContext(false);
        WindowPlacement? initial = null;
        var app = new FireAxeApplication(session, _state, windows, shell, null, FluentTheme.StyleSheet,
            FireAxeTheme.CreateStyleSheet(), false, null, () => platform.Dispatcher.Post(() =>
            {
                initial = windows.Find("main")?.GetPlacement();
                ((DesktopApplicationLifetime)Application.Current!.Lifetime!).Shutdown();
            }));
        Assert.Equal(0, builder.RunApplication(app, []));
        var placement = Assert.IsType<WindowPlacement>(initial);
        Assert.Equal(new Point(left, top), placement.Position);
        Assert.Equal(saved ? new Size(960, 580) : new Size(1000, 600), placement.Size);
        Assert.Equal(placement, placements.Load("main"));
    }

    [Theory]
    [InlineData(null, 400)]
    [InlineData(12d, 320)]
    [InlineData(9000d, 597)]
    public void DetailsWidthClampsAndSplitterCommitRoundTrips(double? preference, int expected)
    {
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 0);
        session.Settings.DetailsPanelWidth = preference;
        using var shell = Shell(session);
        using var view = new HeadlessView(shell);
        Rect Bounds(string css) => Assert.Single(view.Elements, e => e.HasClass(css)).GetBoundingClientRect();
        Assert.Equal(expected, Bounds("fa-inspector").Width);
        session.Settings.RequestSave = false;
        var split = Bounds("fa-splitter");
        var from = new Point(split.Left + 2, split.Top + 24);
        var to = new Point(from.X + expected - 432, from.Y);
        view.Pointer(RawPointerEventType.Down, from, PointerButtons.Left, PointerButtons.Left);
        view.Pointer(RawPointerEventType.Move, to, PointerButtons.None, PointerButtons.Left);
        Assert.False(session.Settings.RequestSave);
        view.Pointer(RawPointerEventType.Up, to, PointerButtons.Left, PointerButtons.None);
        Assert.True(session.Settings.RequestSave);
        Assert.Equal(432, Bounds("fa-inspector").Width);
        session.Settings.Save();
        using var reloaded = new AppSettings(_profile.Paths);
        Assert.Equal(432d, reloaded.DetailsPanelWidth);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContextMenuFlipsOnFirstLayoutBeforeMeasuredCorrection(bool english)
    {
        _state.English = english;
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 1);
        using var shell = Shell(session);
        using var view = new HeadlessView(shell);
        Rect? first = null;
        Rect Bounds() => Assert.Single(view.Elements, e => e.HasClass("fa-context-menu")).GetBoundingClientRect();
        shell.Context(new Point(1100, 680));
        view.Root.RequestAfterLayout(() => first = Bounds());
        view.Frame();
        var initial = Assert.IsType<Rect>(first);
        Assert.InRange(initial.Top, 100, 140);
        Assert.InRange(initial.Bottom, 670, 680);
        view.Frame();
        Assert.InRange(Math.Abs(Bounds().Top - initial.Top), 0, 4);
    }

    [Fact]
    public void AwAuiParsesUiAndMonospaceFamiliesInFallbackOrder()
    {
        using var view = new HeadlessView(new Div
        {
            Class = "fa-root light",
            Children = { new TextBlock("中文 UI"), new TextBlock("LICENSE") { Class = "fa-license-code" } }
        });
        string[] Families(string css) => Assert.Single(view.Elements, e => e.HasClass(css))
            .ComputedStyle!.FontFamily.Families.Select(f => f.Name).ToArray();
        Assert.Equal(["Segoe UI", "Microsoft YaHei UI", "sans-serif"], Families("fa-root"));
        Assert.Equal(["Consolas", "Cascadia Mono", "Courier New", "monospace"], Families("fa-license-code"));
    }

    [Fact]
    public void GuiUsesSharedResourceKeysThroughout()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(root.FullName, "FireAxe.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException("FireAxe.sln");
        var gui = Path.Join(root.FullName, "FireAxe.GUI");
        var resources = Path.Join(gui, "Resources");
        string[] Keys(string name) => XDocument.Load(Path.Join(resources, name)).Descendants("data")
            .Select(e => e.Attribute("name")!.Value).Order(StringComparer.Ordinal).ToArray();
        var keys = Keys("Texts.resx");
        Assert.Equal(Keys("Texts.zh-Hans.resx"), keys);
        Assert.Equal(keys, typeof(Texts).GetProperties().Where(p => p.PropertyType == typeof(string))
            .Select(p => p.Name).Order(StringComparer.Ordinal));
        foreach (var file in Directory.EnumerateFiles(gui, "*", SearchOption.AllDirectories))
        {
            if (Path.GetExtension(file) is not (".cs" or ".awaui") ||
                Path.GetRelativePath(gui, file).Split(Path.DirectorySeparatorChar)[0] is "obj" or "bin") continue;
            Assert.DoesNotContain("ZhEn", File.ReadAllText(file));
        }
    }
}

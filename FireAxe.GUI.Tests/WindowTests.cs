using AwAUI;
using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class WindowTests
{
    [Fact]
    public async Task RouterReusesToolsBlocksModalOwnerAndClosesOnlyBoundWindows()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 4);
        using var icon = IconLoader.TryLoadAppIcon();
        Assert.NotNull(icon);
        var state = new AppState();
        var router = new ToolWindowManager(state, icon, profile.Paths);
        var platform = new HeadlessPlatform();
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSoftwareRenderer()
            .UseShutdownMode(ShutdownMode.OnExplicitShutdown).UseSynchronizationContext(false);
        Task<string?>? result = null;
        var app = new TestApplication(router, platform, (main, windows) =>
        {
            var bound = new AppWindowSpec("bound", "Bound", 500, 350, 200, 100, session.Library);
            var other = new AppWindowSpec("other", "Other", 500, 350, 200, 100);
            int created = 0;
            IAppWindowContent Create() { created++; return new TestContent(); }
            router.OpenOrActivate(bound, Create);
            router.OpenOrActivate(bound, Create);
            Assert.Equal(1, created);
            var child = Assert.IsType<Window>(windows.Find("bound"));
            Assert.Same(main, child.Owner);
            Assert.Same(icon, main.Icon);
            Assert.Same(icon, child.Icon);
            router.OpenOrActivate(other, Create);
            var unbound = Assert.IsType<Window>(windows.Find("other"));
            state.Dark = false;
            state.NotifyChanged();
            Assert.All(windows.Windows, w => Assert.Equal(WindowTheme.Light, w.Theme));
            Assert.All(windows.Windows, w => Assert.Equal(ScrollbarStyle.Overlay, w.Host!.Pipeline.EffectiveScrollbarStyle));

            IDialogService dialogs = new AwAuiDialogService(main.Platform, router);
            Action<string>? finish = null;
            result = dialogs.ShowDialogAsync<string>(other with { Key = "modal" }, close =>
            {
                finish = close;
                return new TestContent();
            });
            Assert.False(result.IsCompleted);
            Assert.True(main.IsModalBlocked);
            var modal = Assert.IsType<Window>(windows.Find("modal"));
            Assert.Same(main, modal.Owner);
            Assert.True(modal.IsModal);
            Assert.Equal(ScrollbarStyle.Overlay, modal.Host!.Pipeline.EffectiveScrollbarStyle);
            finish!("accepted");
            Assert.False(main.IsModalBlocked);

            child.Position = new Point(45, 60);
            child.Resize(new Size(520, 355));
            session.Dispose();
            Assert.True(child.IsClosed);
            Assert.False(unbound.IsClosed);
            Assert.False(main.IsClosed);
        });
        Assert.Equal(0, builder.RunApplication(app, []));
        app.ThrowIfFailed();
        Assert.NotNull(result);
        Assert.Equal("accepted", await result);
        var placements = new WindowPlacementStore(profile.Paths);
        var saved = Assert.IsType<WindowPlacement>(placements.Load("bound"));
        Assert.Equal(new Size(520, 355), saved.Size);
        Assert.Equal(new Point(45, 60), saved.Position);
        Assert.NotNull(placements.Load("main"));
    }

    [Fact]
    public void PlacementRestoresSizeAndMovesLostWindowsOntoTheScreen()
    {
        using var profile = new TestProfile();
        var placements = new WindowPlacementStore(profile.Paths);
        placements.Save("main", new WindowPlacement(new Point(-99999, -99999), new Size(620, 450), WindowState.Minimized));
        var router = new ToolWindowManager(new AppState(), null, profile.Paths);
        var platform = new HeadlessPlatform();
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSoftwareRenderer()
            .UseShutdownMode(ShutdownMode.OnExplicitShutdown).UseSynchronizationContext(false);
        var app = new TestApplication(router, platform, (main, _) =>
        {
            Assert.Equal(new Size(620, 450), main.ClientSize);
            Assert.Equal(WindowState.Normal, main.WindowState);
            var bounds = platform.HeadlessScreens.Primary.WorkingArea;
            Assert.InRange(main.Position.X, bounds.Left, bounds.Right - main.ClientSize.Width);
            Assert.InRange(main.Position.Y, bounds.Top, bounds.Bottom - main.ClientSize.Height);
        });
        Assert.Equal(0, builder.RunApplication(app, []));
        app.ThrowIfFailed();

        File.WriteAllText(Path.Combine(profile.Paths.WindowPlacementDirectory, "corrupt.json"), "{");
        Assert.Null(placements.Load("corrupt"));
        Assert.Throws<ArgumentException>(() => placements.Load("../escape"));
    }

    internal sealed class TestApplication(ToolWindowManager router, HeadlessPlatform platform,
        Action<Window, WindowManager> verify) : Application
    {
        private Exception? _failure;

        public override void OnFrameworkInitializationCompleted()
        {
            var desktop = (DesktopApplicationLifetime)Lifetime!;
            var main = new Window(new WindowOptions { Size = new Size(720, 480) })
            {
                Key = "main", Content = new TextBlock("Owner")
            };
            desktop.MainWindow = main;
            router.AttachMain(main, WindowManager!);
            main.Show();
            platform.Dispatcher.Post(() =>
            {
                try { verify(main, WindowManager!); }
                catch (Exception ex) { _failure = ex; }
                finally { desktop.Shutdown(); }
            });
        }

        public void ThrowIfFailed()
        {
            if (_failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_failure);
        }
    }
}

internal sealed partial class TestContent : Component, IAppWindowContent
{
    protected override Node Build() => new TextBlock("Child");
    public void Dispose() { }
}

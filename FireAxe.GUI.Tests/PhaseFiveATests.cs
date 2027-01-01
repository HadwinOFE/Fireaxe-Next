using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using FireAxe.ViewModels;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseFiveATests : IDisposable
{
    private readonly TestProfile _fixture = new();
    private readonly bool _english = AppLocalization.IsEnglish;
    private readonly PhaseThreeRouter _router = new();
    private readonly AppState _state = new() { English = true, Animations = false };
    private string Local(string name) => Path.Join(_fixture.Paths.RootDirectory, name);
    private ProductionProfilePaths Profile => new(Local("profile"));
    private string Mods => Directory.CreateDirectory(Local("mods")).FullName;

    public void Dispose()
    {
        _router.Dispose();
        AppLocalization.SetEnglish(_english);
        _fixture.Dispose();
    }

    private LibrarySession Open()
    {
        var session = LibrarySession.OpenProduction(Profile);
        // No remote startup probes in tests, even though the production routes are live.
        session.Settings.IsAutoCheckAppUpdateEnabled = false;
        session.Settings.IsStartupAnnouncementEnabled = false;
        return session;
    }

    [Fact]
    public void ProfilePathsAreResolvedWithoutOpeningTheDefaultProfile()
    {
        var defaults = new ProductionProfilePaths();
        Assert.False(defaults.IsSandbox);
        Assert.True(_fixture.Paths.IsSandbox);
        Assert.Equal(Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FireAxe Next"), defaults.RootDirectory);
        Assert.Equal(Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FireAxe Next", "Cache"), defaults.CacheDirectory);
        Assert.Equal(App.GetLogDirectoryPath(), defaults.LogsDirectory);
        Assert.Equal(Local("profile"), Profile.RootDirectory);
        Assert.Equal(Profile.RootDirectory, Profile.SettingsDirectory);
        Assert.Equal(Profile.SettingsDirectory, Profile.LibrariesDirectory);
        Assert.Equal(Path.Join(Profile.RootDirectory, "Logs"), Profile.LogsDirectory);
        Assert.Equal(Path.Join(Profile.RootDirectory, "Cache"), Profile.CacheDirectory);
        Assert.Equal(Path.Join(Profile.RootDirectory, "WindowPlacement"), Profile.WindowPlacementDirectory);
        Assert.False(Directory.Exists(Profile.RootDirectory));
    }

    [Fact]
    public void ReleaseVersionFlowsToRequestsAboutAndUpdates()
    {
        Assert.Equal("0.9.0", AppGlobal.VersionString);
        Assert.Equal(new AppVersion(0, 9, 0), AppGlobal.CurrentAppVersion);
        Assert.Equal(AppGlobal.CurrentAppVersion, AppUpdateViewModel.Current);
        Assert.Equal("FireAxe-Next/0.9.0 .NET", AppSettingsExtensions.UserAgent);
        using var view = new HeadlessView(new AboutWindow(_state, _router, Profile));
        Assert.Contains(view.Elements, e => e.TextContent == Texts.VersionColon + AppGlobal.VersionString);
    }

    [Fact]
    public void CliRoutesBeforeStartingTheDesktop()
    {
        Assert.Equal(0, Program.Run(["--diagnose-routes", "--help"], TextWriter.Null));
        Assert.Equal(2, Program.Run(["--test-steam-anonymous", "--invalid"], TextWriter.Null));
    }

    [Fact]
    public void AllSixLicenseDocumentsUseTheExportedAssets()
    {
        Assert.Equal(["Apache-2.0.txt", "LGPL-RELINKING.md", "LGPL-2.1.txt", "NOTICE.txt", "AwAUI-LICENSE.txt", "Lucide-LICENSE.txt"],
            OpenSourceLicensesWindow.Files);
        foreach (var file in OpenSourceLicensesWindow.Files)
        {
            using var reader = new StreamReader(AppGlobal.OpenExportedAsset(file));
            var text = reader.ReadToEnd();
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.Equal(text, OpenSourceLicensesWindow.Read(file));
        }
    }

    [Fact]
    public async Task ProductionSettingsRoundTripWithExtensionDataAndQueuedSnapshots()
    {
        Directory.CreateDirectory(Profile.SettingsDirectory);
        var file = Path.Join(Profile.SettingsDirectory, AppSettings.SettingsFileName);
        File.WriteAllText(file, """{"FutureSetting":1234}""");
        using (var settings = new AppSettings(Profile))
        {
            Assert.True(settings.ShowAddonDetails);
            Assert.Equal(AddonNodeListItemViewKind.MediumTile, settings.AddonNodeListItemViewKind);
            Assert.Throws<ArgumentException>(() => settings.LastOpenDirectory = "relative");
            settings.LastOpenDirectory = Mods;
            settings.AddonNodeSortMethod = AddonNodeSortMethod.Priority;
            settings.IsAddonNodeAscendingOrder = false;
            settings.AddonNodeListItemViewKind = AddonNodeListItemViewKind.Grid;
            settings.ShowAddonDetails = false;
            settings.ShowQuickFilterBar = false;
            settings.MainWindowX = -24;
            settings.MainWindowY = 33;
            settings.MainWindowWidth = 1180;
            settings.MainWindowHeight = 730;
            settings.DismissAnnouncement("  alpha ");
            settings.DismissAnnouncement("alpha");
            var saveable = Assert.IsAssignableFrom<ISaveable>(settings);
            await saveable.CaptureAsyncSaveAction()!(default);
        }
        using var next = new AppSettings(Profile);
        Assert.Equal(Mods, next.LastOpenDirectory);
        Assert.Equal(AddonNodeSortMethod.Priority, next.AddonNodeSortMethod);
        Assert.False(next.IsAddonNodeAscendingOrder);
        Assert.Equal(AddonNodeListItemViewKind.Grid, next.AddonNodeListItemViewKind);
        Assert.False(next.ShowAddonDetails);
        Assert.False(next.ShowQuickFilterBar);
        Assert.Equal(-24, next.MainWindowX);
        Assert.Equal(33, next.MainWindowY);
        Assert.Equal(1180, next.MainWindowWidth);
        Assert.Equal(730, next.MainWindowHeight);
        Assert.Equal("alpha", Assert.Single(next.DismissedAnnouncementIds));
        Assert.Contains("FutureSetting", File.ReadAllText(file));
    }

    [Fact]
    public async Task WelcomeOpensChecksAndRestoresAnExternalLibrary()
    {
        using (var session = Open())
        using (var shell = new MainAppShell(session, _state, _router, (_, _) => { }))
        using (var view = new HeadlessView(shell))
        {
            Assert.Null(session.Root);
            Assert.True(session.Online);
            Assert.False(session.IsSandbox);
            Assert.Equal("FireAxe Next", session.Title);
            Assert.Contains(view.Elements, e => e.AriaLabel == Texts.OpenDirectory);
            shell.OpenSettingsWindow();
            using (var settings = new HeadlessView(_router.Get<SettingsWindowView>()!))
                Assert.Contains(settings.Elements, e => e.AriaLabel == Texts.GamePath);
            Assert.True(await shell.OpenDirectoryAsync(Mods));
            view.Frame();
            Assert.Equal(Mods, session.Library.DirectoryPath);
            Assert.Same(session.Settings.Routes, session.Library.ProxyGenerations);
            Assert.IsType<DownloadService>(session.Library.DownloadService);
            Assert.Equal("FireAxe Next - " + Mods, session.Title);
            Assert.Equal(Mods, session.Settings.LastOpenDirectory);
            Assert.Empty(shell.Thumbs.SampleCovers);
            Assert.False(File.Exists(Path.Join(Profile.SettingsDirectory, "quick-filters.txt")));
            var node = AddonNode.Create<LocalVpkAddon>(session.Library);
            node.Name = "test";
            Assert.Null(shell.Thumbs.ResolveCoverPath(node, session.IsSandbox));
            using var image = new AddonNodeCustomizeImageWindow(new(session, _state, shell.Thumbs, _ => { }, _router), node);
            var cover = Local("external.png");
            image.SetImage(Path.Join(Mods, "custom.png"));
            Assert.Equal("custom.png", node.CustomImagePath);
            image.SetImage(cover);
            Assert.Equal("custom.png", node.CustomImagePath);
            image.SetImage("");
            Assert.Null(node.CustomImagePath);
            var game = Local("game");
            var addons = Directory.CreateDirectory(GamePathUtils.GetAddonsPath(game)).FullName;
            Assert.False(await shell.OpenDirectoryAsync(addons));
            Assert.Equal(Mods, session.DirectoryPath);
            Assert.Equal(game, session.ValidateGamePath(game));
            Assert.Equal("", session.ValidateGamePath(""));
            Assert.Throws<ArgumentException>(() => session.ValidateGamePath(Mods));
            Assert.Throws<IOException>(() => session.CheckLibraryFile(cover));
            Assert.Equal(cover, session.CheckImportPath(cover));
            session.Library.Save();
        }
        using var restored = Open();
        Assert.Equal(Mods, restored.DirectoryPath);
        Assert.Equal("test", Assert.Single(restored.Library.Nodes).Name);
    }

    [Fact]
    public async Task ProductionPushRollbackAndLeaveStayInsideTheFixture()
    {
        using var session = Open();
        var game = Local("test-game");
        var addons = Directory.CreateDirectory(GamePathUtils.GetAddonsPath(game)).FullName;
        var list = GamePathUtils.GetAddonListPath(game);
        File.WriteAllText(list, "\"AddonList\"\n{\n}\n");
        session.Settings.GamePath = session.ValidateGamePath(game);
        session.Settings.ShowPushPreview = false;
        using var shell = new MainAppShell(session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        Assert.True(await shell.OpenDirectoryAsync(Mods));
        view.Frame();
        using (session.Library.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(session.Library);
            local.Name = "temporary";
            File.WriteAllBytes(local.FullFilePath, [1, 2, 3]);
            local.IsEnabled = true;
        }
        var push = shell.ManualPushAsync();
        view.Until(() => push.IsCompleted || _router.Get<PushPermissionWindow>() != null || _router.Get<DeploymentWindow>() != null);
        Assert.Null(_router.Get<PushPermissionWindow>());
        Assert.Null(_router.Get<DeploymentWindow>());
        await push;
        Assert.Single(Directory.GetFiles(addons, "fireaxe_link_*.vpk"));
        Assert.True(shell.CanRollbackPush);
        view.Reply(MessageBoxResult.Ok);
        var rollback = shell.RollbackAsync();
        view.Until(() => rollback.IsCompleted);
        await rollback;
        Assert.Empty(Directory.GetFiles(addons, "fireaxe_link_*.vpk"));
        Assert.DoesNotContain("fireaxe_link", File.ReadAllText(list));
        var close = shell.CloseLibraryAsync();
        view.Until(() => close.IsCompleted || _router.Get<FireAxeDialogContent>() != null);
        Assert.Null(_router.Get<FireAxeDialogContent>());
        Assert.True(await close);
        view.Frame();
        Assert.Null(session.Root);
        Assert.Null(session.Settings.LastOpenDirectory);
        Assert.Contains(view.Elements, e => e.AriaLabel == Texts.OpenDirectory);
        using var saved = new AppSettings(Profile);
        Assert.Null(saved.LastOpenDirectory);
        Assert.True(File.Exists(Path.Join(Mods, AddonRoot.SaveFileName)));
    }

    [Fact]
    public async Task NewerVersionRequiresConfirmationAndAutoSaveFlushesBothSnapshots()
    {
        using var session = Open();
        using var shell = new MainAppShell(session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        var dir = Mods;
        File.WriteAllText(Path.Join(dir, AddonRoot.VersionFileName), "99.0.0");
        view.Reply(MessageBoxResult.Cancel);
        Assert.False(await shell.OpenDirectoryAsync(dir));
        Assert.Null(session.Root);
        view.Reply(MessageBoxResult.Ok);
        Assert.True(await shell.OpenDirectoryAsync(dir));
        view.Frame();
        session.Settings.ShowAddonDetails = false;
        var group = AddonNode.Create<AddonGroup>(session.Library);
        group.Name = "autosave";
        view.Advance(TimeSpan.FromSeconds(3.5));
        view.Until(() => File.Exists(Path.Join(dir, AddonRoot.SaveFileName)));
        Assert.Contains("autosave", File.ReadAllText(Path.Join(dir, AddonRoot.SaveFileName)));
        using var saved = new AppSettings(Profile);
        Assert.False(saved.ShowAddonDetails);
    }

    [Fact]
    public async Task ManualAnnouncementsSupersedeStartupAndRetryWithoutLosingDismissals()
    {
        using var session = Open();
        using var shell = new MainAppShell(session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        var startup = new TaskCompletionSource<AppAnnouncementFetchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = shell.ReadAnnouncementsAsync(false, () => startup.Task);
        var manual = new AppAnnouncementFetchResult(true, [new("manual", "warning", "Manual", "News", null, null)]);
        await shell.ReadAnnouncementsAsync(true, () => Task.FromResult(manual));
        startup.SetResult(new(true, [new("late", "info", "Late startup", "Ignored", null, null)]));
        view.Until(() => pending.IsCompleted);
        await pending;
        view.Frame();
        var banner = Assert.Single(view.Elements, e => e.Id == "announcementBanner");
        Assert.True(banner.HasClass("warning"));
        Assert.Contains("Manual", banner.TextContent);
        view.Click(view.Elements.First(e => e.AriaLabel == Texts.DismissAnnouncement));
        using (var saved = new AppSettings(Profile)) Assert.Contains("manual", saved.DismissedAnnouncementIds);
        Assert.False(File.Exists(Path.Join(Profile.SettingsDirectory, "dismissed-announcements.json")));
        await shell.ReadAnnouncementsAsync(false, () => Task.FromResult(manual));
        view.Frame();
        Assert.DoesNotContain(view.Elements, e => e.Id == "announcementBanner");

        int attempts = 0;
        var retry = shell.ReadAnnouncementsAsync(true, () => Task.FromResult(++attempts == 1
            ? new AppAnnouncementFetchResult(false, []) : manual));
        using var dialog = new HeadlessView(Assert.IsType<FireAxeDialogContent>(_router.Get<FireAxeDialogContent>()));
        dialog.Click(dialog.Elements.First(e => e.AriaLabel == Texts.Retry));
        view.Until(() => retry.IsCompleted);
        await retry;
        Assert.Equal(2, attempts);
        Assert.Contains(view.Elements, e => e.Id == "announcementBanner" && e.TextContent.Contains("Manual"));
    }

    [Fact]
    public async Task UpdateWindowRequiresConsentAndCleansUpStaging()
    {
        using var session = LibrarySession.OpenSandbox(_fixture.Paths, 0);
        session.Settings.GitHubMirrorMode = GitHubMirrorMode.GhProxyCom;
        var release = new AppUpdateCheckResult(AppUpdateCheckStatus.UpdateAvailable, "v0.9.1",
            PackageDownloadUrl: "https://github.com/HadwinOFE/Fireaxe-Next/releases/download/v0.9.1/test.zip",
            IsMetadataFromOfficialSource: false);
        var path = Local("FireAxeNext-Update-test");
        var staged = Path.Join(path, "FireAxeNext.exe");
        int preparations = 0;
        Task<AppSelfUpdatePrepareResult> Prepare(bool confirmed, IProgress<AppSelfUpdateProgress> _, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.True(confirmed);
            preparations++;
            Directory.CreateDirectory(path);
            File.WriteAllText(staged, "fixture");
            return Task.FromResult(new AppSelfUpdatePrepareResult(AppSelfUpdatePrepareStatus.Ready, path, staged));
        }
        using (var model = new AppUpdateViewModel(session, release, Prepare))
        using (var view = new HeadlessView(new AppUpdateWindow(_state, model, () => { },
                   _ => throw new InvalidOperationException(), () => { })))
        {
            await model.DownloadAsync();
            Assert.Equal(0, preparations);
            Assert.DoesNotContain(view.Elements, e => e.AriaLabel == Texts.DownloadAndUpdate);
            view.Click(view.Elements.First(e => e.AriaLabel == Texts.ConfirmMirrorIntegrity));
            view.Until(() => model.IsReady);
            Assert.Equal(1, preparations);
            Assert.True(File.Exists(staged));
            Assert.Contains(view.Elements, e => e.AriaLabel == Texts.RestartAndUpdate);
        }
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void AutoPushMotionStopsOnBlurMinimizeAndReducedMotion()
    {
        using var session = LibrarySession.OpenSandbox(_fixture.Paths, 0);
        _state.Animations = _state.AutoPushMode = true;
        using var shell = new MainAppShell(session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        view.Window.SendActivated(true);
        view.Until(() => shell.AutoPush.Verified || shell.AutoPush.Paused);
        Assert.True(shell.SyncMotion.IsRunning);
        Assert.Contains(view.Elements, e => e.HasClass("fa-auto-spin") && e.HasVisualOverride);
        view.Window.SendActivated(false);
        Assert.False(shell.SyncMotion.IsRunning);
        var angle = shell.SyncMotion.Angle;
        view.Window.SendStateChanged(WindowState.Minimized);
        view.Window.SendActivated(true);
        view.Frame();
        Assert.False(shell.SyncMotion.IsRunning);
        Assert.Equal(angle, shell.SyncMotion.Angle);
        view.Window.SendStateChanged(WindowState.Normal);
        Assert.True(shell.SyncMotion.IsRunning);
        _state.Animations = false;
        _state.NotifyChanged();
        view.Frame();
        Assert.False(shell.SyncMotion.IsRunning);
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-auto-spin") && e.HasVisualOverride);
    }

    [Fact]
    public async Task LibrarySwitchBlocksNewWorkWhileWaitingForTheDeploymentDecision()
    {
        using var session = Open();
        var game = Local("test-game");
        Directory.CreateDirectory(GamePathUtils.GetAddonsPath(game));
        session.Settings.GamePath = game;
        using var shell = new MainAppShell(session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        Assert.True(await shell.OpenDirectoryAsync(Mods));
        view.Frame();
        var old = session.Library;
        var node = AddonNode.Create<AddonGroup>(old);
        node.Name = "retained";
        var push = shell.ManualPushAsync();
        using var decision = new HeadlessView(Assert.IsType<DeploymentWindow>(_router.Get<DeploymentWindow>()));
        var next = Directory.CreateDirectory(Local("another-library")).FullName;
        var change = shell.OpenDirectoryAsync(next);
        Assert.False(change.IsCompleted);
        Assert.Same(old, session.Root);
        Assert.True(session.Imports.IsBlocked);
        Assert.Null(old.Deletions.Begin([node], DeletionMode.Missing));
        Assert.False(await shell.CloseLibraryAsync());
        decision.Click(decision.Elements.First(e => e.AriaLabel == Texts.Cancel));
        view.Until(() => change.IsCompleted && push.IsCompleted);
        await push;
        Assert.True(await change);
        Assert.Equal(next, session.DirectoryPath);
        Assert.False(session.Imports.IsBlocked);
        Assert.Contains("retained", File.ReadAllText(Path.Join(Mods, AddonRoot.SaveFileName)));
        var close = shell.CloseLibraryAsync();
        view.Until(() => close.IsCompleted);
        Assert.True(await close);
    }

    [Fact]
    public async Task SwitchingLibrariesWaitsForPendingImportsAndDeletesBeforeSaving()
    {
        using var session = Open();
        using var shell = new MainAppShell(session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        Assert.True(await shell.OpenDirectoryAsync(Mods));
        view.Frame();
        var root = session.Library;
        var missing = AddonNode.Create<LocalVpkAddon>(root);
        missing.Name = "pending-removal";
        var delete = Assert.IsType<AddonDeletionQueue.Batch>(root.Deletions.Begin([missing], DeletionMode.Missing));
        var file = Local("incoming.vpk");
        File.WriteAllBytes(file, [1, 2, 3]);
        var import = session.ImportAsync(null, [file], default);
        var other = Directory.CreateDirectory(Local("second-library")).FullName;
        var change = shell.OpenDirectoryAsync(other);
        view.WaitForMutation(change);
        Assert.True(await change);
        var result = Assert.IsType<AddonRoot.ImportResult>((await import)?.Import);
        Assert.True(Assert.Single(result.Items).Success);
        Assert.Equal(1, (await delete.Completion).Deleted);
        Assert.False(root.IsValid);
        Assert.Equal(other, session.Settings.LastOpenDirectory);
        Assert.Empty(session.Library.Nodes);
        using var saved = new AppSettings(Profile);
        Assert.Equal(other, saved.LastOpenDirectory);
        var restore = shell.OpenDirectoryAsync(Mods);
        view.WaitForMutation(restore);
        Assert.True(await restore);
        Assert.Equal("incoming", Assert.Single(session.Library.Nodes).Name);
    }

    [Fact]
    public void StartupClearsUnusableLastDirectoryBeforeLoading()
    {
        var addons = Directory.CreateDirectory(GamePathUtils.GetAddonsPath(Local("game"))).FullName;
        using (var settings = new AppSettings(Profile))
        {
            settings.LastOpenDirectory = addons;
            settings.Save();
        }
        using var session = Open();
        Assert.Null(session.Root);
        Assert.IsType<ArgumentException>(session.StartupError);
        using var saved = new AppSettings(Profile);
        Assert.Null(saved.LastOpenDirectory);
    }

    [Fact]
    public void ClearCachesRemovesThumbnailsAndOnlyOrphanOriginals()
    {
        using var session = LibrarySession.OpenSandbox(_fixture.Paths, 0);
        using var shell = new MainAppShell(session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        var root = session.Library;
        using var hold = root.BlockAutoCheck();
        var group = AddonNode.Create<AddonGroup>(root);
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root, group);
        workshop.PublishedFileId = 11;
        AddonNode.Create<RefAddonNode>(root).SourceAddonId = workshop.Id;
        var converted = AddonNode.Create<LocalVpkAddon>(root, group);
        converted.FormerPublishedFileId = 22;
        converted.IsEnabled = false;
        var pending = AddonNode.Create<WorkshopVpkAddon>(root);
        pending.PublishedFileId = 33;

        Directory.CreateDirectory(root.CacheDirectoryPath);
        string Original(int id) => Path.Join(root.CacheDirectoryPath, $"workshop_image_{id}");
        foreach (int id in new[] { 11, 22, 33, 44 })
        {
            File.WriteAllText(Original(id), $"image-{id}");
            File.WriteAllText(Original(id) + ".source", $"source-{id}");
        }
        var thumbs = Directory.CreateDirectory(Path.Join(root.CacheDirectoryPath, "thumbs"));
        File.WriteAllText(Path.Join(thumbs.FullName, "preview.png"), "thumbnail");

        var batch = Assert.IsType<AddonDeletionQueue.Batch>(root.Deletions.Begin([pending], DeletionMode.Missing));
        try
        {
            shell.ClearCaches();
            view.Frame();
            Assert.False(Directory.Exists(thumbs.FullName));
            Assert.False(File.Exists(Original(44)));
            Assert.False(File.Exists(Original(44) + ".source"));
            foreach (int id in new[] { 11, 22, 33 })
            {
                Assert.Equal($"image-{id}", File.ReadAllText(Original(id)));
                Assert.Equal($"source-{id}", File.ReadAllText(Original(id) + ".source"));
            }
        }
        finally
        {
            batch.Undo();
            view.Frame();
        }
    }
}

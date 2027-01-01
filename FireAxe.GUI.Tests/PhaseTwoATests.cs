using System.Net;
using System.Text.RegularExpressions;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.AwAUIApp.Views;
using FireAxe.Resources;
using FireAxe.ViewModels;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseTwoATests : IDisposable
{
    private readonly bool _english = AppLocalization.IsEnglish;
    private readonly TestProfile _profile = new();
    private readonly WorkshopHandler _handler = new();
    private readonly AppState _state = new() { Animations = false };
    private readonly LibrarySession _session;
    private readonly ToolWindowManager _router;
    private readonly ThumbnailCacheService _thumbs = new();
    private readonly Transfers _downloads = new();
    private const string Link = "https://steamcommunity.com/sharedfiles/filedetails/?id=101";
    private static readonly string TestKey = new('A', 32);

    public PhaseTwoATests()
    {
        AppLocalization.SetEnglish(false);
        _session = LibrarySession.OpenSandbox(_profile.Paths, 1, _handler, _downloads);
        _router = new(_state, null, _profile.Paths);
    }
    public void Dispose()
    {
        _session.Dispose();
        _thumbs.Dispose();
        _profile.Dispose();
        AppLocalization.SetEnglish(_english);
    }

    internal sealed class WorkshopHandler : HttpMessageHandler
    {
        public bool LeakedKey;
        public bool ThirdPartyQueried;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            string query = Uri.UnescapeDataString(uri.Query + "&" +
                (request.Content == null ? "" : await request.Content.ReadAsStringAsync(token)));
            HttpResponseMessage Reply(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body), RequestMessage = request };
            if (uri.Host != "api.steampowered.com")
            {
                if (request.Headers.Contains("x-webapi-key") || query.Contains(TestKey)) LeakedKey = true;
                if (uri.Host.EndsWith("steamusercontent.com")) return Reply("cdn");
                if (uri.Host != "steamcommunity.com") ThirdPartyQueried = true;
                return Reply("<html></html>");
            }
            if (uri.AbsolutePath.Contains("GetCollectionDetails"))
                return Reply("""{"response":{"result":1,"collectiondetails":[{"result":1,"children":[{"filetype":0,"publishedfileid":"101"},{"filetype":0,"publishedfileid":"102"}]}]}}""");
            var ids = Regex.Matches(query, @"publishedfileids\[\d+\]=(\d+)").Select(m => ulong.Parse(m.Groups[1].Value));
            var rows = new JArray();
            foreach (ulong id in ids)
            {
                if (id == 900) continue;
                var row = new JObject
                {
                    ["publishedfileid"] = id, ["result"] = 1, ["consumer_appid"] = 550,
                    ["file_type"] = id == 500 ? 2 : 0, ["title"] = $"Fixture {id}", ["time_updated"] = 20,
                    ["file_size"] = 50, ["file_url"] = "https://cdn.steamusercontent.com/item.vpk",
                    ["preview_url"] = "https://cdn.steamusercontent.com/preview.jpg"
                };
                if (id != 104)
                {
                    ulong[] children = id switch
                    {
                        101 => [102, 103],
                        200 => [201, 202],
                        >= 202 and <= 208 => [id + 1],
                        _ => []
                    };
                    row["num_children"] = children.Length;
                    row["children"] = new JArray(children.Select((child, i) => new JObject
                        { ["publishedfileid"] = child.ToString(), ["sortorder"] = i, ["file_type"] = 0 }));
                }
                rows.Add(row);
            }
            return Reply(new JObject { ["response"] = new JObject { ["publishedfiledetails"] = rows } }.ToString());
        }
    }

    private static Element Named(HeadlessView view, string name) => view.Elements.First(e => e.AriaLabel == name);
    private static bool Has(HeadlessView view, string text) => view.Elements.Any(e => e.TextContent == text);

    [Fact]
    public async Task WorkshopInputRejectsInvalidAndRequiresConfirmationOncePerClipboardChange()
    {
        Assert.Empty(NewWorkshopAddonWindow.Parse("bad url"));
        Assert.Empty(NewWorkshopAddonWindow.Parse("0"));
        Assert.Empty(NewWorkshopAddonWindow.Parse("101,invalid"));
        Assert.Empty(NewWorkshopAddonWindow.Parse(Link.Replace("steamcommunity", "notsteamcommunity")));
        Assert.Empty(NewWorkshopAddonWindow.Parse(Link.Replace("?id=", "?appid=")));
        Assert.Empty(NewWorkshopAddonWindow.Parse(Link + "&id=102"));
        Assert.Equal([101UL], NewWorkshopAddonWindow.Parse(Link + "&appid=550"));
        Assert.Equal([101UL, 102], NewWorkshopAddonWindow.Parse(Link + " 102,101"));
        var clipboard = new WorkshopClipboard();
        int prompts = 0;
        Task<bool> Ask(string _) => Task.FromResult(++prompts > 1);
        Assert.Null(await clipboard.CheckAsync("101", Ask));
        Assert.Null(await clipboard.CheckAsync(Link, Ask));
        Assert.Null(await clipboard.CheckAsync(Link, Ask));
        Assert.Equal(102UL, await clipboard.CheckAsync(Link.Replace("101", "102"), Ask));
        Assert.Equal(2, prompts);
        using var view = new HeadlessView(new NewWorkshopAddonWindow(_state, (_, _, _) => throw new InvalidOperationException(), _ => { }));
        view.Click(Named(view, Texts.Create));
        Assert.True(Has(view, Texts.InvalidPublishedFileIdMessage));
    }

    [Fact]
    public async Task CollectionExplainsModThenImportsOnlyCheckedItems()
    {
        AddonGroup? created = null;
        var dialog = new NewWorkshopCollectionWindow(_session, _state, null, result => created = result);
        using var view = new HeadlessView(dialog);
        Assert.True(dialog.IncludeLinked);
        await dialog.FetchAsync("bad");
        Assert.Equal(Texts.InvalidCollectionIdMessage, dialog.Error);
        await dialog.FetchAsync(Link);
        Assert.Equal(Texts.CollectionIsMod, dialog.Error);
        await dialog.FetchAsync("500");
        Assert.Null(dialog.Error);
        Assert.Equal(2, dialog.Selected.Count);
        view.Frame();
        dialog.Selected.Remove(102);
        await dialog.ImportAsync();
        Assert.NotNull(created);
        Assert.Equal(101UL, Assert.Single(created.Children.OfType<WorkshopVpkAddon>()).PublishedFileId);
    }

    private WorkshopDependencyWindow Discovery(ulong id, Action<WorkshopResult?>? done = null)
    {
        _session.Settings.SaveVerifiedKey(TestKey);
        _session.ApplySettings();
        return new(_session, _state, _router, id, null, null, false, done ?? (_ => { }));
    }

    [Fact]
    public void RealCoreProgressHasSixConfiguredStagesAndImmediateSelection()
    {
        _session.Settings.SaveWorkshopMetadata(false, false, WorkshopMetadataSourcePriority.ThirdPartyFirst);
        var dialog = Discovery(101);
        using var view = new HeadlessView(dialog);
        view.Until(() => dialog.Model != null);
        Assert.True(dialog.Progress.Snapshot!.IsCompleted);
        Assert.Equal(6, dialog.Progress.Stages.Count);
        Assert.Equal(WorkshopDependencyStage.QueryingThirdParty, dialog.Progress.Stages[1].Stage);
        Assert.Equal("未启用", dialog.Progress.Stages[1].StateLabel);
        Assert.NotEmpty(dialog.Progress.LogLines);
        Assert.DoesNotContain(TestKey, dialog.Progress.Diagnostics);
        Assert.Equal(3, dialog.Progress.Rows.Count);
        Assert.False(Has(view, "下一步 (3)"));
        Assert.True(dialog.Selecting);
        Assert.False(dialog.Model!.Link);
        Assert.False(dialog.Model.GroupNew);
        view.Click(Named(view, "查看依赖查询树"));
        Assert.False(dialog.Selecting);
        view.Click(Named(view, Texts.DiscoveryBackToSelection));
        Assert.True(dialog.Selecting);
    }

    [Fact]
    public void KeylessDiscoveryReportsUnconfiguredAndPreservesPendingItem()
    {
        WorkshopResult? added = null;
        var dialog = new WorkshopDependencyWindow(_session, _state, _router, 900, null, null, false, result => added = result);
        using var view = new HeadlessView(dialog);
        view.Until(() => dialog.Model != null);
        Assert.Equal("未配置", dialog.Progress.Stages[1].StateLabel);
        Assert.True(dialog.Model!.IsMainPendingDetails);
        dialog.SelectPage(true);
        dialog.Commit(WorkshopChoice.Single);
        Assert.Equal(900UL, added?.Main?.PublishedFileId);
    }

    [Theory]
    [InlineData(102, false)]
    [InlineData(104, true)]
    public void SingleItemDistinguishesVerifiedEmptyFromMissingChildren(int id, bool unknown)
    {
        var dialog = Discovery((ulong)id);
        using var view = new HeadlessView(dialog);
        view.Until(() => dialog.Model != null);
        var model = dialog.Model!;
        Assert.Equal(unknown, model.IsSingleDependenciesUnknown);
        Assert.Equal(unknown ? Texts.RequiredSingleUnknown : Texts.RequiredSingleVerified, model.CompactSingleDescription);
    }

    [Fact]
    public void LimitWarningRetainsVerifiedDirectChildren()
    {
        var dialog = Discovery(200);
        using var view = new HeadlessView(dialog);
        view.Until(() => dialog.Model != null);
        Assert.Equal(Texts.RequiredLimit, dialog.Model!.Message);
        Assert.Contains(dialog.Model.Rows, row => row.Entry.Item.Id == 201 && row.Entry.Item.Verified);
    }

    private sealed class Transfers : IDownloadService
    {
        public IDownloadItem Download(string url, string filePath) => new Transfer(filePath);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Transfer(string path) : IDownloadItem
    {
        public string Url => "https://example.invalid/file";
        public string FilePath => path;
        public long DownloadedBytes => 128;
        public long TotalBytes => 256;
        public double BytesPerSecondSpeed => Status == DownloadStatus.Paused ? 0 : 64;
        public DownloadStatus Status { get; private set; } = DownloadStatus.Running;
        public Exception Exception => throw new InvalidOperationException();
        public void Pause() => Status = DownloadStatus.Paused;
        public void Resume() => Status = DownloadStatus.Running;
        public void Cancel() { Status = DownloadStatus.Cancelled; File.Delete(path); }
        public void Dispose() { }
        public void Wait() { }
        public Task WaitAsync() => Task.CompletedTask;
    }

    [Fact]
    public void DownloadButtonsDriveServiceAndCancelCleansItsPartial()
    {
        var path = Path.Join(_profile.Paths.CacheDirectory, "download.tmp");
        File.WriteAllBytes(path, [1, 2, 3]);
        var transfer = _session.Library.DownloadService.Download("https://example.invalid/file", path);
        _session.Library.NotifyDownloadItem(transfer);
        using var view = new HeadlessView(new DownloadItemListWindow(_session, _state));
        view.Frame();
        Assert.Equal("00h:00m:02s", DownloadItemView.Eta(transfer));
        view.Click(Named(view, Texts.Pause));
        Assert.Equal(DownloadStatus.Paused, transfer.Status);
        view.Click(Named(view, Texts.Resume));
        Assert.Equal(DownloadStatus.Running, transfer.Status);
        var row = view.Elements.First(e => e.HasClass("fa-tool-row")).GetBoundingClientRect();
        var point = new Point(row.Left + row.Width / 2, row.Top + row.Height / 2);
        view.Pointer(RawPointerEventType.Down, point, PointerButtons.Right, PointerButtons.Right);
        view.Pointer(RawPointerEventType.Up, point, PointerButtons.Right, PointerButtons.None);
        var commands = view.Elements.Where(e => e.HasClass("fa-menu-entry")).ToArray();
        Assert.Equal(3, commands.Length);
        view.Click(commands.Single(e => e.AriaLabel == Texts.Cancel));
        Assert.Equal(DownloadStatus.Cancelled, transfer.Status);
        Assert.False(File.Exists(path));
        view.Advance(TimeSpan.FromMilliseconds(550));
        Assert.True(Has(view, Texts.ToolEmptyDownloadList));
    }

    [Fact]
    public void LaterIsDefaultForEnterAndEscape()
    {
        var replies = new List<WorkshopUpdatePromptReply>();
        using var view = new HeadlessView(new WorkshopUpdatePromptWindow(_state, ["A", "B"], replies.Add));
        view.Frame();
        view.Window.TypeKey(PhysicalKey.Enter);
        view.Frame();
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Frame();
        Assert.Equal([WorkshopUpdatePromptReply.Later, WorkshopUpdatePromptReply.Later], replies);
    }

    [Fact]
    public async Task UnignoreAndThumbnailLocateUseCurrentRoot()
    {
        using var hold = _session.Library.BlockAutoCheck();
        var addon = AddonNode.Create<WorkshopVpkAddon>(_session.Library);
        addon.PublishedFileId = 101;
        addon.IgnoredUpdateTimeUpdated = 12;
        AddonNode? located = null;
        var ignored = new IgnoredWorkshopUpdatesWindow(_session, _state, _thumbs, n => located = n, (_, _) => Task.FromResult(false), _ => { });
        using var view = new HeadlessView(ignored);
        view.Frame();
        Assert.Same(addon, Assert.Single(ignored.Rows).Addon);
        view.Click(Named(view, Texts.LocateAddon));
        Assert.Same(addon, located);
        ignored.Selection.Add(addon.Id);
        await ignored.UnignoreAsync();
        Assert.Null(addon.IgnoredUpdateTimeUpdated);
        Assert.Empty(ignored.Rows);
    }

    [Fact]
    public async Task DeploymentInspectsRealChangesLocatesPushesAndRollsBack()
    {
        var root = _session.Library;
        var local = Assert.Single(root.GetDescendants().OfType<LocalVpkAddon>());
        Directory.CreateDirectory(Path.GetDirectoryName(local.FullFilePath)!);
        File.WriteAllBytes(local.FullFilePath, [1, 2, 3]);
        local.IsEnabled = true;
        var list = GamePathUtils.GetAddonListPath(root.GamePath);
        File.WriteAllText(list, "\"AddonList\"\n{\n}\n");
        AddonNode? located = null;
        DeploymentDecision decision = default;
        var window = new DeploymentWindow(_session, _state, _thumbs, n => located = n, () => Task.CompletedTask,
            () => Task.CompletedTask, () => false, d => decision = d);
        using var view = new HeadlessView(window);
        view.Until(() => window.Model.Report != null && !window.Model.Busy);
        view.Frame();
        Assert.Equal(1, window.Model.Report!.ToAdd);
        view.Click(Named(view, Texts.LocateAddon));
        Assert.Same(local, located);
        view.Click(Named(view, Texts.Cancel));
        Assert.Equal(DeploymentDecision.Cancel, decision);
        window.DisablePreview = true;
        window.ConfirmPush();
        Assert.Equal(DeploymentDecision.DisableAndPush, decision);
        Assert.Contains(view.Elements, e => e.HasClass("fa-tool-scroll"));
        Assert.Equal(2, Regex.Matches(FireAxeTheme.Css, "--fa-scroll-track: transparent;").Count);
        Assert.Contains("scrollbar-width: thin;", FireAxeTheme.Css);
        await root.PushAsync();
        var snapshot = Assert.IsType<PushSnapshotSummary>(root.TryGetLastPushSnapshot());
        Assert.Contains("fireaxe_link", File.ReadAllText(list));
        await root.RollbackPushAsync(snapshot);
        Assert.DoesNotContain("fireaxe_link", File.ReadAllText(list));
    }

    [Fact]
    public async Task DeployedSandboxCanReopenButOtherLinksAreRefused()
    {
        var root = _session.Library;
        var local = Assert.Single(root.GetDescendants().OfType<LocalVpkAddon>());
        Directory.CreateDirectory(Path.GetDirectoryName(local.FullFilePath)!);
        File.WriteAllBytes(local.FullFilePath, [1, 2, 3]);
        local.IsEnabled = true;
        root.Save();
        await root.PushAsync();
        string addons = GamePathUtils.GetAddonsPath(root.GamePath);
        string target = local.FullFilePath;
        _session.Dispose();
        using (var reopened = LibrarySession.OpenSandbox(_profile.Paths, 1))
        {
            Assert.NotNull(reopened.Library.TryGetLastPushSnapshot());
            Assert.Single(Directory.GetFiles(addons, "fireaxe_link_*.vpk"));
        }
        File.CreateSymbolicLink(Path.Join(addons, "unmanaged.vpk"), target);
        Assert.Throws<IOException>(() => LibrarySession.OpenSandbox(_profile.Paths, 1));
    }

    [Fact]
    public void CustomManagerUsesTheAppropriateSandboxTemplateWithoutExecutingIt()
    {
        var settings = _session.Settings;
        Assert.Null(AwAuiLauncherService.CustomManager(settings, settings.SettingsFilePath));
        settings.OpenDirectoryCustomProcessFileName = Path.Join(_profile.Paths.RootDirectory, "directory.exe");
        settings.OpenDirectoryCustomProcessArguments = "--open \"{0}\"";
        settings.ShowFileCustomProcessFileName = Path.Join(_profile.Paths.RootDirectory, "file.exe");
        settings.ShowFileCustomProcessArguments = "--select \"{0}\"";
        settings.CustomGitHubMirrorPrefix = "http://mirror.example.com/";
        Assert.Empty(settings.CustomGitHubMirrorPrefix);
        settings.CustomGitHubMirrorPrefix = "https://mirror.example.com/";
        settings.Save();
        using var saved = new AppSettings(_profile.Paths);
        Assert.Equal("https://mirror.example.com/", saved.CustomGitHubMirrorPrefix);
        var dir = AwAuiLauncherService.CustomManager(saved, _profile.Paths.LogsDirectory)!;
        var file = AwAuiLauncherService.CustomManager(saved, saved.SettingsFilePath)!;
        Assert.Equal(settings.OpenDirectoryCustomProcessFileName, dir.FileName);
        Assert.Equal(settings.ShowFileCustomProcessFileName, file.FileName);
        Assert.Equal($"--open \"{_profile.Paths.LogsDirectory}\"", dir.Arguments);
        Assert.Equal($"--select \"{saved.SettingsFilePath}\"", file.Arguments);
        Assert.False(file.UseShellExecute);
    }

    [Fact]
    public async Task SettingsPersistProtectedSecretsRoutesPriorityDelayAndLiveAppearance()
    {
        var settings = _session.Settings;
        var dialog = new SettingsWindowView(_session, _state, () => { }, () => false);
        using var view = new HeadlessView(dialog);
        Assert.False(settings.IsSteamAnonymousWorkshopMetadataEnabled);
        Assert.False(settings.IsThirdPartyWorkshopMetadataEnabled);
        Assert.Equal(2000, settings.AutoPushDebounceMilliseconds);
        Assert.StartsWith(_profile.Paths.SettingsDirectory, settings.SettingsFilePath, StringComparison.OrdinalIgnoreCase);
        dialog.EditKey(TestKey);
        Assert.Equal(TestKey, dialog.KeyInput);
        await dialog.TestSourceAsync(WorkshopSource.Key);
        Assert.Empty(dialog.KeyInput);
        Assert.Equal("[已隐藏]", dialog.KeyPlaceholder);
        Assert.Equal(TestKey, _session.Library.SteamApiKey);
        await dialog.TestSourceAsync(WorkshopSource.ThirdParty);
        Assert.True(_handler.ThirdPartyQueried);
        Assert.False(_handler.LeakedKey);
        dialog.SetPriority(WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp);
        Assert.Equal(WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp, _session.Library.WorkshopMetadataSourcePriority);
        dialog.Proxy.Mode = (int)ProxyMode.Custom;
        dialog.Proxy.Address = "http://127.0.0.1:7890";
        dialog.Proxy.User = "fixture";
        dialog.Proxy.Password = "fixture-password";
        dialog.Proxy.Apply();
        using (var lease = settings.Routes.Acquire()) Assert.Equal(ProxyMode.Custom, lease.Route.Mode);
        await dialog.TestProxyAsync();
        Assert.Equal(3, dialog.Rows.Length);
        Assert.All(dialog.Rows, row => Assert.Contains(Texts.Success, row.Result));
        using (settings.HoldManualDecision())
            Assert.Throws<InvalidOperationException>(() => settings.SaveAutoPush(true, 2000));
        settings.SaveAutoPush(true, 2000);
        dialog.ApplyDelay("199");
        Assert.Equal(2000, settings.AutoPushDebounceMilliseconds);
        dialog.ApplyDelay("200");
        dialog.ApplyDelay("5001");
        Assert.Equal(200, settings.AutoPushDebounceMilliseconds);
        settings.Language = "en";
        settings.ColorTheme = AppColorTheme.Light;
        dialog.ApplyDelay("5000");
        view.Frame();
        Assert.Equal("[Hidden]", dialog.KeyPlaceholder);
        Assert.Equal("en", Texts.Culture.Name);
        Assert.False(_state.Dark);
        string json = File.ReadAllText(settings.SettingsFilePath);
        Assert.DoesNotContain(TestKey, json);
        Assert.DoesNotContain("fixture-password", json);
        Assert.Contains("dpapi:", json);
        using var read = new AppSettings(_profile.Paths);
        Assert.Equal(5000, read.AutoPushDebounceMilliseconds);
        Assert.Equal(TestKey, read.EffectiveSteamApiKey);
        Assert.True(read.Proxy.HasPassword);
        Assert.Equal(WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp, read.WorkshopMetadataSourcePriority);
        Assert.Throws<ArgumentException>(() => _session.ValidateGamePath(_profile.Paths.SettingsDirectory));
    }

    [Fact]
    public async Task RootSwitchClosesIgnoredAndDeploymentWindowsAndModalDecisionsReachOwner()
    {
        var replies = new List<(DeploymentDecision Expected, Task<DeploymentDecision> Result)>();
        var platform = new HeadlessPlatform();
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSoftwareRenderer()
            .UseShutdownMode(ShutdownMode.OnExplicitShutdown).UseSynchronizationContext(false)
            .UseStyleSheet(AwAUI.Themes.Fluent.FluentTheme.StyleSheet).UseStyleSheet(FireAxeTheme.CreateStyleSheet());
        var app = new WindowTests.TestApplication(_router, platform, (owner, windows) =>
        {
            var root = _session.Library;
            _router.OpenOrActivate(new("ignored-updates", Texts.IgnoredWorkshopUpdates, 700, 700, 560, 420, root),
                () => new IgnoredWorkshopUpdatesWindow(_session, _state, _thumbs, _ => { }, (_, _) => Task.FromResult(false), _ => { }));
            var ignored = Assert.IsType<Window>(windows.Find("ignored-updates"));
            Assert.Same(owner, ignored.Owner);
            Assert.Equal(ScrollbarStyle.Overlay, ignored.Host!.Pipeline.EffectiveScrollbarStyle);
            var spec = new AppWindowSpec("deployment-confirm", Texts.DeploymentTitle, 900, 620, 640, 420, root);
            foreach (var choice in new[] { DeploymentDecision.Cancel, DeploymentDecision.Push, DeploymentDecision.DisableAndPush })
            {
                Action<DeploymentDecision>? finish = null;
                var reply = _router.ShowDialogAsync<DeploymentDecision>(spec, close =>
                {
                    finish = close;
                    return new DeploymentWindow(_session, _state, _thumbs, _ => { }, () => Task.CompletedTask,
                        () => Task.CompletedTask, () => false, close);
                });
                Assert.True(owner.IsModalBlocked);
                var modal = Assert.IsType<Window>(windows.Find(spec.Key));
                Assert.Equal(ScrollbarStyle.Overlay, modal.Host!.Pipeline.EffectiveScrollbarStyle);
                Assert.Same(owner, modal.Owner);
                finish!(choice);
                replies.Add((choice, reply));
                Assert.False(owner.IsModalBlocked);
            }
            _router.OpenOrActivate(spec with { Key = "deployment-preview" }, () => new DeploymentWindow(_session,
                _state, _thumbs, _ => { }, () => Task.CompletedTask, () => Task.CompletedTask, () => false));
            var preview = Assert.IsType<Window>(windows.Find("deployment-preview"));
            var zh = ignored.Title;
            _state.Dark = false;
            _state.English = true;
            _state.NotifyChanged();
            Assert.NotEqual(zh, ignored.Title);
            Assert.Equal(Texts.IgnoredWorkshopUpdates, ignored.Title);
            Assert.Equal(Texts.DeploymentTitle, preview.Title);
            Assert.Equal(WindowTheme.Light, ignored.Theme);
            Assert.Equal(WindowTheme.Light, preview.Theme);
            _router.CloseForRoot(root);
            Assert.True(ignored.IsClosed);
            Assert.True(preview.IsClosed);
            Assert.False(owner.IsClosed);
        });
        Assert.Equal(0, builder.RunApplication(app, []));
        app.ThrowIfFailed();
        Assert.Equal(3, replies.Count);
        foreach (var (expected, result) in replies) Assert.Equal(expected, await result);
    }

    [Fact]
    public void HelpKeyboardFocusAndEscapeLeaveThePreferenceIntact()
    {
        var settings = new SettingsWindowView(_session, _state, () => { }, () => false);
        using var view = new HeadlessView(settings);
        var help = view.Elements.First(e => e.HasClass("fa-help-ring") && e.AriaLabel == Texts.DependencyAuto);
        bool original = _session.Settings.IsAutoEnableDependenciesOnCheck;
        bool HelpVisible() => view.Elements.Any(e => e.TextContent?.Contains(Texts.DependencyAutoHelp) == true);
        Assert.False(HelpVisible());
        help.Focus();
        view.Advance(TimeSpan.FromMilliseconds(400));
        view.Frame();
        Assert.True(HelpVisible());
        view.Window.TypeKey(PhysicalKey.Escape);
        view.Advance(TimeSpan.FromMilliseconds(400));
        view.Frame();
        Assert.False(HelpVisible());
        Assert.Equal(original, _session.Settings.IsAutoEnableDependenciesOnCheck);
        Assert.True(view.Window.IsVisible);
    }

    [Fact]
    public void SteamApiKeyHelperFocusesAVisibleEditor()
    {
        var settings = new SettingsWindowView(_session, _state, () => { }, () => false, true);
        using var view = new HeadlessView(settings);
        view.Frame();
        view.Frame();
        var editor = view.Elements.Single(e => e.Id == "steamApiKeyTextBox");
        Assert.Same(editor, view.Root.FocusManager.FocusedElement);
        var bounds = editor.GetBoundingClientRect();
        Assert.InRange(bounds.Top, 0, view.Root.ViewportSize.Height - bounds.Height);
        Assert.True(bounds.Width > 80);
    }
}

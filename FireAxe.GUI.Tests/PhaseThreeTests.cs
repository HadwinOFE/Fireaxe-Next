using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using AwAUI;
using AwAUI.Css.Values;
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
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

// Component tests drive the actual child component on its own headless host.
// The desktop lifetime test below separately checks the real native router.
internal sealed class PhaseThreeRouter : IAppWindowRouter, IDisposable
{
    private readonly ConcurrentQueue<IAppWindowContent> _views = [];
    internal T? Get<T>() where T : class => _views.OfType<T>().LastOrDefault();
    public void OpenOrActivate(AppWindowSpec spec, Func<IAppWindowContent> create) => _views.Enqueue(create());
    public Task<T?> ShowDialogAsync<T>(AppWindowSpec spec, Func<Action<T>, IAppWindowContent> create, CancellationToken ct = default)
    {
        var answer = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _views.Enqueue(create(value => answer.TrySetResult(value)));
        return answer.Task.WaitAsync(ct);
    }
    public void ActivateMain() { }
    public void CloseForRoot(AddonRoot root) => Dispose();
    public void Dispose()
    {
        while (_views.TryDequeue(out var view)) view.Dispose();
    }
}

public sealed class PhaseThreeTests : IDisposable
{
    private readonly TestProfile _profile = new();
    private readonly PhaseThreeRouter _router = new();
    private readonly AppState _state = new() { Animations = false, English = true };
    private readonly ThumbnailCacheService _thumbs = new();
    private readonly bool _english = AppLocalization.IsEnglish;
    private readonly LibrarySession _session;
    private readonly IDisposable _block;
    private AddonNode? _located;
    private AddonRoot Library => _session.Library;
    private LibraryTools Tools => new(_session, _state, _thumbs, n => _located = n, _router);

    public PhaseThreeTests()
    {
        AppLocalization.SetEnglish(true);
        _session = LibrarySession.OpenSandbox(_profile.Paths, 1, new WorkshopHandler());
        _block = Library.BlockAutoCheck();
        _thumbs.EnsureSandboxCovers(_profile.Paths.CacheDirectory);
    }

    public void Dispose()
    {
        _router.Dispose();
        _block.Dispose();
        _session.Dispose();
        _thumbs.Dispose();
        _profile.Dispose();
        AppLocalization.SetEnglish(_english);
    }

    private sealed class WorkshopHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"response":{"publishedfiledetails":[{"publishedfileid":101,"result":1,"consumer_appid":550,"file_type":0,"title":"Portable Fixture","time_updated":20,"file_size":50,"file_url":"https://cdn.steamusercontent.com/item.vpk","preview_url":"https://cdn.steamusercontent.com/preview.jpg"}]}}""")
            });
    }

    private static void Click(HeadlessView view, string label)
    {
        view.Click(view.Elements.First(e => e.AriaLabel == label));
        view.Frame();
    }

    private WorkshopVpkAddon Workshop()
    {
        var addon = AddonNode.Create<WorkshopVpkAddon>(Library);
        addon.Name = "Workshop Fixture";
        addon.PublishedFileId = 101;
        Directory.CreateDirectory(addon.FullFilePath);
        File.WriteAllBytes(Path.Join(addon.FullFilePath, "101.vpk"), [1, 2, 3]);
        return addon;
    }

    private void VerifyScrollbars(HeadlessView v)
    {
        var colors = new List<CssScrollbarColor>();
        foreach (bool dark in new[] { true, false })
        {
            _state.Dark = dark;
            FireAxeTheme.ApplyVariant(v.Root.Host, dark);
            _state.NotifyChanged();
            v.Frame();
            v.Frame();
            Assert.Equal(ScrollbarStyle.Overlay, v.Root.Host!.Pipeline.EffectiveScrollbarStyle);
            var elements = v.Elements.Where(e => e.ClassName?.Split(' ').Contains("fa-tool-scroll") == true).ToArray();
            Assert.NotEmpty(elements);
            foreach (var item in elements)
            {
                var style = item.ComputedStyle!;
                Assert.Equal(CssScrollbarWidth.Thin, style.ScrollbarWidth);
                Assert.False(style.ScrollbarColor.IsAuto);
                Assert.Equal(CssColor.Transparent, style.ScrollbarColor.Track);
            }
            colors.Add(elements[0].ComputedStyle!.ScrollbarColor);
        }
        Assert.NotEqual(colors[0].Thumb, colors[1].Thumb);
    }

    [Fact]
    public void DisabledArchiveIsNeutralSameFrameEnablePausesAndManualPushReanchors()
    {
        _state.AutoPushMode = true;
        _session.Settings.ShowPushPreview = true;
        using var shell = new MainAppShell(_session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        view.Until(() => shell.AutoPush.Verified || shell.AutoPush.Paused);
        Assert.True(shell.AutoPush.Verified, shell.AutoPush.Pause.ToString());
        string zip = Path.Join(_profile.Paths.RootDirectory, "offline.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var entry = archive.CreateEntry("neutral.vpk").Open()) entry.Write([1, 2, 3]);
        view.WaitForMutation(shell.ImportFilesAsync([zip]));
        if (Library.CheckTask is { } check) view.WaitForMutation(check);
        var neutral = Assert.Single(Library.GetDescendants().OfType<LocalVpkAddon>(), n => n.Name == "neutral");
        Assert.False(neutral.IsEnabled);
        Assert.False(shell.AutoPush.Paused);
        Assert.True(shell.AutoPush.Verified);
        Assert.NotNull(_router.Get<OperationsProgressWindow>());
        var results = Assert.IsType<AddonImportResultWindow>(_router.Get<AddonImportResultWindow>());
        using (var details = new HeadlessView(results))
        {
            VerifyScrollbars(details);
            Click(details, Texts.LocateAddon);
            Assert.Contains(neutral, shell.Selected);
        }
        var added = AddonNode.Create<LocalVpkAddon>(Library);
        added.Name = "Same frame";
        File.WriteAllBytes(added.FullFilePath, [4, 5, 6]);
        added.IsEnabled = true;
        Assert.Equal(AutoPushPause.PendingChanges, shell.AutoPush.Pause);
        Assert.True(shell.AutoPush.NeedsManualSync);
        Assert.True(shell.CanPreviewDeployment);
        Assert.Equal(Texts.Push, shell.PushActionName);
        view.Frame();
        Assert.Contains(view.Elements, e => e.HasClass("fa-toast-action") && e.AriaLabel == Texts.Push);
        // The headless host has no synchronization context. Observe the completed preflight
        // event instead of sampling the coordinator while Reanchor resets its old proof.
        var rechecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void ObserveVerification()
        {
            if (shell.AutoPush.Phase == AutoPushPhase.Idle && shell.AutoPush.Verified) rechecked.TrySetResult();
        }
        shell.AutoPush.Changed += ObserveVerification;
        view.Click(view.Elements.Single(e => e.HasClass("fa-push-main")));
        var dialog = Assert.IsType<DeploymentWindow>(_router.Get<DeploymentWindow>());
        using (var preview = new HeadlessView(dialog))
        {
            preview.Until(() => !dialog.Model.Busy && dialog.Model.Report != null);
            Click(preview, Texts.Push);
        }
        view.Until(() => rechecked.Task.IsCompleted);
        shell.AutoPush.Changed -= ObserveVerification;
        Assert.True(shell.AutoPush.Verified);
        Assert.False(shell.CanPreviewDeployment);
        Assert.Equal(Texts.AutoPushNow, shell.PushActionName);
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-toast-action") && e.AriaLabel == Texts.Push);
        Assert.True(File.Exists(Path.Join(GamePathUtils.GetAddonsPath(Library.GamePath), "fireaxe_link_1.vpk")));
        var deletion = Library.Deletions.Begin([added], DeletionMode.Permanent)!;
        deletion.Commit();
        view.Until(() => deletion.Completion.IsCompleted);
        Assert.False(added.IsValid);
        Assert.Equal(AutoPushPause.PendingChanges, shell.AutoPush.Pause);
        Assert.True(shell.AutoPush.NeedsManualSync);

        // With preview disabled the warning action should run the same manual push directly.
        _session.Settings.ShowPushPreview = false;
        rechecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.AutoPush.Changed += ObserveVerification;
        view.Frame();
        view.Click(view.Elements.Single(e => e.HasClass("fa-toast-action") && e.AriaLabel == Texts.Push));
        Assert.Same(dialog, _router.Get<DeploymentWindow>());
        view.Until(() => rechecked.Task.IsCompleted);
        shell.AutoPush.Changed -= ObserveVerification;
        Assert.True(shell.AutoPush.Verified);
        Assert.False(shell.AutoPush.NeedsManualSync);
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-toast-action") && e.AriaLabel == Texts.Push);
    }

    [Fact]
    public async Task ZipEncodingOpensWithReuseSelectedAndReturnsTheFirstCodePage()
    {
        using var shell = new MainAppShell(_session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        var response = shell.ChooseEncoding(new ZipNamePrompt("demo.zip", [new(936, "GBK", "武器.vpk")]), default);
        view.Until(() => _router.Get<ZipNameDialog>() != null);
        var dialog = _router.Get<ZipNameDialog>()!;
        using var child = new HeadlessView(dialog);
        VerifyScrollbars(child);
        Assert.True(dialog.Reuse);
        Assert.Contains(child.Elements, e => e.AriaLabel == Texts.ZipReuseEncoding);
        Click(child, Texts.Confirm);
        view.Until(() => response.IsCompleted);
        Assert.Equal(new ZipNameSelection(936, true), await response);
    }

    [Fact]
    public async Task ConversionPreservesIdentityReferencesDependenciesTagsCoverAndPriority()
    {
        var item = Workshop();
        var id = item.Id;
        item.Priority = 37;
        item.AddTag("Preserve");
        item.IsEnabled = true;
        item.CustomImagePath = "cover.png";
        var dependency = Library.GetDescendants().OfType<LocalVpkAddon>().First();
        item.AddDependentAddon(dependency.Id);
        var reference = AddonNode.Create<RefAddonNode>(Library);
        reference.SourceAddonId = id;
        var tool = new WorkshopToLocalWindow(Tools);
        tool.Preselect([item]);
        using var view = new HeadlessView(tool);
        VerifyScrollbars(view);
        Assert.True(Assert.Single(tool.Rows).Ready);
        tool.Filter("nothing", 0);
        Assert.Empty(tool.Rows);
        tool.Preselect([item]);
        await tool.ConvertAsync(_ => Task.FromResult(false));
        Assert.True(item.IsValid);
        await tool.ConvertAsync(_ => Task.FromResult(true));
        // Conversion starts a conflict scan. Let it finish before teardown destroys the nodes.
        if (Library.CheckTask is { } check) await check.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(Library.TryGetNodeById(id, out var resolved), tool.Result);
        var local = Assert.IsType<LocalVpkAddon>(resolved);
        Assert.Equal(37, local.Priority);
        Assert.True(local.IsEnabled);
        Assert.Contains("Preserve", local.Tags);
        Assert.Equal("cover.png", local.CustomImagePath);
        Assert.Equal((ulong)101, local.FormerPublishedFileId);
        Assert.Contains(dependency.Id, local.DependentAddonIds);
        Assert.Equal(id, reference.SourceAddonId);
        Assert.True(File.Exists(local.FullFilePath));
    }

    [Fact]
    public void FinderDeduplicatesRecursiveVpkFilesCreatesAndLocatesMatches()
    {
        var addon = Workshop();
        var directory = Directory.CreateDirectory(Path.Join(addon.FullFilePath, "sub"));
        File.WriteAllBytes(Path.Join(directory.FullName, "101.vpk"), [3]);
        File.WriteAllBytes(Path.Join(directory.FullName, "other.vpk"), [3]);
        var finder = new WorkshopVpkFinderWindow(Tools, () => null);
        using var view = new HeadlessView(finder);
        Assert.Equal(1, finder.FindFromDirectory(addon.FullFilePath));
        Assert.Equal(0, finder.FindFromDirectory(addon.FullFilePath));
        VerifyScrollbars(view);
        Click(view, Texts.LocateAddon);
        Assert.Same(addon, _located);
        finder.Create();
        Assert.Equal(2, Library.GetDescendants().OfType<WorkshopVpkAddon>().Count(n => n.PublishedFileId == 101));
    }

    [Fact]
    public async Task CleanerRetainsCurrentFileAndHonorsConfirmation()
    {
        var addon = Workshop();
        var old = Path.Join(addon.FullFilePath, "old.vpk");
        File.WriteAllBytes(old, [0]);
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-3));
        var cleaner = new FileCleanerWindow(Tools);
        using var view = new HeadlessView(cleaner);
        Assert.Equal(1, cleaner.FindRedundantVpkFiles());
        VerifyScrollbars(view);
        await cleaner.DeleteAllAsync(() => Task.FromResult(false));
        Assert.True(File.Exists(old));
        await cleaner.DeleteAllAsync(() => Task.FromResult(true));
        Assert.False(File.Exists(old), cleaner.Summary);
        Assert.True(File.Exists(Path.Join(addon.FullFilePath, "101.vpk")));
        Assert.Equal(0, cleaner.Count);
    }

    [Fact]
    public async Task AutoNameUsesWorkshopPreviewSelectionAndEditableApply()
    {
        var item = Workshop();
        var tool = new AddonNameAutoSetterWindow(Tools) { ForceWorkshop = true };
        using var view = new HeadlessView(tool);
        tool.AddTargets([item, item]);
        var work = tool.StartAsync();
        view.Until(() => work.IsCompleted);
        await work;
        var job = Assert.Single(tool.Jobs);
        Assert.Equal("Portable Fixture", job.Target);
        Assert.False(job.Running);
        VerifyScrollbars(view);
        job.Selected = false;
        Assert.Equal(0, tool.Apply(tool.Jobs));
        Assert.Equal("Workshop Fixture", item.Name);
        job.Selected = true;
        job.Target = "Reviewed";
        Assert.Equal(0, tool.Apply(tool.Jobs));
        Assert.True(job.Applied);
        Assert.Equal("Reviewed", item.Name);
    }

    [Fact]
    public void FixerSanitizesWithoutOverwritingExistingTargets()
    {
        var file = Path.Join(Library.DirectoryPath, "  rename .vpk");
        File.WriteAllBytes(file, [1]);
        var original = Path.Join(Library.DirectoryPath, "rename.vpk");
        File.WriteAllBytes(original, [2]);
        var fixer = new FileNameFixerWindow(Tools);
        using var view = new HeadlessView(fixer);
        Assert.DoesNotContain(fixer.Items, item => Path.GetFileName(item.FilePath) == ".fireaxe-spike");
        var row = Assert.Single(fixer.Items, item => item.FilePath == file);
        VerifyScrollbars(view);
        Click(view, Texts.Fix);
        Assert.True(row.Fixed);
        Assert.NotEqual(original, row.NewFilePath);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(row.NewFilePath));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(original));
    }

    [Fact]
    public void TagManagerReordersRenamesAndDistinguishesRemoveFromDeleteCompletely()
    {
        var manager = new AddonTagManagerWindow(Tools);
        using var view = new HeadlessView(manager);
        VerifyScrollbars(view);
        manager.Add("Alpha");
        manager.Add("Beta");
        manager.Select("Beta");
        manager.Move(-1);
        Assert.Equal("Beta", Library.CustomTags[^2]);
        manager.Move(1);
        Assert.Equal("Beta", Library.CustomTags[^1]);
        manager.Rename("Beta", "Gamma");
        Assert.DoesNotContain("Beta", Library.CustomTags);
        var addon = Library.Nodes[0];
        addon.AddTag("Gamma");
        manager.Remove(false);
        Assert.DoesNotContain("Gamma", Library.CustomTags);
        Assert.Contains("Gamma", addon.Tags);
        manager.Add("Gamma");
        manager.Select("Gamma");
        manager.Remove(true);
        Assert.DoesNotContain("Gamma", addon.Tags);
        Assert.Contains("Alpha", Library.CustomTags);
        var json = File.ReadAllText(Path.Join(Library.DirectoryPath, AddonRoot.SaveFileName));
        Assert.Contains("Alpha", json);
    }

    [Fact]
    public void BatchTagEditorLaunchesNativeInputAndAppliesToEachTarget()
    {
        var targets = Library.Nodes.Take(2).ToArray();
        var editor = new AddonTagEditorWindow(Tools, targets);
        using var view = new HeadlessView(editor);
        VerifyScrollbars(view);
        Click(view, Texts.Add);
        var add = Assert.IsType<AddAddonTagWindow>(_router.Get<AddAddonTagWindow>());
        using var input = new HeadlessView(add);
        VerifyScrollbars(input);
        Assert.Contains("HD", add.Existing);
        add.Draft = "Shared";
        Click(input, Texts.Ok);
        view.Until(() => targets.All(n => n.Tags.Contains("Shared")));
        editor.Select("Shared");
        editor.Remove(false);
        Assert.All(targets, n => Assert.DoesNotContain("Shared", n.Tags));
    }

    [Fact]
    public void PickerSearchFiltersByKindExcludesOriginAndReturnsSelection()
    {
        var addon = Workshop();
        IReadOnlyList<AddonNode>? selected = null;
        var tool = new AddonNodePickerWindow(Tools, Texts.Select, false, nodes => selected = nodes, Library.Nodes[0]);
        using var view = new HeadlessView(tool);
        VerifyScrollbars(view);
        Assert.DoesNotContain(Library.Nodes[0], tool.Rows);
        tool.Filter("Workshop Fixture", 2);
        Assert.Empty(tool.Rows);
        tool.Filter("workshop fixture", 1);
        Assert.Same(addon, Assert.Single(tool.Rows));
        tool.Select(addon);
        view.Frame();
        Click(view, Texts.Confirm);
        Assert.Same(addon, Assert.Single(selected!));
    }

    [Fact]
    public void ImagePreviewValidatesSandboxAndClearsWithoutRemovingImage()
    {
        var addon = Library.Nodes[0];
        var cover = Path.Join(Library.DirectoryPath, "custom.png");
        File.Copy(_thumbs.SampleCovers[0], cover);
        var image = new AddonNodeCustomizeImageWindow(Tools, addon);
        using var view = new HeadlessView(image);
        VerifyScrollbars(view);
        Assert.Throws<IOException>(() => image.SetImage(_thumbs.SampleCovers[0]));
        image.SetImage(cover);
        view.Frame();
        Assert.Equal("custom.png", addon.CustomImagePath);
        Assert.Equal(cover, _thumbs.ResolveCoverPath(addon, true));
        Click(view, Texts.Remove);
        Assert.Null(addon.CustomImagePath);
        Assert.True(File.Exists(cover));
    }

    [Fact]
    public void OperationProgressCancelsOnlyOnceAndClosesAfterWorkerFinishes()
    {
        bool? completed = null;
        int cancellations = 0;
        var progress = new OperationsProgressWindow(_state, Texts.Import, () => cancellations++, value => completed = value);
        using var view = new HeadlessView(progress);
        progress.Report(3, 7, "3/7");
        VerifyScrollbars(view);
        Assert.Equal(3, progress.Completed);
        Assert.Equal(7, progress.Total);
        Click(view, Texts.Cancel);
        progress.Cancel();
        Assert.Equal(1, cancellations);
        Assert.Null(completed);
        progress.Complete();
        Assert.False(completed);
    }

    [Fact]
    public void DeletionFailureRemainsVisibleUntilAcknowledged()
    {
        bool? result = null;
        var progress = new OperationsProgressWindow(_state, Texts.Deleting, null, done => result = done);
        using var view = new HeadlessView(progress);
        progress.RecordDeletion("ok.vpk", null);
        progress.RecordDeletion("busy.vpk", new IOException("busy"));
        progress.Report(2, 2, Texts.OperationsProgress_Deletion_DoneWithFailure.FormatNoThrow(1, 1));
        progress.Complete(false);
        VerifyScrollbars(view);
        Assert.Equal(1, progress.Failures);
        Assert.True(progress.Done);
        Assert.Null(result);
        Assert.Contains(view.Elements, e => e.TextContent?.Contains("busy.vpk") == true);
        Click(view, Texts.Confirm);
        Assert.True(result);
    }

    [Fact]
    public async Task DialogSemanticsSelectableDetailsClipboardAndKeyboardDefaults()
    {
        foreach (var semantic in Enum.GetValues<FireAxeDialogSemantic>())
        {
            var replies = new List<bool>();
            var error = semantic == FireAxeDialogSemantic.Exception ? new IOException("offline fixture") : null;
            var dialog = new FireAxeDialogContent(_state, "Title", "Body", semantic, replies.Add, error, _profile.Paths.LogsDirectory);
            using var view = new HeadlessView(dialog);
            VerifyScrollbars(view);
            Assert.Contains(view.Elements, e => e.HasClass("fa-selectable") && e.TextContent == "Body");
            if (error != null)
            {
                Assert.False(dialog.Expanded);
                Click(view, Texts.Details);
                Assert.True(dialog.Expanded);
                Click(view, Texts.CopyErrorDetails);
                view.Until(() => dialog.CopyStatus != null);
                Assert.Equal(Texts.ErrorDetailsCopied, dialog.CopyStatus);
                Assert.Equal(error.ToString(), await view.Root.Host!.Platform.Clipboard.GetTextAsync());
            }
            var body = view.Elements.First(e => e.HasClass("fa-tool-body"));
            if (error != null) body.Focus(); // Restore focus from Copy Details.
            else Assert.Same(Assert.Single(view.Elements, e => e.HasClass("fa-dialog-btn") && e.HasClass("primary")),
                view.Root.FocusManager.FocusedElement);
            view.Window.TypeKey(PhysicalKey.Enter);
            view.Window.TypeKey(PhysicalKey.Escape);
            view.Frame();
            Assert.Equal([semantic != FireAxeDialogSemantic.Danger, false], replies);
        }
    }

    [Fact]
    public void AboutOpensOfflineLicenseReaderAndEveryNoticeIsEmbedded()
    {
        using var view = new HeadlessView(new AboutWindow(_state, _router, _profile.Paths));
        VerifyScrollbars(view);
        Assert.Contains(view.Elements, e => e.TextContent?.Contains("0.9.0") == true);
        Click(view, Texts.OpenSourceLicenses);
        var licenses = Assert.IsType<OpenSourceLicensesWindow>(_router.Get<OpenSourceLicensesWindow>());
        using var reader = new HeadlessView(licenses);
        VerifyScrollbars(reader);
        string[] expected = ["Apache License", "SteamKit2", "GNU LESSER GENERAL PUBLIC LICENSE", "FireAxe Next", "AwAUI", "Lucide"];
        for (int i = 0; i < expected.Length; i++)
        {
            licenses.Select(i);
            reader.Frame();
            Assert.Contains(expected[i], OpenSourceLicensesWindow.Read(OpenSourceLicensesWindow.Files[i]), StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("ISC", OpenSourceLicensesWindow.Read("Lucide-LICENSE.txt"));
        Assert.Contains("MIT", OpenSourceLicensesWindow.Read("Lucide-LICENSE.txt"));
    }

    [Fact]
    public async Task IsolatedInstanceWakeAndRestartWaitForOwnerOrCancellation()
    {
        using var message = new HeadlessView(new AppAlreadyRunningMessageWindow(_state));
        VerifyScrollbars(message);
        Assert.Contains(message.Elements, e => e.TextContent == Texts.AppAlreadyRunningMessage);
        var name = "FireAxeNext_AwAUI_Test_" + Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid().ToString("N");
        Assert.Equal(id, Program.RestartId(["--restart", id, "--synthetic-count", "1"]));
        Assert.Null(Program.RestartId(["--restart", "invalid"]));
        using var signal = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        using var cancel = new EventWaitHandle(false, EventResetMode.ManualReset, id);
        var owner = Task.Factory.StartNew(() =>
        {
            using var mutex = new AppMutex(name);
            Assert.True(mutex.TryEnter(null));
            mutex.Listen(signal.Set);
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(15)));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            using var second = new AppMutex(name);
            Assert.False(second.TryEnter(null));
            Assert.True(signal.Wait(TimeSpan.FromSeconds(5)));
            cancel.Set();
            Assert.False(second.TryEnter(id));
            cancel.Reset();
            using var waiting = new ManualResetEventSlim();
            var next = Task.Factory.StartNew(() =>
            {
                using var replacement = new AppMutex(name);
                waiting.Set();
                return replacement.TryEnter(id);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(waiting.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(next.IsCompleted);
            release.Set();
            Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { release.Set(); await owner; }
    }

    private sealed class ReleaseHandler : HttpMessageHandler
    {
        internal readonly List<string> Hosts = [];
        internal bool Tamper;
        private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("inert preview fixture");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Hosts.Add(uri.Host);
            if (uri.Host == "api.github.com")
            {
                var json = System.Text.Json.JsonSerializer.Serialize(new
                {
                    tag_name = "v0.9.1", body = "## 更新内容\n- 新版本\n## Highlights\n- Offline update",
                    assets = new[] { new
                    {
                        name = "FireAxe-Next-0.9.1-win-x64.zip",
                        browser_download_url = "https://github.com/HadwinOFE/Fireaxe-Next/releases/download/v0.9.1/FireAxe-Next-0.9.1-win-x64.zip",
                        digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Bytes)), size = Bytes.Length
                    } }
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(json), RequestMessage = request });
            }
            return Task.FromResult(uri.Host == "github.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Tamper ? [1, 2] : Bytes) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    [Fact]
    public async Task UpdateSessionUsesOfflineHandlerLocalizesAndRejectsCorruptMirrorFallback()
    {
        var http = new ReleaseHandler();
        using var session = LibrarySession.OpenSandbox(_profile.Paths, 3, http);
        session.Settings.GitHubMirrorMode = GitHubMirrorMode.GhProxyCom;
        var checks = new AppUpdateSession(_ => { });
        var outcome = await checks.CheckAsync(false, token => AppUpdateViewModel.CheckAsync(session, token));
        Assert.True(outcome.HasValue);
        Assert.False(outcome.Value.Silent);
        var release = outcome.Value.Result;
        Assert.Equal(AppUpdateCheckStatus.UpdateAvailable, release.Status);
        Assert.True(release.IsMetadataFromOfficialSource);
        Assert.Equal("v0.9.1", release.LatestTagName);
        Assert.Equal("https://ghfast.top/", AppUpdateChannel.ResolveMirrorPrefix(GitHubMirrorMode.GhFastTop, null));
        Assert.Null(AppUpdateChannel.ResolveMirrorPrefix(GitHubMirrorMode.Custom, "http://example.org"));
        Assert.Equal("https://mirror.example.org/", AppUpdateChannel.ResolveMirrorPrefix(GitHubMirrorMode.Custom, "https://mirror.example.org"));
        Assert.Null(AppUpdateChannel.ResolveMirrorPrefix(GitHubMirrorMode.Official, null));

        // Exercise Core's integrity consent gate without opening a network transport.
        var consent = await AppSelfUpdater.PrepareUpdateAsync(session.Settings.Routes, release with { PackageSha256 = null },
            GitHubMirrorMode.GhProxyCom, null, false, null, default);
        Assert.Equal(AppSelfUpdatePrepareStatus.RequiresMirrorIntegrityConfirmation, consent.Status);

        // The public Core updater only accepts its own no-redirect leases. This fake
        // preparation uses the injected offline client, never stages an executable.
        async Task<AppSelfUpdatePrepareResult> Prepare(bool confirmed, IProgress<AppSelfUpdateProgress> progress, CancellationToken ct)
        {
            Assert.False(confirmed);
            var package = new Uri(release.PackageDownloadUrl!);
            var mirror = AppUpdateChannel.RewriteDownloadUrl(package, session.Settings.GitHubMirrorMode, null);
            using var response = await session.OfflineHttpClient.GetAsync(mirror, ct);
            var bytes = response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(ct)
                : await session.OfflineHttpClient.GetByteArrayAsync(package, ct);
            progress.Report(new(bytes.Length, bytes.Length, bytes.Length));
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            return new(digest == release.PackageSha256 ? AppSelfUpdatePrepareStatus.Ready :
                AppSelfUpdatePrepareStatus.IntegrityCheckFailed, ExpectedSha256: digest);
        }

        using var model = new AppUpdateViewModel(session, release, Prepare);
        Assert.Equal("新版本", Assert.Single(model.Notes(false)).Body);
        Assert.Equal("Offline update", Assert.Single(model.Notes(true)).Body);
        var window = new AppUpdateWindow(_state, model, () => { }, _ => throw new InvalidOperationException(), () => { });
        using var view = new HeadlessView(window);
        VerifyScrollbars(view);
        http.Tamper = true;
        Click(view, Texts.DownloadAndUpdate);
        view.Until(() => !model.IsDownloading);
        Assert.Equal(Texts.UpdateIntegrityFailed, model.Error);
        Assert.False(model.IsReady);
        http.Tamper = false;
        Click(view, Texts.DownloadAndUpdate);
        view.Until(() => model.IsReady);
        Assert.Equal(100, model.Percent);
        Assert.Equal(["api.github.com", "gh-proxy.com", "github.com", "gh-proxy.com", "github.com"], http.Hosts);
        Assert.Contains(view.Elements, e => e.AriaLabel == Texts.RestartAndUpdate);
    }

    [Fact]
    public void ShellMenusRouteMaintenanceTagAndHelpActionsToIndependentWindows()
    {
        using var shell = new MainAppShell(_session, _state, _router, (_, _) => { });
        using var view = new HeadlessView(shell);
        void Open<T>(string menu, string command) where T : class
        {
            Click(view, menu);
            var entry = Assert.Single(view.Elements, e => e.Role == Role.MenuItem && e.AriaLabel == command);
            view.Click(entry);
            view.Frame();
            Assert.NotNull(_router.Get<T>());
        }
        Open<WorkshopToLocalWindow>(Texts.Tools, Texts.WorkshopToLocal);
        Open<WorkshopVpkFinderWindow>(Texts.Tools, Texts.WorkshopVpkFinder);
        Open<FileCleanerWindow>(Texts.Tools, Texts.FileCleaner);
        Open<AddonNameAutoSetterWindow>(Texts.Tools, Texts.AddonNameAutoSetter);
        Open<FileNameFixerWindow>(Texts.Tools, Texts.FileNameFixer);
        Open<AddonTagManagerWindow>(Texts.Tools, Texts.TagManager);
        Open<AboutWindow>(Texts.Help, Texts.AboutApp);
        Open<OpenSourceLicensesWindow>(Texts.Help, Texts.OpenSourceLicenses);
    }

    [Fact]
    public async Task ManualCheckAdoptsStartupRequestAndCancelHidesProgress()
    {
        var changes = new List<bool>();
        var session = new AppUpdateSession(changes.Add, (_, _) => Task.CompletedTask);
        var response = new TaskCompletionSource<AppUpdateCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startup = session.CheckAsync(true, ct => response.Task.WaitAsync(ct));
        Assert.Empty(changes);
        Assert.Null(await session.CheckAsync(false, _ => throw new InvalidOperationException("Duplicate request")));
        Assert.Equal([true], changes);
        session.Cancel();
        Assert.Null(await startup);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void NativeToolsHaveOwnersIconsThemedChromeAndRootBoundLifetime()
    {
        using var icon = IconLoader.TryLoadAppIcon();
        Assert.NotNull(icon);
        var router = new ToolWindowManager(_state, icon, _profile.Paths);
        var tools = Tools with { Windows = router };
        var platform = new HeadlessPlatform();
        using var builder = AwAppBuilder.Create().UsePlatform(platform).UseSoftwareRenderer()
            .UseShutdownMode(ShutdownMode.OnExplicitShutdown).UseSynchronizationContext(false)
            .UseStyleSheet(AwAUI.Themes.Fluent.FluentTheme.StyleSheet).UseStyleSheet(FireAxeTheme.CreateStyleSheet());
        var app = new WindowTests.TestApplication(router, platform, (owner, windows) =>
        {
            (string Key, Func<IAppWindowContent> Create)[] cases =
            [
                ("tag-manager", () => new AddonTagManagerWindow(tools)),
                ("tag-editor", () => new AddonTagEditorWindow(tools, [Library.Nodes[0]])),
                ("custom-image", () => new AddonNodeCustomizeImageWindow(tools, Library.Nodes[0])),
                ("workshop-local", () => new WorkshopToLocalWindow(tools)),
                ("workshop-finder", () => new WorkshopVpkFinderWindow(tools, () => null)),
                ("file-cleaner", () => new FileCleanerWindow(tools)),
                ("filename-fixer", () => new FileNameFixerWindow(tools)),
                ("auto-name", () => new AddonNameAutoSetterWindow(tools)),
                ("import-result", () => new AddonImportResultWindow(tools, null, ["demo"]))
            ];
            foreach (var entry in cases)
                router.OpenOrActivate(new(entry.Key, entry.Key, 760, 640, 480, 340, Library), entry.Create);
            router.OpenOrActivate(new("about", Texts.AboutApp, 600, 500, 380, 320),
                () => new AboutWindow(_state, router, _profile.Paths));
            var about = Assert.IsType<Window>(windows.Find("about"));
            var modal = router.ShowDialogAsync<bool>(new("licenses", Texts.OpenSourceLicenses, 800, 600, 480, 320, Owner: about),
                _ => new OpenSourceLicensesWindow(_state));
            var licenses = Assert.IsType<Window>(windows.Find("licenses"));
            Assert.True(about.IsModalBlocked);
            Assert.Same(about, licenses.Owner);
            var bound = cases.Select(entry => Assert.IsType<Window>(windows.Find(entry.Key))).ToArray();
            Assert.All(bound, window => Assert.Same(owner, window.Owner));
            foreach (bool dark in new[] { false, true })
            {
                _state.Dark = dark;
                _state.NotifyChanged();
                Assert.All(windows.Windows, window =>
                {
                    Assert.Same(icon, window.Icon);
                    Assert.Equal(dark ? WindowTheme.Dark : WindowTheme.Light, window.Theme);
                    Assert.Equal(owner.TitleBarColor, window.TitleBarColor);
                    Assert.Equal(owner.TitleBarTextColor, window.TitleBarTextColor);
                    Assert.Equal(ScrollbarStyle.Overlay, window.Host!.Pipeline.EffectiveScrollbarStyle);
                });
            }
            router.CloseForRoot(Library);
            Assert.All(bound, window => Assert.True(window.IsClosed));
            Assert.False(about.IsClosed);
            Assert.False(modal.IsCompleted);
            licenses.Close(true);
            Assert.False(about.IsModalBlocked);
        });
        Assert.Equal(0, builder.RunApplication(app, []));
        app.ThrowIfFailed();
    }
}

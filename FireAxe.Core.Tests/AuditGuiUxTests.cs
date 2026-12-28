extern alias Gui;

using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReactiveUI.Avalonia;
using Xunit;
using Models = Gui::FireAxe.ViewModels;
using GuiViews = Gui::FireAxe.Views;
using Texts = Gui::FireAxe.Resources.Texts;
using Scene = Gui::FireAxe.ExceptionExplanationScene;
using AppSettings = Gui::FireAxe.AppSettings;
using PrepareStatus = FireAxe.AppSelfUpdatePrepareStatus;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public sealed partial class AuditGuiUxTests
{
    private static string GuiFile(string directory, string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(root.FullName, "FireAxe.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException("FireAxe.sln");
        return Path.Join(root.FullName, "FireAxe.GUI", directory, name);
    }

    [Fact]
    public void ViewsAvoidMultiBindingAndLiteralTransparentBackgrounds()
    {
        foreach (var file in Directory.EnumerateFiles(GuiFile("Views", ""), "*.axaml", SearchOption.AllDirectories))
        {
            var elements = XDocument.Load(file).Descendants().ToArray();
            Assert.DoesNotContain(elements, element => element.Name.LocalName == "MultiBinding");
            Assert.DoesNotContain(elements, element => (string?)element.Attribute("Background") == "Transparent"
                || ((string?)element.Attribute("Property") == "Background" && (string?)element.Attribute("Value") == "Transparent"));
        }
    }

    [Theory]
    [InlineData("ignoredModsTab")]
    [InlineData("ignoreRulesTab")]
    public void SwitchingIgnoreTabsDoesNotFadeTheOuterPanel(string tab)
    {
        var document = XDocument.Load(GuiFile("Views", "VpkConflictIgnoreManagerWindow.axaml"));
        var panel = document.Descendants().Single(e => e.Name.LocalName == "Panel"
            && (string?)e.Attribute("IsVisible") == $"{{Binding #{tab}.IsSelected}}");
        Assert.DoesNotContain(panel.Attributes(), a => a.Name.LocalName == "Motion.FadeOnShow");
    }

    [Fact]
    public void RefreshAndImportFollowsRootInExplorerNavigation()
    {
        var document = XDocument.Load(GuiFile("Views", "AddonNodeExplorerView.axaml"));
        XNamespace ui = "https://github.com/avaloniaui";
        var root = Assert.Single(document.Descendants(ui + "Button"),
            button => (string?)button.Attribute("Command") == "{Binding GotoRootCommand}");
        var navigation = root.Parent!;
        var refresh = Assert.Single(navigation.Elements(ui + "Button"),
            button => (string?)button.Attribute("Command") == "{Binding ImportCurrentGroupCommand}");
        Assert.Equal(1, (int)root.Attribute("Grid.Column")!);
        Assert.Equal(2, (int)refresh.Attribute("Grid.Column")!);
        Assert.Equal("Regular", (string?)refresh.Attribute("Classes"));
        Assert.Equal("{x:Static r:Texts.RefreshAndImport}", (string?)refresh.Attribute("AutomationProperties.Name"));
        Assert.Equal("{x:Static r:Texts.RefreshAndImportTip}", (string?)refresh.Attribute("ToolTip.Tip"));
        Assert.Equal("{StaticResource icon_sync}", (string?)refresh.Element(ui + "PathIcon")?.Attribute("Data"));
        Assert.Equal(3, (int)navigation.Element(ui + "ScrollViewer")!.Attribute("Grid.Column")!);
        Assert.Equal(4, (int)navigation.Element(ui + "StackPanel")!.Attribute("Grid.Column")!);
    }

    [Fact]
    public void GuiRuntimeConfigConservesMemory()
    {
        using var config = System.Text.Json.JsonDocument.Parse(File.ReadAllText(GuiFile("", "runtimeconfig.template.json")));
        Assert.Equal(5, config.RootElement.GetProperty("configProperties").GetProperty("System.GC.ConserveMemory").GetInt32());
    }

    [Theory]
    [InlineData("en", "Dismiss", "Manage Left 4 Dead 2 mods hierarchically by group.")]
    [InlineData("zh-Hans", "不再提示", "以组为单位，层级管理《求生之路 2》模组。")]
    public void AnnouncementAndAboutCopy(string language, string dismiss, string description)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        Assert.Equal(dismiss, Texts.ResourceManager.GetString(nameof(Texts.DismissAnnouncement), culture));
        Assert.Equal(description, Texts.ResourceManager.GetString(nameof(Texts.AppDescription), culture));
    }

    [Fact]
    public void DeploymentPreviewHasItsOwnMenuAndToolbarIcon()
    {
        var window = XDocument.Load(GuiFile("Views", "MainWindow.axaml"));
        var tools = XDocument.Load(GuiFile("Views", "ToolsPanel.axaml"));
        var preview = window.Descendants().Concat(tools.Descendants()).Where(e =>
            (string?)e.Attribute("Command") == "{Binding OpenDeploymentWindowCommand}").ToArray();
        Assert.Equal(2, preview.Length);
        Assert.All(preview, control => Assert.Equal("Button", control.Name.LocalName));
        static string? Icon(XElement control) => (string?)control.Descendants()
            .Single(e => e.Name.LocalName == "PathIcon").Attribute("Data");
        Assert.All(preview, control => Assert.Equal("{StaticResource icon_deployment_preview}", Icon(control)));
        var usage = tools.Descendants().Single(e =>
            (string?)e.Attribute("Command") == "{Binding OpenVpkResourceUsageWindowCommand}");
        Assert.Equal("{StaticResource icon_chart}", Icon(usage));
    }

    [Fact]
    public void ResourceNamesAndDesignerLookupsAreUniqueAndInSync()
    {
        static string[] Keys(string file) => XDocument.Load(GuiFile("Resources", file)).Root!
            .Elements("data").Select(e => e.Attribute("name")!.Value).Order(StringComparer.Ordinal).ToArray();
        var english = Keys("Texts.resx");
        Assert.Equal(1110, english.Length);
        Assert.Contains("AddonDownloadFailedProblemExplain_ArchiveNotVpk", english);
        Assert.Contains("RemoveFromLibrary", english);
        Assert.Contains("SaveAsArchiveFormat", english);
        Assert.Contains("SaveRawWorkshopFileAs", english);
        Assert.Contains("SaveRawWorkshopFileSucceeded", english);
        Assert.Contains("SaveRawWorkshopFileSucceededAndRemoved", english);
        Assert.Contains("WorkshopNonVpkArchiveProblemTitle", english);
        Assert.Contains("WorkshopNonVpkArchiveSecurityWarningTitle", english);
        Assert.Contains("WorkshopNonVpkArchiveSecurityWarningBody", english);
        Assert.Contains("AutoPushDelayRecommended", english);
        Assert.Contains("PushNoChanges", english);
        Assert.Contains("AutoPushRecoveryStatus", english);
        Assert.Contains("AutoPushNoPreview", english);
        Assert.Contains("AutoPushPauseAction", english);
        Assert.Contains("AutoPushResumeAction", english);
        Assert.Contains("AutoPushRecovery", english);
        Assert.Contains("ZipNameEncoding", english);
        Assert.Contains("ZipNameHint", english);
        Assert.Contains("ZipReuseEncoding", english);
        Assert.DoesNotContain("DiscoveryNextCountdown", english);
        Assert.Contains("DiscoveryViewTree", english);
        Assert.Contains("DiscoveryBackToSelection", english);
        Assert.Distinct(english);
        Assert.Equal(english, Keys("Texts.zh-Hans.resx"));
        string source = File.ReadAllText(GuiFile("Resources", "Texts.Designer.cs"));
        foreach (string pattern in new[] { @"public static string (\w+)\b", """ResourceManager\.GetString\("(\w+)",""" })
            Assert.Equal(english, Regex.Matches(source, pattern).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
        foreach (string removed in new[] { "InvalidUri", "RestartNow", "SaveAddonRootFileSuccess", "WebProxyChangedRestartMessage" })
            Assert.DoesNotContain(removed, english);
    }

    [Theory]
    [InlineData("en", "Security Warning", "malicious executables", "verify the author and source")]
    [InlineData("zh-Hans", "安全风险提示", "恶意可执行文件", "确认作者与来源可信")]
    public void WorkshopArchiveSecurityWarningPrecedesArchiveActions(string language, string title, string risk, string advice)
    {
        var view = XDocument.Load(GuiFile("Views", "WorkshopVpkAddonSectionView.axaml"));
        XNamespace ui = "https://github.com/avaloniaui";
        var card = view.Root!.Element(ui + "StackPanel")!.Elements().First();
        Assert.Equal(ui + "Border", card.Name);
        Assert.Equal("nonVpkArchiveSecurityWarningCard", (string?)card.Attribute("Name"));
        Assert.Equal("{Binding CanSaveRawArchive}", (string?)card.Attribute("IsVisible"));
        Assert.Equal("{x:Static r:Texts.WorkshopNonVpkArchiveSecurityWarningTitle}",
            (string?)card.Descendants(ui + "TextBlock").Single().Attribute("Text"));
        Assert.Equal("{x:Static r:Texts.WorkshopNonVpkArchiveSecurityWarningBody}",
            (string?)card.Descendants(ui + "SelectableTextBlock").Single().Attribute("Text"));

        var culture = CultureInfo.GetCultureInfo(language);
        Assert.Equal(title, Texts.ResourceManager.GetString(nameof(Texts.WorkshopNonVpkArchiveSecurityWarningTitle), culture));
        var body = Texts.ResourceManager.GetString(nameof(Texts.WorkshopNonVpkArchiveSecurityWarningBody), culture);
        Assert.Contains(risk, body);
        Assert.Contains(advice, body);
    }

    [Theory]
    [InlineData("release.yml")]
    [InlineData("pre-release.yml")]
    public void BothReleaseChannelsPublishRelinkingMaterials(string workflow)
    {
        string yaml = File.ReadAllText(GuiFile("../.github/workflows", workflow));
        Assert.Contains("./scripts/package-lgpl-materials.ps1 -Version", yaml);
        var files = yaml[yaml.LastIndexOf("files: |", StringComparison.Ordinal)..].Split('\n').Select(line => line.Trim());
        const string package = "FireAxe-Next-${{ steps.ver.outputs.version }}-lgpl-relink-materials.zip";
        Assert.Contains(package, files);
        Assert.Contains(package + ".sha256", files);
    }

    [Fact]
    public void AnonymousProbeAcceptsOnlyReadOnlyOptions()
    {
        Assert.True(Gui::FireAxe.RouteDiagnosticsCli.ParseAnonymous([], out var id, out var mode));
        Assert.Equal(2419345608UL, id);
        Assert.Equal(ProxyMode.System, mode);
        Assert.True(Gui::FireAxe.RouteDiagnosticsCli.ParseAnonymous(["--id", "23", "--proxy-mode", "direct"], out id, out mode));
        Assert.Equal(23UL, id);
        Assert.Equal(ProxyMode.Direct, mode);
        foreach (string[] args in new string[][] { ["--id"], ["--id", "0"], ["--proxy-mode", "custom"],
            ["--id", "23", "--id", "24"], ["--out", "file"] })
            Assert.False(Gui::FireAxe.RouteDiagnosticsCli.ParseAnonymous(args, out _, out _));
    }

    [Fact]
    public void DiscoveryAndSelectionAreVirtualizedWithoutCountdown()
    {
        var file = GuiFile("Views", "WorkshopDependencyWindow.axaml");
        var doc = XDocument.Load(file);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var panel in new[] { "Loading", "ContentGrid" })
        {
            var grid = doc.Descendants().Single(e => (string?)e.Attribute(x + "Name") == panel);
            Assert.Single(grid.Descendants(), e => e.Name.LocalName == "VirtualizingStackPanel");
        }
        var names = doc.Descendants().Select(e => (string?)e.Attribute(x + "Name"));
        Assert.Contains("ViewDiscoveryTreeButton", names);
        Assert.Contains("BackToSelectionButton", names);
        Assert.DoesNotContain("ProceedNextButton", names);
        var code = File.ReadAllText(file + ".cs");
        Assert.DoesNotContain("Countdown", code);
        Assert.DoesNotContain("Task.Delay", code);
        Assert.Contains("FillMode = FillMode.Forward", code);
        Assert.Contains("Task.WhenAll(exit.RunAsync", code);
        Assert.Contains("Unloaded=\"RowUnloaded\"", File.ReadAllText(file));
        var compact = doc.Descendants().Single(e => (string?)e.Attribute("IsVisible") == "{Binding IsCompactSingleItem}");
        Assert.DoesNotContain(compact.Descendants(), e => e.Name.LocalName is "CheckBox" or "ListBox");
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Click") == "SingleDownload");
        Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("ItemsSource") == "{Binding LogLines}");
        var stage = doc.Descendants().Single(e => (string?)e.Attribute("IsTabStop") == "{Binding HasEvents}");
        Assert.Equal("Button", stage.Name.LocalName);
        Assert.Contains(stage.Descendants(), e => e.Name.LocalName == "Flyout");
        Assert.Contains(stage.Descendants(), e => (string?)e.Attribute("Click") == "CopyDiagnostics");
        Assert.Contains(stage.Descendants(), e => (string?)e.Attribute("ItemsSource") == "{Binding History}");
        Assert.All(doc.Descendants().Where(e => (string?)e.Attribute("Click") is "Apply" or "Single" or "SingleDownload"),
            e => Assert.Equal("{Binding !IsStale}", (string?)e.Attribute("IsEnabled")));
    }

    [Theory]
    [InlineData("WorkshopDependencyWindow.axaml")]
    [InlineData("AddonDependencyTreeWindow.axaml")]
    public void BranchIconsUseThemeForegroundWithoutLocalOverrides(string file)
    {
        var doc = XDocument.Load(GuiFile("Views", file));
        string? Foreground(string selector) => doc.Descendants().Single(e => (string?)e.Attribute("Selector") == selector)
            .Elements().Single(e => (string?)e.Attribute("Property") == "Foreground").Attribute("Value")?.Value;
        Assert.Equal("{DynamicResource color_text_secondary}", Foreground("ToggleButton.Branch > PathIcon"));
        Assert.Equal("{DynamicResource color_text_on_accent}", Foreground("ToggleButton.Branch:checked > PathIcon"));
        var branch = doc.Descendants().Single(e => e.Name.LocalName == "ToggleButton" && (string?)e.Attribute("Classes") == "Branch");
        Assert.Null(branch.Elements().Single(e => e.Name.LocalName == "PathIcon").Attribute("Foreground"));
    }

    [Fact]
    public void DependencySelectionSurvivesTreeNavigation() => RunOnSta(nameof(CheckDependencySelection));

    private static WorkshopDependencies PreviewItems() => new(Enumerable.Range(1, 32).Select(i =>
        new WorkshopDependency((ulong)i, new PublishedFileDetails
        {
            HasGameId = true, TimeUpdated = 20, FileSize = 50, Title = $"Item {i}", FileUrl = "https://example.invalid/a.vpk",
            PreviewUrl = $"https://example.invalid/{i}.jpg"
        }, true)).ToArray(), false);

    private static void CheckDependencySelection()
    {
        SetupGui();
        var root = new AddonRoot { TaskScheduler = TaskScheduler.Default };
        using var block = root.BlockAutoCheck();
        foreach (string name in new[] { "first", "second" })
        {
            var node = AddonNode.Create<WorkshopVpkAddon>(root);
            node.Name = name;
            node.PublishedFileId = 2;
        }
        using var model = new Models.WorkshopDependencyViewModel(PreviewItems(), root, null, null, false,
            (_, _) => Task.FromException<Avalonia.Media.Imaging.Bitmap>(new InvalidDataException()));
        model.GroupNew = model.Link = true;
        model.GroupName = "preserved";
        model.Rows[2].Selected = false;
        var existing = model.Rows[1].Matches[1];
        model.Rows[1].Existing = existing;
        var review = new Models.WorkshopReview(root);
        var window = new GuiViews.WorkshopDependencyWindow(review);
        try
        {
            AwaitOnDispatcher(window.ShowModelAsync(model));
            Assert.True(window.FindControl<Button>("ViewDiscoveryTreeButton")!.IsVisible);
            AwaitOnDispatcher(window.SetTreeViewAsync(true));
            Assert.True(window.FindControl<Button>("BackToSelectionButton")!.IsVisible);
            Assert.Same(review.Progress, window.FindControl<Grid>("Loading")!.DataContext);
            Assert.False(window.FindControl<ProgressBar>("IndeterminateBar")!.IsIndeterminate);
            AwaitOnDispatcher(window.SetTreeViewAsync(false));
            var loading = window.FindControl<Grid>("Loading")!;
            var content = window.FindControl<Grid>("ContentGrid")!;
            Assert.False(loading.IsHitTestVisible);
            GuiViews.Motion.Register(() => true, () => true);
            window.Show();
            var first = window.SetTreeViewAsync(true);
            Assert.True(loading.IsVisible && content.IsVisible);
            Assert.False(content.IsHitTestVisible);
            var second = window.SetTreeViewAsync(false);
            GuiViews.Motion.Register(() => false, () => false);
            GuiViews.Motion.NotifySettingChanged(false);
            Assert.False(loading.IsVisible || loading.IsHitTestVisible);
            Assert.True(content.IsVisible && content.IsHitTestVisible);
            Assert.Null(content.RenderTransform);
            Assert.Equal(1, content.Opacity);
            AwaitOnDispatcher(Task.WhenAll(first, second));
            AwaitOnDispatcher(window.SetTreeViewAsync(true));
            Assert.False(content.IsVisible || content.IsHitTestVisible);
            AwaitOnDispatcher(window.SetTreeViewAsync(false));
            Assert.Same(model, window.DataContext);
            Assert.True(model.GroupNew && model.Link);
            Assert.Equal("preserved", model.GroupName);
            Assert.False(model.Rows[2].Selected);
            Assert.Same(existing, model.Rows[1].Existing);

            review.ReloadAsync = (_, _) => Task.FromException<Models.WorkshopChoice?>(new OperationCanceledException());
            AwaitOnDispatcher(window.RunInPlaceRetryAsync());
            Assert.True(model.IsStale && model.ShowFooterRetry);
            Assert.Same(model, window.DataContext);
            Assert.True(content.IsVisible);
            var buttons = window.FindControl<WrapPanel>("SelectionActions")!.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Contains(buttons, b => Equals(b.Content, Texts.Retry) && b.IsVisible && b.IsEnabled);
            Assert.Contains(buttons, b => Equals(b.Content, model.ApplyButtonText) && !b.IsEnabled);
            Assert.All(buttons.Where(b => Equals(b.Content, model.SinglePrimaryActionText)), b => Assert.False(b.IsEnabled));
        }
        finally
        {
            window.Close();
            AwaitOnDispatcher(root.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public void ConfirmationImagesAreLazyAndBounded() => RunOnSta(nameof(CheckLazyImages));

    private static void CheckLazyImages()
    {
        SetupGui();
        var root = new AddonRoot { TaskScheduler = TaskScheduler.Default };
        var calls = new List<string>();
        var fourth = new TaskCompletionSource();
        var pending = new TaskCompletionSource<Avalonia.Media.Imaging.Bitmap>();
        var tokens = new List<CancellationToken>();
        Task<Avalonia.Media.Imaging.Bitmap> Load(string url, CancellationToken token)
        {
            calls.Add(url);
            tokens.Add(token);
            if (calls.Count == 4) fourth.SetResult();
            return pending.Task;
        }
        using var model = new Models.WorkshopDependencyViewModel(PreviewItems(), root, null, null, false, Load);
        Assert.Empty(calls);
        foreach (var row in model.Rows.Take(4)) Assert.Null(row.Image);
        Assert.Equal(3, calls.Count);
        pending.SetException(new InvalidDataException());
        AwaitOnDispatcher(fourth.Task);
        Dispatcher.UIThread.RunJobs();
        Assert.All(model.Rows.Take(4), row =>
        {
            Assert.Null(row.Image);
            Assert.NotNull(row.ImageError);
        });
        Assert.Equal(model.Rows.Take(4).Select(r => r.Entry.Item.Details!.PreviewUrl), calls);
        Assert.All(model.Rows.Skip(4), row => Assert.Null(row.ImageError));
        model.Dispose();
        Assert.All(tokens, token => Assert.True(token.IsCancellationRequested));
        Assert.Null(model.Rows[5].Image);
        Assert.Equal(4, calls.Count);

        var late = new TaskCompletionSource<Avalonia.Media.Imaging.Bitmap>();
        using var cancelled = new Models.WorkshopDependencyViewModel(PreviewItems(), root, null, null, false,
            (_, _) => late.Task);
        Assert.Null(cancelled.Rows[0].Image);
        cancelled.Dispose();
        late.SetResult(new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96)));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(cancelled.Rows[0].Image);
        Assert.Null(cancelled.Rows[0].ImageError);
        AwaitOnDispatcher(root.DisposeAsync().AsTask());
    }

    [Fact]
    public void SettingsSwitchesAreNamedAndWorkshopHelpIsAccessible()
    {
        var document = XDocument.Load(GuiFile("Views", "AppSettingsWindow.axaml"));
        var switches = document.Descendants().Where(e => e.Name.LocalName == "ToggleSwitch").ToList();
        Assert.All(switches, toggle => Assert.False(string.IsNullOrWhiteSpace((string?)toggle.Attribute("AutomationProperties.Name"))));
        foreach (string key in new[] { "AutoDetectWorkshopItemLinkInClipboard", "WorkshopItemAutoUpdate" })
        {
            var toggle = switches.Single(e => (string?)e.Attribute("AutomationProperties.Name") == $"{{x:Static r:Texts.{key}}}");
            var label = toggle.Parent!.Descendants().Single(e => e.Name.LocalName == "SettingsHelpLabel");
            Assert.Equal($"{{x:Static r:Texts.{key}Help}}", (string?)label.Attribute("HelpText"));
            Assert.Equal(label.Attribute("HelpText")!.Value, (string?)toggle.Attribute("AutomationProperties.HelpText"));
        }
    }

    [Fact]
    public void LocalizedNoticesEnableStatesAndSearchRecoveryOnSta() => RunOnSta(nameof(ExerciseGui));

    [Fact]
    public void UpdateNowRemainsAvailableWhileAnotherIgnoredUpdateIsPending() =>
        RunOnSta(nameof(CheckIgnoredUpdates));

    private static void RunOnSta(string method)
    {
        var type = typeof(AuditGuiUxTests);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            // Avalonia allows one AppBuilder per load context. Keep the compiled resources,
            // dispatcher, culture and default explanation registry local to this STA.
            var context = new IsolatedAvaloniaLoadContext("AuditGuiUx", type.Assembly.Location);
            try
            {
                context.LoadFromAssemblyPath(type.Assembly.Location).GetType(type.FullName!)!
                    .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex is TargetInvocationException { InnerException: { } inner } ? inner : ex);
            }
            finally { context.Unload(); }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), $"{method} timed out.");
        failure?.Throw();
    }

    private static void CheckIgnoredUpdates()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        using var temp = new TempDirectory();
        using var http = new HttpClient(new StubHttpMessageHandler());
        var root = new AddonRoot
        {
            DirectoryPath = temp.Path,
            HttpClient = http,
            DownloadService = new FakeDownloadService(),
            // Checks need the STA to apply their results. Hold the dispatcher
            // until both clicks have been handled to keep the first one pending.
            TaskScheduler = TaskScheduler.FromCurrentSynchronizationContext()
        };
        try
        {
            using var block = root.BlockAutoCheck();
            var first = AddIgnored(1);
            var second = AddIgnored(2);
            var model = new Models.IgnoredWorkshopUpdatesViewModel(root);
            using var activation = model.Activator.Activate();
            var update = (System.Windows.Input.ICommand)model.UpdateNowSelectedCommand;
            model.SelectedRows.Add(model.Rows.Single(row => row.Addon == first));
            Assert.True(update.CanExecute(null));
            update.Execute(null);
            Assert.Null(first.IgnoredUpdateTimeUpdated);
            Assert.Empty(model.SelectedRows);
            var remaining = Assert.Single(model.Rows);
            Assert.Same(second, remaining.Addon);

            model.SelectedRows.Add(remaining);
            Assert.True(update.CanExecute(null));
            update.Execute(null);
            Assert.True(first.DownloadCheckTask is { IsCompleted: false });
            Assert.True(second.DownloadCheckTask is { IsCompleted: false });
            Assert.Null(second.IgnoredUpdateTimeUpdated);
            Assert.Empty(model.Rows);
            Assert.Empty(model.SelectedRows);
        }
        finally
        {
            var disposal = root.DisposeAsync().AsTask();
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return disposal.IsCompleted;
            }, TimeSpan.FromSeconds(5)));
            disposal.GetAwaiter().GetResult();
        }

        WorkshopVpkAddon AddIgnored(ulong id)
        {
            var addon = AddonNode.Create<WorkshopVpkAddon>(root);
            addon.Name = $"Mod {id}";
            addon.PublishedFileId = id;
            addon.IgnoredUpdateTimeUpdated = 100;
            return addon;
        }
    }

    private static void SetupGui()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        var gui = typeof(GuiViews.ResultNoticeCard).Assembly;
        var app = Application.Current!;
        app.Styles.Add(new Semi.Avalonia.SemiTheme());
        app.Styles.Add(new Ursa.Themes.Semi.UrsaSemiTheme());
        var load = gui.GetType("CompiledAvaloniaXaml.!XamlLoader")!.GetMethod("TryLoad", [typeof(string)])!;
        app.Resources.MergedDictionaries.Add((IResourceDictionary)load.Invoke(null,
            ["avares://FireAxe/Assets/CommonResources.axaml"])!);
        Texts.Culture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hans");
        gui.GetType("FireAxe.Program")!.GetMethod("RegisterObjectExplanations",
            BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
    }

    private static void ExerciseGui()
    {
        SetupGui();
        var root = new AddonRoot { TaskScheduler = TaskScheduler.Default };
        var host = new Window { Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Width = 640, Height = 480 };
        try
        {
            using var block = root.BlockAutoCheck();
            var group = AddonNode.Create<AddonGroup>(root);
            var child = AddonNode.Create<AddonGroup>(root, group);
            CheckExplanations(child);
            CheckEnableState(host, group, child);
            CheckLiveSettings(host);
            const string link = "https://steamcommunity.com/sharedfiles/filedetails/?id=123456789";
            foreach (bool? create in new bool?[] { null, false, true })
            {
                var confirmation = GuiViews.CommonMessageBoxes.ConfirmAutoDetectWorkshopLink(host, link);
                var dialog = Assert.IsType<Ursa.Controls.CustomDialogWindow>(Assert.Single(host.OwnedWindows));
                dialog.Opacity = 0;
                Dispatcher.UIThread.RunJobs();
                var content = Assert.IsType<GuiViews.FireAxeDialogContent>(dialog.Content);
                Assert.Equal(Texts.WorkshopLinkDetected, dialog.Title);
                Assert.Equal(link, content.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Single(b => b.Name == "linkText").Text);
                if (create == null) dialog.Close();
                else Click(Assert.Single(content.GetVisualDescendants().OfType<Button>(), b => create.Value ? b.IsDefault : b.IsCancel));
                AwaitOnDispatcher(confirmation);
                Assert.Equal(create == true, confirmation.GetAwaiter().GetResult());
            }
            CheckUnifiedDialogs(host);
            var reply = GuiViews.CommonMessageBoxes.GetWorkshopUpdatePromptReply(host,
                Enumerable.Range(1, 12).Select(i => $"Mod {i}").ToArray());
            var prompt = Assert.IsType<GuiViews.WorkshopUpdatePromptWindow>(Assert.Single(host.OwnedWindows));
            prompt.Opacity = 0;
            Dispatcher.UIThread.RunJobs();
            var later = prompt.FindControl<Button>("later")!;
            Assert.True(later.IsDefault && later.IsCancel && later.IsFocused);
            Assert.Equal(10, prompt.FindControl<ItemsControl>("names")!.ItemCount);
            Assert.Equal("12", prompt.FindControl<TextBlock>("count")!.Text);
            Assert.Single(prompt.GetVisualDescendants().OfType<GuiViews.ToolWindowHeader>());
            prompt.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Models.WorkshopUpdatePromptReply.Later, reply.GetAwaiter().GetResult());
            CheckErrorDialog(host);
            CheckVersionAndAbout(host);
            CheckDeletionPrompts(host, root, group, child);
            CheckSearch(root);
        }
        finally
        {
            host.Close();
            root.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void UpdateSettingsRoundTripAndManualFailureDetailsOnSta() => RunOnSta(nameof(CheckUpdateSettings));

    [Fact]
    public void StartupAnnouncementsRespectDismissalsAndSeverityOnSta() => RunOnSta(nameof(CheckAnnouncements));

    [Fact]
    public void HelpMenuReplaysDismissedAnnouncementsAndRetriesFailuresOnSta() => RunOnSta(nameof(CheckManualAnnouncements));

    [Fact]
    public void OlderStartupAnnouncementsCannotReplaceManualResultsOnSta() => RunOnSta(nameof(CheckAnnouncementRace));

    [Fact]
    public void UpdateWindowRequiresConsentAndCleansUpStagingOnSta() => RunOnSta(nameof(CheckAppUpdate));

    private static AppSettings LoadSettings(string path) => (AppSettings)Activator.CreateInstance(typeof(AppSettings),
        BindingFlags.NonPublic | BindingFlags.Instance, null, [path, null], null)!;

    private static void WithMainWindow(AppSettings settings, HttpMessageHandler handler,
        Action<GuiViews.MainWindow, Models.MainWindowViewModel> check)
        => WithDeployment(settings, handler, null, (window, main, _) => check(window, main));

    private static void WithDeployment(AppSettings settings, HttpMessageHandler handler, Models.AutoPushDeployment? deployment,
        Action<GuiViews.MainWindow, Models.MainWindowViewModel, Gui::FireAxe.AppWindowManager> check)
    {
        using var http = new HttpClient(handler);
        var routes = new UpdateRoutes(http);
        using var saves = new Gui::FireAxe.SaveManager();
        using var downloads = new Models.DownloadItemListViewModel();
        var manager = new Gui::FireAxe.AppWindowManager(settings, downloads, routes);
        using var main = new Models.MainWindowViewModel(saves, settings, manager, new FakeDownloadService(), routes, downloads, deployment);
        var window = manager.CreateMainWindow(main);
        try
        {
            ShowHidden(window);
            check(window, main, manager);
        }
        finally { window.Close(); }
    }

    private static void ShowHidden(Window window)
    {
        window.Opacity = 0;
        window.ShowActivated = window.ShowInTaskbar = false;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        new ButtonAutomationPeer(button).Invoke();
        Dispatcher.UIThread.RunJobs();
    }

    private static void CheckUpdateSettings()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        Assert.True(settings.IsAutoCheckAppUpdateEnabled);
        Assert.Equal(GitHubMirrorMode.Official, settings.GitHubMirrorMode);
        Assert.Empty(settings.CustomGitHubMirrorPrefix);
        Assert.Empty(settings.DismissedAnnouncementIds);
        settings.IsAutoCheckAppUpdateEnabled = false;
        var handler = new StubHttpMessageHandler().Map("api.github.com", System.Net.HttpStatusCode.BadGateway, "")
            .MapThrow("gist.githubusercontent.com");
        WithMainWindow(settings, handler, (window, main) =>
        {
            Assert.Equal(0, handler.Hits("api.github.com"));
            Assert.Equal(0, handler.Hits("gist.githubusercontent.com"));
            var editor = new GuiViews.AppSettingsWindow { DataContext = new Models.AppSettingsViewModel(settings, main) };
            try
            {
                ShowHidden(editor);
                var auto = editor.FindControl<ToggleSwitch>("autoCheckAppUpdate")!;
                Assert.False(auto.IsChecked);
                auto.IsChecked = true;
                Assert.True(settings.IsAutoCheckAppUpdateEnabled);
                auto.IsChecked = false;
                var mode = editor.FindControl<ComboBox>("mirrorMode")!;
                var row = editor.FindControl<Control>("mirrorPrefixRow")!;
                var prefix = editor.FindControl<TextBox>("mirrorPrefix")!;
                var error = editor.FindControl<TextBlock>("mirrorError")!;
                Assert.Equal(4, mode.ItemCount);
                Assert.False(row.IsVisible);
                mode.SelectedItem = GitHubMirrorMode.Custom;
                Dispatcher.UIThread.RunJobs();
                editor.UpdateLayout();
                Assert.True(row.IsVisible && prefix.IsEffectivelyVisible);
                foreach (string input in new[] { "http://example.org", "https://127.0.0.1", "https://u@example.org/",
                    "https://intranet/", "https://8.8.8.8/",
                    "https://example.org/?x", "https://example.org/#x" })
                {
                    prefix.Text = input;
                    Assert.True(error.IsEffectivelyVisible);
                    Assert.Empty(settings.CustomGitHubMirrorPrefix);
                }
                prefix.Text = "https://mirror.example.org/files";
                Assert.False(error.IsEffectivelyVisible);
                mode.SelectedItem = GitHubMirrorMode.GhFastTop;
                Assert.False(row.IsVisible);
                mode.SelectedItem = GitHubMirrorMode.Custom;
                settings.Save();
                using var saved = LoadSettings(temp.Path);
                Assert.False(saved.IsAutoCheckAppUpdateEnabled);
                Assert.Equal(GitHubMirrorMode.Custom, saved.GitHubMirrorMode);
                Assert.Equal("https://mirror.example.org/files/", saved.CustomGitHubMirrorPrefix);
            }
            finally { editor.Close(); }

            main.CheckUpdate(false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, handler.Hits("api.github.com"));
            var card = Assert.Single(window.GetVisualDescendants().OfType<GuiViews.ResultNoticeCard>());
            Assert.True(card.FindControl<Button>("retry")!.IsEffectivelyVisible);
            Click(card.FindControl<Button>("details")!);
            var dialog = Assert.Single(window.OwnedWindows);
            dialog.Opacity = 0;
            dialog.UpdateLayout();
            Assert.Equal(Texts.FailedToGetLatestVersion, dialog.Title);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                b => b.Text == string.Format(Texts.UpdateCheckHttpError, 502));
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Contains(buttons, b => b.Content as string == Texts.OpenReleasesPage);
            Click(Assert.Single(buttons, b => b.IsDefault && b.Content as string == Texts.Close));
            Assert.Empty(window.OwnedWindows);
            Assert.True(card.FindControl<Button>("retry")!.IsEffectivelyVisible);
        });
    }

    private static void CheckAnnouncements()
    {
        SetupGui();
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Join(temp.Path, AppSettings.SettingsFileName),
            """{"DismissedAnnouncementIds":["old","old"," ",null]}""");
        using var settings = LoadSettings(temp.Path);
        Assert.Equal("old", Assert.Single(settings.DismissedAnnouncementIds));
        GuiViews.Motion.Register(() => false, () => false);
        var handler = new StubHttpMessageHandler().MapThrow("api.github.com")
            .Map("gist.githubusercontent.com", System.Net.HttpStatusCode.OK, """
            {"schemaVersion":1,"announcements":[
              {"id":"old","enabled":true,"titleZh":"隐藏"},
              {"id":"first","enabled":true,"titleZh":"标题","titleEn":"Title","bodyZh":"正文","linkUrl":"https://github.com/"},
              {"id":"second","enabled":true,"severity":"warning","bodyEn":"Warning"}
            ]}
            """);
        WithMainWindow(settings, handler, (window, main) =>
        {
            Assert.Equal(1, handler.Hits("api.github.com"));
            Assert.Equal(1, handler.Hits("gist.githubusercontent.com"));
            Assert.Empty(window.GetVisualDescendants().OfType<GuiViews.ResultNoticeCard>());
            var banner = window.FindControl<Border>("announcementBanner")!;
            var icon = Assert.Single(banner.GetVisualDescendants().OfType<PathIcon>());
            var link = window.FindControl<Button>("announcementLink")!;
            var dismiss = window.FindControl<Button>("dismissAnnouncement")!;
            Assert.True(banner.IsEffectivelyVisible && link.IsEffectivelyVisible);
            Assert.False(GuiViews.Motion.GetFadeOnShow(banner));
            Assert.Equal("https://github.com/", ToolTip.GetTip(link));
            GuiViews.Motion.Register(() => true, () => true);
            window.UpdateLayout();
            Assert.Equal("first", main.CurrentAnnouncement?.Id);
            Assert.Contains(banner.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == "标题");
            Assert.Contains(banner.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == "正文");
            Assert.Same(window.FindResource(window.ActualThemeVariant, "color_accent_subtle"), banner.Background);
            Assert.Same(window.FindResource(window.ActualThemeVariant, "color_accent"), icon.Foreground);
            Click(dismiss);
            Assert.Equal("second", main.CurrentAnnouncement?.Id);
            Assert.False(link.IsEffectivelyVisible);
            Assert.Same(window.FindResource(window.ActualThemeVariant, "color_warning_subtle"), banner.Background);
            Assert.Same(window.FindResource(window.ActualThemeVariant, "color_warning"), icon.Foreground);
            Click(dismiss);
            Assert.Equal("second", window.DisplayedAnnouncement?.Id);
            GuiViews.Motion.Register(() => false, () => false);
            GuiViews.Motion.NotifySettingChanged(false);
            Assert.Null(window.DisplayedAnnouncement);
            Assert.False(banner.IsEffectivelyVisible);
            using var saved = LoadSettings(temp.Path);
            Assert.True(saved.DismissedAnnouncementIds.SetEquals(["old", "first", "second"]));
        });
    }

    private sealed class AnnouncementHandler : HttpMessageHandler
    {
        public Queue<Task<HttpResponseMessage>> Responses { get; } = new();
        public CancellationToken LastToken { get; private set; }

        public void Respond(string body, HttpStatusCode status = HttpStatusCode.OK)
            => Responses.Enqueue(Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) }));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(AppAnnouncementService.DefaultAnnouncementsUrl, request.RequestUri!.AbsoluteUri);
            LastToken = cancellationToken;
            return Responses.Dequeue().WaitAsync(cancellationToken);
        }
    }

    private const string ReplayFeed = """
        {"schemaVersion":1,"announcements":[
          {"id":"old","enabled":true,"titleZh":"曾经忽略"},
          {"id":"next","enabled":true,"titleZh":"下一条"}
        ]}
        """;

    private static void WaitForFrame(Func<bool> completed)
    {
        var frame = new DispatcherFrame();
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (completed() || timeout.Elapsed > TimeSpan.FromSeconds(3)) frame.Continue = false;
        };
        timer.Start();
        try { Dispatcher.UIThread.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.True(completed());
    }

    private static void CheckManualAnnouncements()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        settings.IsAutoCheckAppUpdateEnabled = false;
        settings.DismissAnnouncement("old");
        var handler = new AnnouncementHandler();
        handler.Respond(ReplayFeed);
        handler.Respond(ReplayFeed);
        handler.Respond("""{"schemaVersion":1,"announcements":[]}""");
        handler.Respond("", HttpStatusCode.InternalServerError);
        handler.Respond(ReplayFeed);
        WithMainWindow(settings, handler, (window, main) =>
        {
            var help = window.FindControl<Button>("helpMenuButton")!;
            var menu = Assert.IsType<Flyout>(help.Flyout);
            menu.ShowAt(help);
            Dispatcher.UIThread.RunJobs();
            var panel = window.FindControl<GuiViews.HeaderMenuPanel>("helpMenuPanel")!;
            var entries = panel.Items.OfType<Button>().ToList();
            var item = Assert.Single(entries, i => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(i).OfType<TextBlock>().Any(t => t.Text == Texts.CheckForAnnouncements));
            Assert.Contains(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(entries[entries.IndexOf(item) - 1]).OfType<TextBlock>(), t => t.Text == Texts.CancelUpdateCheck);
            Assert.Same(main.CheckAnnouncementsCommand, item.Command);
            var icon = Assert.Single(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(item).OfType<PathIcon>());
            Assert.Same(window.FindResource("icon_announcement"), icon.Data);
            Assert.True(icon.Data!.Bounds.Width > 0 && icon.Data.Bounds.Height > 0);
            int requests = 0;
            main.ManualAnnouncementsRequested += () => requests++;
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(menu.IsOpen);
            Assert.Equal("old", main.CurrentAnnouncement?.Id);
            Assert.Equal("old", Assert.Single(settings.DismissedAnnouncementIds));
            var host = window.FindControl<Border>("announcementHost")!;
            var banner = window.FindControl<Border>("announcementBanner")!;
            Assert.True(banner.IsEffectivelyVisible);
            Assert.True(double.IsFinite(host.MaxHeight));
            WaitForFrame(() => double.IsPositiveInfinity(host.MaxHeight));
            Assert.Equal(1, banner.Opacity);
            window.UpdateLayout();
            Assert.True(host.Bounds.Height > 0);
            main.CheckAnnouncements();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(double.PositiveInfinity, host.MaxHeight);
            Assert.Equal(1, banner.Opacity);
            var dismiss = window.FindControl<Button>("dismissAnnouncement")!;
            Click(dismiss);
            Assert.Equal("next", main.CurrentAnnouncement?.Id);
            Assert.Equal("old", Assert.Single(settings.DismissedAnnouncementIds));
            Click(dismiss);
            Assert.Null(main.CurrentAnnouncement);
            Assert.Equal("next", window.DisplayedAnnouncement?.Id);
            WaitForFrame(() => !host.IsVisible);
            Assert.Null(window.DisplayedAnnouncement);
            Assert.Equal(double.PositiveInfinity, host.MaxHeight);
            Assert.Equal(1, banner.Opacity);
            GuiViews.Motion.Register(() => false, () => false);

            IEnumerable<GuiViews.ResultNoticeCard> Notices(string text) =>
                window.GetVisualDescendants().OfType<GuiViews.ResultNoticeCard>()
                    .Where(card => AutomationProperties.GetName(card) == text);
            main.CheckAnnouncements();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(Notices(Texts.NoActiveAnnouncements));
            main.CheckAnnouncements();
            Dispatcher.UIThread.RunJobs();
            var failure = Assert.Single(Notices(Texts.FailedToGetAnnouncements));
            Click(failure.FindControl<Button>("retry")!);
            Assert.Empty(Notices(Texts.FailedToGetAnnouncements));
            Assert.Equal("old", main.CurrentAnnouncement?.Id);
            Assert.True(host.IsVisible);
            Assert.Equal(double.PositiveInfinity, host.MaxHeight);
            Assert.Equal(5, requests);
            Assert.Empty(handler.Responses);
            Assert.False(main.IsCheckingAnnouncements);
            using var saved = LoadSettings(temp.Path);
            Assert.True(saved.DismissedAnnouncementIds.SetEquals(["old", "next"]));
        });
    }

    private static void CheckAnnouncementRace()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        settings.IsAutoCheckAppUpdateEnabled = false;
        var handler = new AnnouncementHandler();
        var startup = new TaskCompletionSource<HttpResponseMessage>();
        var manual = new TaskCompletionSource<HttpResponseMessage>();
        handler.Responses.Enqueue(startup.Task);
        handler.Responses.Enqueue(manual.Task);
        handler.Responses.Enqueue(new TaskCompletionSource<HttpResponseMessage>().Task);
        WithMainWindow(settings, handler, (window, main) =>
        {
            // Keep a handle to the silent request so we can wait for its UI continuation.
            var silent = (Task)typeof(Models.MainWindowViewModel)
                .GetMethod("FetchAnnouncementsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(main, [false])!;
            Assert.False(main.IsCheckingAnnouncements);
            main.CheckAnnouncements();
            Dispatcher.UIThread.RunJobs();
            Assert.True(main.IsCheckingAnnouncements);
            Assert.False(((System.Windows.Input.ICommand)main.CheckAnnouncementsCommand).CanExecute(null));
            main.CheckAnnouncements();
            Assert.Single(handler.Responses);
            manual.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReplayFeed) });
            WaitUntil(() => !main.IsCheckingAnnouncements);
            Assert.Equal("old", main.CurrentAnnouncement?.Id);
            startup.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"schemaVersion":1,"announcements":[{"id":"stale","enabled":true,"titleEn":"Old"}]}""")
            });
            WaitUntil(() => silent.IsCompleted);
            Assert.True(silent.IsCompletedSuccessfully);
            main.DismissCurrentAnnouncement();
            Assert.Equal("next", main.CurrentAnnouncement?.Id);
            main.DismissCurrentAnnouncement();
            Assert.Null(main.CurrentAnnouncement);
            main.CheckAnnouncements();
            Assert.True(main.IsCheckingAnnouncements);
            main.Dispose();
            WaitUntil(() => !main.IsCheckingAnnouncements);
            Assert.True(handler.LastToken.IsCancellationRequested);
            Assert.Empty(window.GetVisualDescendants().OfType<GuiViews.ResultNoticeCard>());
        });

        static void WaitUntil(Func<bool> done) => Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return done();
        }, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void PreviewFallbackScalesByLongestEdge() => RunOnSta(nameof(CheckPreviewFallback));

    private static void CheckPreviewFallback()
    {
        SetupGui();
        var decode = typeof(Models.AppUpdateViewModel).Assembly.GetType("FireAxe.ViewModels.PreviewLoader")!
            .GetMethod("DecodeFallback", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var (width, height) in new[] { (32, 2048), (2048, 32) })
        {
            using var source = new SkiaSharp.SKBitmap(width, height);
            using var data = source.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var input = new MemoryStream(data.ToArray());
            using var bitmap = (Avalonia.Media.Imaging.Bitmap)decode.Invoke(null, [input, 128])!;
            Assert.Equal(new PixelSize(width / 16, height / 16), bitmap.PixelSize);
        }
    }

    private static void CheckAppUpdate()
    {
        SetupGui();
        using var temp = new TempDirectory();
        var update = new AppUpdateCheckResult(AppUpdateCheckStatus.UpdateAvailable, "v0.8.7", new(0, 8, 7),
            ReleaseBody: "## 本版亮点\n- **修复内容** `正文`\n## Highlights\n- **Fixes** `Body`", PackageDownloadUrl: "https://github.com/package.zip");
        var calls = new List<bool>();
        int leaveRequests = 0;
        var pending = new TaskCompletionSource<AppSelfUpdatePrepareResult>();
        CancellationToken token = default;
        Task<AppSelfUpdatePrepareResult> Prepare(bool confirmed, IProgress<AppSelfUpdateProgress> progress, CancellationToken ct)
        {
            calls.Add(confirmed);
            token = ct;
            if (!confirmed) return Task.FromResult(new AppSelfUpdatePrepareResult(PrepareStatus.RequiresMirrorIntegrityConfirmation));
            progress.Report(new(512, 1024, 256));
            return pending.Task;
        }
        Task CancelLeaving(Action launch)
        {
            leaveRequests++;
            return Task.CompletedTask;
        }
        Models.AppUpdateViewModel Create(AppUpdateCheckResult result, AppSelfUpdateBlockReason reason = AppSelfUpdateBlockReason.None)
            => (Models.AppUpdateViewModel)Activator.CreateInstance(typeof(Models.AppUpdateViewModel),
                BindingFlags.NonPublic | BindingFlags.Instance, null,
                [result, reason, "https://ghfast.top/", (Func<bool, IProgress<AppSelfUpdateProgress>, CancellationToken,
                    Task<AppSelfUpdatePrepareResult>>)Prepare, (Func<Action, Task>)CancelLeaving], null)!;

        foreach (string culture in new[] { "zh-Hans", "en" })
        {
            Texts.Culture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            const string release = "https://github.com/HadwinOFE/Fireaxe-Next/releases/tag/v0.8.7";
            using var limited = Create(update with
            {
                ReleaseBody = null, ReleaseHtmlUrl = release, IsNotesUnavailableDueToRateLimit = true
            });
            Assert.Equal(release, limited.ReleaseUrl);
            Assert.Equal(Texts.UpdateNotesUnavailableRateLimited, limited.ReleaseNotes);
            using var empty = Create(update with { ReleaseBody = null });
            Assert.Equal(Gui::FireAxe.AppGlobal.GithubReleasesUrl, empty.ReleaseUrl);
            Assert.Equal(Texts.UpdateNotesEmpty, empty.ReleaseNotes);
            foreach (var reason in Enum.GetValues<AppSelfUpdateBlockReason>())
            {
                using var model = Create(reason == AppSelfUpdateBlockReason.None ? update with { PackageDownloadUrl = null } : update, reason);
                var view = new GuiViews.AppUpdateWindow { DataContext = model };
                try
                {
                    ShowHidden(view);
                    var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text).ToArray();
                    Assert.Contains($"{(Gui::FireAxe.AppGlobal.CurrentAppVersion)} → v0.8.7", texts);
                    Assert.True(Assert.Single(model.ReleaseNoteEntries).IsBullet);
                    Assert.Contains(culture == "en" ? "Body" : "正文", texts);
                    Assert.DoesNotContain(texts, text => text?.Contains("**") == true || text?.Contains('`') == true);
                    Assert.Contains(culture == "en" ? "Fixes" : "修复内容", texts);
                    Assert.False(string.IsNullOrWhiteSpace(model.Error));
                    Assert.Contains(model.Error, texts);
                    Assert.False(view.FindControl<Button>("downloadUpdate")!.IsEffectivelyEnabled);
                    Assert.Contains(view.GetVisualDescendants().OfType<Button>(), b => b.Content as string == Texts.GoToReleasePage
                        && b.Classes.Contains("Primary"));
                    var later = view.FindControl<Button>("later")!;
                    Assert.True(later.IsDefault && later.IsCancel);
                }
                finally { view.Close(); }
            }
        }
        using var untrusted = Create(update with { IsMetadataFromOfficialSource = false });
        Assert.True(untrusted.CanIgnore);
        int notifications = 0;
        untrusted.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(untrusted.CanIgnore)) notifications++; };
        foreach (string property in new[] { "IsDownloading", "IsReady", "IsInstalling" })
        {
            var state = untrusted.GetType().GetProperty(property)!;
            state.SetValue(untrusted, true);
            Assert.False(untrusted.CanIgnore);
            state.SetValue(untrusted, false);
            Assert.True(untrusted.CanIgnore);
        }
        Assert.Equal(6, notifications);
        Assert.True(untrusted.RequiresConfirmation);
        Assert.True(untrusted.DownloadAsync().IsCompletedSuccessfully);
        Assert.Empty(calls);
        var cancelled = untrusted.DownloadAsync(confirmMirror: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(50, untrusted.ProgressPercent);
        Assert.Contains("/s", untrusted.ProgressText);
        untrusted.CancelDownload();
        Assert.True(token.IsCancellationRequested);
        string late = Directory.CreateDirectory(Path.Join(temp.Path, "late")).FullName;
        pending.SetResult(new(PrepareStatus.Ready, late));
        Dispatcher.UIThread.RunJobs();
        Assert.True(cancelled.IsCompletedSuccessfully && untrusted.RequiresConfirmation);
        Assert.False(Directory.Exists(late));

        pending = new();
        // Utils blocks non-HTTP URLs so the real click handler can run without launching a browser.
        using var ready = Create(update with { ReleaseHtmlUrl = "about:blank" });
        var window = new GuiViews.AppUpdateWindow { DataContext = ready };
        ShowHidden(window);
        Click(window.FindControl<Button>("downloadUpdate")!);
        Assert.True(ready.RequiresConfirmation);
        Assert.False(window.FindControl<Button>("downloadUpdate")!.IsVisible);
        Assert.Equal([true, false], calls);
        Click(window.FindControl<Button>("confirmMirror")!);
        Assert.Equal([true, false, true], calls);
        Assert.True(ready.IsDownloading);
        Click(Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == Texts.GoToReleasePage));
        Assert.True(window.IsVisible && ready.IsDownloading);
        Assert.False(token.IsCancellationRequested);
        string staging = Directory.CreateDirectory(Path.Join(temp.Path, "staging")).FullName;
        File.WriteAllText(Path.Join(staging, "dummy"), "pending");
        pending.SetResult(new(PrepareStatus.Ready, staging));
        Dispatcher.UIThread.RunJobs();
        Assert.True(ready.IsReady);
        ShowUpdateNotice(ready);
        Click(Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == Texts.RestartAndUpdate));
        Assert.Equal(1, leaveRequests);
        Assert.True(ready.IsReady && window.IsVisible && Directory.Exists(staging));
        Click(window.FindControl<Button>("later")!);
        Assert.True(Directory.Exists(staging));
        ready.Dispose();
        Assert.False(Directory.Exists(staging));

        var owner = new GuiViews.MainWindow();
        try
        {
            ShowHidden(owner);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            object? Invoke(string method, params object[] args) =>
                typeof(GuiViews.MainWindow).GetMethod(method, flags)!.Invoke(owner, args);
            var layer = owner.FindControl<Canvas>("noticeLayer")!;
            foreach (var outcome in new[] { PrepareStatus.Cancelled, PrepareStatus.DownloadFailed, PrepareStatus.Ready })
            {
                pending = new();
                var background = Create(update with { IsMetadataFromOfficialSource = false });
                Invoke("TrackUpdate", background);
                var dialogTask = (Task)Invoke("ShowActiveUpdateAsync")!;
                var dialog = Assert.IsType<GuiViews.AppUpdateWindow>(Assert.Single(owner.OwnedWindows));
                dialog.Opacity = 0;
                var downloading = background.DownloadAsync(confirmMirror: true);
                Dispatcher.UIThread.RunJobs();
                dialog.Close();
                AwaitOnDispatcher(dialogTask);
                var card = Assert.IsType<GuiViews.ResultNoticeCard>(Assert.Single(layer.Children));
                Assert.Contains("50%", card.FindControl<TextBlock>("message")!.Text);
                Assert.False(card.FindControl<Button>("dismiss")!.IsVisible);
                string path = Path.Join(temp.Path, "background");
                if (outcome == PrepareStatus.Cancelled)
                {
                    Click(card.FindControl<Button>("details")!);
                    var reopened = Assert.IsType<GuiViews.AppUpdateWindow>(Assert.Single(owner.OwnedWindows));
                    reopened.Opacity = 0;
                    Assert.Same(background, reopened.DataContext);
                    background.CancelDownload();
                    Assert.Empty(layer.Children);
                    pending.SetResult(new(outcome));
                    AwaitOnDispatcher(downloading);
                    reopened.Close();
                    Dispatcher.UIThread.RunJobs();
                }
                else if (outcome == PrepareStatus.DownloadFailed)
                {
                    pending.SetResult(new(outcome));
                    AwaitOnDispatcher(downloading);
                    var warning = Assert.IsType<GuiViews.ResultNoticeCard>(Assert.Single(layer.Children));
                    Assert.True(warning.FindControl<Button>("dismiss")!.IsVisible);
                    Assert.Equal(Texts.UpdateDownloadFailed, warning.FindControl<TextBlock>("message")!.Text);
                    Click(warning.FindControl<Button>("details")!);
                    var reopened = Assert.Single(owner.OwnedWindows);
                    Assert.Same(background, reopened.DataContext);
                    reopened.Close();
                    Dispatcher.UIThread.RunJobs();
                }
                else
                {
                    Directory.CreateDirectory(path);
                    pending.SetResult(new(outcome, path));
                    AwaitOnDispatcher(downloading);
                    Assert.Same(card, Assert.Single(layer.Children));
                    Assert.True(card.FindControl<Button>("install")!.IsVisible);
                    AwaitOnDispatcher((Task)Invoke("StopUpdateAsync")!);
                    Assert.False(Directory.Exists(path));
                }
            }
        }
        finally { owner.Close(); }

        foreach (var (status, error) in new[]
        {
            (PrepareStatus.IntegrityCheckFailed, Texts.UpdateIntegrityFailed),
            (PrepareStatus.InvalidPackage, Texts.UpdateInvalidPackage),
            (PrepareStatus.DownloadFailed, Texts.UpdateDownloadFailed)
        })
        {
            pending = new();
            pending.SetResult(new(status));
            using var failed = Create(update with { IsMetadataFromOfficialSource = false, ReleaseBody = null });
            Assert.Equal(Texts.UpdateNotesEmpty, failed.ReleaseNotes);
            Assert.True(failed.DownloadAsync(confirmMirror: true).IsCompletedSuccessfully);
            Assert.Equal(error, failed.Error);
            Assert.False(failed.IsReady);
            Assert.True(failed.RequiresConfirmation);
        }
    }

    private static void ShowUpdateNotice(Models.AppUpdateViewModel model)
    {
        var layer = new Canvas();
        var owner = new Window { Content = layer };
        ShowHidden(owner);
        try
        {
            var type = typeof(GuiViews.ResultNoticeCard).Assembly.GetType("FireAxe.Views.ResultNoticeHost")!;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var host = Activator.CreateInstance(type, flags, null, [owner, layer], null);
            type.GetMethod("ShowDownload", flags)!.Invoke(host, [model, (Action)(() => { })]);
            var card = Assert.IsType<GuiViews.ResultNoticeCard>(Assert.Single(layer.Children));
            Assert.False(card.FindControl<Button>("dismiss")!.IsVisible);
            Assert.True(card.FindControl<Button>("install")!.IsVisible);
            type.GetMethod("Dismiss", flags)!.Invoke(host, [type.GetField("_update", flags)!.GetValue(host)]);
            type.GetMethod("OnFrame", flags)!.Invoke(host, [TimeSpan.Zero]);
            type.GetMethod("OnFrame", flags)!.Invoke(host, [TimeSpan.FromMinutes(10)]);
            Assert.Same(card, Assert.Single(layer.Children));
            type.GetMethod("ClearDownload", flags)!.Invoke(host, null);
            Assert.Empty(layer.Children);
        }
        finally { owner.Close(); }
    }

    private static void CheckExplanations(AddonNode node)
    {
        var manager = Gui::FireAxe.ObjectExplanationManager.Default;
        string Notice(Exception ex) => manager.Get(ex, Scene.Notice);
        const string raw = "English technical detail";
        var locked = new IOException(raw, unchecked((int)0x80070020));
        Assert.Equal(Texts.UnauthorizedAccessExceptionMessage, Notice(new UnauthorizedAccessException(raw)));
        Assert.Contains("拒绝", Notice(new UnauthorizedAccessException(raw)));
        Assert.Equal(Texts.FileInUseExceptionMessage, Notice(locked));
        Assert.Contains("占用", Notice(locked));
        Assert.Equal(Texts.SymlinkPrivilegeExceptionMessage, Notice(new IOException(raw, 1314)));
        Assert.Equal(Texts.NetworkRequestExceptionMessage, Notice(new HttpRequestException(raw)));
        Assert.Equal(Texts.FileNameExists, Notice(new FileNameExistsException("a.vpk")));
        string paused = Notice(new PushRecoveryException("journal.json", locked));
        Assert.Contains("推送恢复已暂停", paused);
        Assert.Contains("journal.json", paused);
        Assert.DoesNotContain(raw, paused);
        Assert.Equal(raw, Notice(new InvalidOperationException(raw)));

        var problem = new AddonDownloadFailedProblem(node)
        {
            Exception = new IOException(raw), FilePath = "test.vpk", Url = "https://example.invalid/test?private=1"
        };
        string explanation = manager.Get(problem);
        Assert.Contains("无法读写文件", explanation);
        Assert.Contains("test.vpk", explanation);
        Assert.DoesNotContain(raw, explanation);
        Assert.DoesNotContain("private", explanation);

        var archiveProblem = new AddonDownloadFailedProblem(node)
        {
            Exception = new WorkshopNonVpkArchiveException("ZIP", raw),
            FilePath = "test.vpk",
            Url = "https://example.invalid/test?private=1"
        };
        string archiveExplanation = manager.Get(archiveProblem);
        Assert.Contains("ZIP", archiveExplanation);
        Assert.Contains("example.invalid", archiveExplanation);
        Assert.DoesNotContain("test.vpk", archiveExplanation);
        Assert.DoesNotContain(raw, archiveExplanation);
        Assert.DoesNotContain("private", archiveExplanation);
    }

    private static void CheckEnableState(Window host, AddonGroup group, AddonNode child)
    {
        var model = new Models.AddonNodeSimpleViewModel(child);
        using var activation = model.Activator.Activate();
        var view = new GuiViews.AddonNodeEnableButton { ViewModel = model };
        var button = view.FindControl<Button>("button")!;
        host.Content = view;
        host.Show();
        group.IsEnabled = child.IsEnabled = true;
        Check(Texts.AddonEnabled);
        group.IsEnabled = false;
        Check(Texts.AddonEnabledSuppressed);
        child.IsEnabled = false;
        Check(Texts.AddonDisabled);
        host.Content = null;

        void Check(string expected)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected, AutomationProperties.GetName(button));
            Assert.Equal(expected, ToolTip.GetTip(button));
        }
    }

    [Fact]
    public void InactiveVisibleWindowAdvancesNoticesUnlessInteracting() => RunOnSta(nameof(CheckNoticeFrames));

    [Fact]
    public void WorkshopCreationReviewsBeforeAddingNodes() => RunOnSta(nameof(CheckWorkshopCreation));

    [Fact]
    public void WorkshopCollectionAndFinderUseLocalNamesOnImport() => RunOnSta(nameof(CheckWorkshopImportNames));

    private static void CheckWorkshopImportNames()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        settings.IsAutoCheckAppUpdateEnabled = false;
        settings.IsAutoDetectWorkshopItemLinkInClipboard = false;
        var handler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, """
                {"response":{"publishedfiledetails":[
                  {"publishedfileid":1,"result":1,"consumer_app_id":550,"file_type":2,"title":"Maps/Extras"},
                  {"publishedfileid":2,"result":1,"consumer_app_id":550,"title":"Part 1/5","file_url":"https://cdn.steamusercontent.com/a.vpk","time_updated":20,"file_size":50}
                ]}}
                """)
            .Map("GetCollectionDetails", HttpStatusCode.OK, """
                {"response":{"result":1,"collectiondetails":[{"result":1,"children":[{"filetype":0,"publishedfileid":"2"}]}]}}
                """);
        WithMainWindow(settings, handler, (_, main) =>
        {
            AwaitOnDispatcher(main.OpenDirectoryAsync(Directory.CreateDirectory(Path.Join(temp.Path, "mods")).FullName));
            var root = Assert.IsType<AddonRoot>(main.AddonRoot);
            using var block = root.BlockAutoCheck();
            using var collection = new Models.NewWorkshopCollectionViewModel(root, null, "1");
            AwaitOnDispatcher(collection.CreateAsync());
            Assert.Null(collection.Error);
            var group = Assert.IsType<AddonGroup>(Assert.Single(root.Nodes));
            var child = Assert.IsType<WorkshopVpkAddon>(Assert.Single(group.Children));
            AwaitOnDispatcher(child.CheckDownloadOnlyAsync());

            using var finder = new Models.WorkshopVpkFinderViewModel(main, root.ProxyGenerations!);
            var source = Directory.CreateDirectory(Path.Join(temp.Path, "workshop")).FullName;
            File.WriteAllText(Path.Join(source, "2.vpk"), "");
            Assert.Equal(1, finder.FindFromDirectory(source));
            var staged = Assert.Single(finder.StagedItems);
            WaitForFrame(() => staged.Title != null || staged.IsGetTitleFailed);
            Assert.Equal("Part 1/5", staged.Title);
            finder.Create();
            var found = Assert.Single(root.Nodes.OfType<WorkshopVpkAddon>());
            Assert.Multiple(
                () => Assert.Equal("Maps-Extras", group.Name),
                () => Assert.Equal("Part 1-5", child.Name),
                () => Assert.Equal("Part 1-5", found.Name));
        });
    }

    private sealed class WorkshopSettings : IAddonRootParentSettings
    {
        public bool IsAutoUpdateWorkshopItem => false;
        public bool IsAutoDownloadOnCheck => false;
        public string SteamApiKey => new('A', 32);
        public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings => VpkAddonConflictCheckSettings.Default;
    }

    private sealed class PendingLookup : HttpMessageHandler
    {
        public CancellationToken Token { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Token = token;
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        }
    }

    private static void CheckWorkshopCreation()
    {
        SetupGui();
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.FromCurrentSynchronizationContext(),
            DownloadService = new FakeDownloadService(), ParentSettings = new WorkshopSettings()
        };
        try
        {
            using var block = root.BlockAutoCheck();
            using var explorer = new Models.AddonNodeExplorerViewModel(root);
            using var invalid = new Models.NewWorkshopAddonViewModel(explorer) { ItemId = "bad" };
            Assert.True(invalid.CreateAsync().IsCompletedSuccessfully);
            Assert.Equal(Texts.InvalidPublishedFileIdMessage, invalid.Error);
            invalid.ItemId = "123";
            Assert.Null(invalid.Error);
            using var invalidCollection = new Models.NewWorkshopCollectionViewModel(root, null, "bad");
            AwaitOnDispatcher(invalidCollection.CreateAsync());
            Assert.Equal(Texts.InvalidCollectionIdMessage, invalidCollection.Error);
            invalidCollection.CollectionId = "123";
            Assert.Null(invalidCollection.Error);
            Assert.Empty(root.Nodes);

            foreach (var (type, response, expected) in new[]
            {
                (0, WorkshopCollectionFetchTests.Private, Texts.CollectionIsMod),
                (2, WorkshopCollectionFetchTests.Empty, Texts.CollectionEmpty),
                (2, WorkshopCollectionFetchTests.Private, Texts.CollectionPrivate),
                (2, "bad", Texts.CollectionInvalidResponse),
                (2, "offline", "503")
            })
            {
                var details = Fixtures.DetailsJson($$"""
                    "consumer_appid":550,"result":1,"file_type":{{type}},"num_children":0,"url":"https://example.invalid/a"
                    """);
                using var http = new HttpClient(new StubHttpMessageHandler()
                    .Map(Fixtures.GetDetailsFragment, HttpStatusCode.OK, details)
                    .Map("GetCollectionDetails", response == "offline" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, response));
                root.ProxyGenerations = new UpdateRoutes(http);
                using var model = new Models.NewWorkshopCollectionViewModel(root, null, "123");
                AwaitOnDispatcher(model.CreateAsync());
                Assert.Contains(expected, model.Error);
                Assert.Empty(root.Nodes);
            }

            var pending = new PendingLookup();
            using var stalled = new HttpClient(pending);
            root.ProxyGenerations = new UpdateRoutes(stalled);
            using var cancelled = new Models.NewWorkshopAddonViewModel(explorer) { ItemId = "123456789" };
            var window = new GuiViews.NewWorkshopAddonWindow { DataContext = cancelled };
            ShowHidden(window);
            CheckForm(window);
            var task = cancelled.CreateAsync();
            Assert.True(cancelled.IsCreating);
            Click(Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.IsCancel));
            Assert.False(window.IsVisible);
            Assert.True(pending.Token.IsCancellationRequested);
            AwaitOnDispatcher(task);
            Assert.Empty(root.Nodes);

            using var prefilled = new Models.NewWorkshopCollectionViewModel(root, null, "123456789");
            var collectionWindow = new GuiViews.NewWorkshopCollectionWindow { DataContext = prefilled };
            ShowHidden(collectionWindow);
            var input = collectionWindow.FindControl<TextBox>("idInput")!;
            Assert.Equal("123456789", input.SelectedText);
            CheckForm(collectionWindow);
            Click(Assert.Single(collectionWindow.GetVisualDescendants().OfType<Button>(), b => b.IsCancel));
            Assert.False(collectionWindow.IsVisible);

            string? collection = null;
            using var route = explorer.ShowNewWorkshopCollectionWindowInteraction.RegisterHandler(context =>
            {
                collection = context.Input.Item3;
                context.SetOutput(default);
            });
            foreach (int fileType in new[] { 2, 0, 0 })
            {
                string json = Fixtures.DetailsJson($$"""
                    "consumer_appid":550,"result":1,"file_type":{{fileType}},"time_updated":20,"file_size":50,"num_children":0,"url":"https://cdn.steamusercontent.com/a"
                    """);
                using var client = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.GetDetailsFragment, HttpStatusCode.OK, json));
                root.ProxyGenerations = new UpdateRoutes(client);
                using var model = new Models.NewWorkshopAddonViewModel(explorer)
                {
                    ItemId = fileType == 2 ? "123456789" : "https://steamcommunity.com/sharedfiles/filedetails/?id=987654321"
                };
                bool closed = false;
                model.CloseRequested += () => closed = true;
                AwaitOnDispatcher(model.CreateAsync());
                Assert.True(closed);
                Assert.False(model.IsCreating);
                if (fileType == 2)
                {
                    Assert.Equal("123456789", collection);
                    Assert.Empty(root.Nodes);
                }
                else
                {
                    var node = Assert.IsType<WorkshopVpkAddon>(Assert.Single(root.Nodes));
                    Assert.Equal(987654321UL, node.PublishedFileId);
                    // Single-add now queues a check. Keep the response and dispatcher alive through apply.
                    AwaitOnDispatcher(node.DownloadCheckTask ?? Task.CompletedTask);
                    Assert.Contains(node.Problems, p => p is AddonDownloadRequiredProblem);
                }
            }
        }
        finally { AwaitOnDispatcher(root.DisposeAsync().AsTask()); }

        static void CheckForm(Window dialog)
        {
            Assert.Equal(480, dialog.Width);
            Assert.False(dialog.CanResize);
            Assert.Equal(SizeToContent.Height, dialog.SizeToContent);
            double initial = dialog.Bounds.Height;
            var input = dialog.FindControl<TextBox>("idInput")!;
            string? original = input.Text;
            input.Text = "bad";
            Click(Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.IsDefault));
            dialog.UpdateLayout();
            var error = dialog.FindControl<TextBlock>("errorText")!;
            Assert.True(error.IsEffectivelyVisible);
            Assert.True(dialog.Bounds.Height > initial);
            Assert.True(error.Bounds.Height >= error.TextLayout.Height - 1);
            input.Text = original;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.False(error.IsEffectivelyVisible);
            var example = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Texts.WorkshopIdExample);
            Assert.True(example.Bounds.Height >= example.TextLayout.Height - 1);
            var create = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => b.IsDefault);
            Assert.True(example.TranslatePoint(new Point(0, example.Bounds.Height), dialog)!.Value.Y
                < create.TranslatePoint(default, dialog)!.Value.Y);
        }

    }

    [Theory]
    [InlineData("Addon")]
    [InlineData("Collection")]
    public void WorkshopFormsUseSharedLayoutAndKeyboardActions(string kind)
    {
        var window = XDocument.Load(GuiFile("Views", $"NewWorkshop{kind}Window.axaml")).Root!;
        XNamespace ui = "https://github.com/avaloniaui";
        Assert.Equal("CenterOwner", (string?)window.Attribute("WindowStartupLocation"));
        var header = Assert.Single(window.Descendants(), e => e.Name.LocalName == "ToolWindowHeader");
        Assert.Equal("{StaticResource icon_steam}", (string?)header.Attribute("IconData"));
        var card = Assert.Single(window.Descendants(ui + "Border"), b => (string?)b.Attribute("Grid.Row") == "1");
        Assert.Contains(window.Descendants(ui + "Border"), b => (string?)b.Attribute("Background") == "{DynamicResource color_danger_subtle}");
        Assert.Equal("{StaticResource radius_lg}", (string?)card.Attribute("CornerRadius"));
        Assert.Equal("{DynamicResource color_surface_2}", (string?)card.Attribute("Background"));
        Assert.Equal("{DynamicResource color_border}", (string?)card.Attribute("BorderBrush"));
        var input = Assert.Single(card.Descendants(ui + "TextBox"));
        Assert.Equal($"{{x:Static r:Texts.Workshop{kind}Placeholder}}", (string?)input.Attribute("PlaceholderText"));
        Assert.Contains(window.Descendants(), e => e.Name.LocalName == "BusyIndicator");
        Assert.Contains(window.Descendants(ui + "Button"), b => (bool?)b.Attribute("IsCancel") == true);
        Assert.Contains(window.Descendants(ui + "Button"), b => (bool?)b.Attribute("IsDefault") == true
            && (string?)b.Attribute("Command") == "{Binding CreateCommand}");
        Assert.Equal(kind == "Collection", card.Descendants(ui + "ToggleSwitch").Any());
    }

    [Fact]
    public void ConversionToolFiltersAndCommitsOneRefresh() => RunOnSta(nameof(CheckConversion));

    [Fact]
    public void NestedRowsHaveDistinctCommandTrampolineNames()
    {
        var nested = typeof(GuiViews.WorkshopToLocalWindow).Assembly.GetTypes().Where(t => t.IsNested);
        Assert.DoesNotContain(nested, t => t.Name == "Row");
    }

    [Fact]
    public void CompiledThumbnailCommandsJumpToTheirOwnAddon() => RunOnSta(nameof(CheckThumbnailCommands));

    private static void CheckThumbnailCommands()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        var root = new AddonRoot { DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.Default };
        try
        {
            using var hold = root.BlockAutoCheck();
            WorkshopVpkAddon Add(string name)
            {
                var item = AddonNode.Create<WorkshopVpkAddon>(root);
                item.Name = name;
                return item;
            }
            var convert = Add("Convert");
            var dependency = Add("Dependency");
            var ignored = Add("Ignored");
            ignored.IsConflictCheckIgnored = true;
            var conversion = new Models.WorkshopToLocalViewModel(root);
            conversion.Preselect([convert]);
            var tree = new Models.AddonDependencyTreeViewModel(root);
            tree.Focus(dependency);
            Check(new GuiViews.WorkshopToLocalWindow { DataContext = conversion }, convert);
            Check(new GuiViews.AddonDependencyTreeWindow { DataContext = tree }, dependency);
            Check(new GuiViews.VpkConflictIgnoreManagerWindow
            {
                DataContext = new Models.VpkConflictIgnoreManagerViewModel(root, settings)
            }, ignored);
        }
        finally { root.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

        static void Check(Window window, AddonNode expected)
        {
            try
            {
                ShowHidden(window);
                var targets = new List<AddonNode>();
                using var listener = ReactiveUI.MessageBus.Current.Listen<Gui::FireAxe.AddonNodeJumpMessage>()
                    .Subscribe(message => targets.Add(message.Target));
                var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    b => b.IsEffectivelyVisible && b.Classes.Contains("PreviewLocateButton") &&
                        b.GetVisualDescendants().OfType<GuiViews.AddonIconView>().Any(icon =>
                            icon.DataContext is Models.CompactAddonPreviewViewModel preview && preview.Addon == expected));
                button.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();
                Assert.Same(expected, Assert.Single(targets));
            }
            finally { window.Close(); }
        }
    }

    private static void CheckConversion()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var client = new HttpClient(new StubHttpMessageHandler());
        var root = new AddonRoot
        {
            DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.FromCurrentSynchronizationContext(),
            HttpClient = client, ProxyGenerations = new UpdateRoutes(client)
        };
        var window = new GuiViews.WorkshopToLocalWindow();
        try
        {
            using var hold = root.BlockAutoCheck();
            var group = AddonNode.Create<AddonGroup>(root);
            group.Name = "Folder";
            var mods = Enumerable.Range(1, 3).Select(i =>
            {
                var item = AddonNode.Create<WorkshopVpkAddon>(root, group);
                item.Name = $"Sample{i}";
                item.PublishedFileId = (ulong)(100 + i);
                Directory.CreateDirectory(item.FullFilePath);
                if (i < 3) File.WriteAllBytes(Path.Join(item.FullFilePath, "mod.vpk"), [1, 2, 3]);
                return item;
            }).ToArray();
            mods[0].AddProblem(new InvalidPublishedFileIdProblem(mods[0], 101));
            using var explorer = new Models.AddonNodeExplorerViewModel(root);
            using var activation = explorer.Activator.Activate();
            Dispatcher.UIThread.RunJobs();
            var model = new Models.WorkshopToLocalViewModel(root);
            window.DataContext = model;
            ShowHidden(window);
            Assert.Empty(model.Rows);
            Assert.Equal(Texts.LocalStart, model.EmptyMessage);
            model.Refresh();
            Assert.Empty(model.Rows);
            model.AddFailed();
            Assert.Same(mods[0], Assert.Single(model.Rows).Addon);
            mods[1].AddProblem(new AddonDetailsUnavailableProblem(mods[1]));
            model.AddFailed();
            Assert.Equal(2, model.Rows.Length);
            mods[1].InvalidateProblem<AddonDetailsUnavailableProblem>();
            mods[0].InvalidateProblem<InvalidPublishedFileIdProblem>();
            model.ClearList();
            model.AddFailed();
            Assert.Empty(model.Rows);
            Assert.Equal(Texts.LocalNoneFailed, model.Result);
            mods[0].AddProblem(new InvalidPublishedFileIdProblem(mods[0], 101));
            model.AddNodes([group, mods[1], group]);
            Assert.Equal(3, model.Rows.Length);
            model.Preselect([mods[0]]);
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Dark, Avalonia.Styling.ThemeVariant.Light })
            {
                window.RequestedThemeVariant = theme;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var selected = Assert.Single(window.GetVisualDescendants().OfType<ListBoxItem>(), i => i.IsSelected);
                var presenter = selected.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                    .Single(p => p.TemplatedParent == selected);
                Assert.Same(window.FindResource(theme, "color_accent_subtle"), presenter.Background);
                Assert.Same(window.FindResource(theme, "color_accent"), presenter.BorderBrush);
            }
            model.RemoveSelected();
            model.Refresh();
            Assert.Equal(2, model.Rows.Length);
            Assert.True(mods[0].IsValid);
            model.AddNodes([mods[0]]);
            model.Search = "folder";
            Assert.Equal(3, model.Rows.Length);
            model.Search = "102";
            Assert.Same(mods[1], Assert.Single(model.Rows).Addon);
            model.Search = "sample";
            model.FilterIndex = 2;
            Assert.Same(mods[0], Assert.Single(model.Rows).Addon);
            model.FilterIndex = 3;
            Assert.Same(mods[2], Assert.Single(model.Rows).Addon);
            model.ClearList();
            using var route = explorer.ShowWorkshopToLocalInteraction.RegisterHandler(context =>
            {
                model.Preselect(context.Input);
                context.SetOutput(default);
            });
            explorer.SelectNodes([group]);
            Dispatcher.UIThread.RunJobs();
            ((System.Windows.Input.ICommand)explorer.ConvertSelectionToLocalAddonsCommand).Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, model.SelectedRows.Count);
            int changes = 0;
            explorer.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(explorer.CurrentNodes)) changes++;
            };
            using (root.BeginBatchMutation())
            {
                using (root.BeginBatchMutation()) Assert.True(root.IsInBatchMutation);
                Assert.Equal(0, changes);
            }
            Assert.Equal(1, changes);
            changes = 0;
            var task = model.ConvertAsync(_ => Task.FromResult(true));
            AwaitOnDispatcher(task);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, changes);
            Assert.False(root.IsInBatchMutation);
            Assert.Equal(2, group.Children.OfType<LocalVpkAddon>().Count());
            Assert.Same(mods[2], Assert.Single(model.Rows).Addon);
            Assert.Equal(1, model.Progress);
        }
        finally
        {
            window.Close();
            AwaitOnDispatcher(root.DisposeAsync().AsTask());
        }
    }

    private static void AwaitOnDispatcher(Task task)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        if (!task.IsCompleted)
        {
            task.GetAwaiter().OnCompleted(timeout.Cancel);
            Dispatcher.UIThread.MainLoop(timeout.Token);
        }
        Assert.True(task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void CheckNoticeFrames()
    {
        SetupGui();
        var layer = new Canvas();
        var window = new Window { Content = layer, Width = 640, Height = 480 };
        try
        {
            ShowHidden(window);
            Assert.True(window.IsVisible && !window.IsActive);
            var type = typeof(GuiViews.ResultNoticeCard).Assembly.GetType("FireAxe.Views.ResultNoticeHost")!;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var host = Activator.CreateInstance(type, flags, null, [window, layer], null);
            var enqueue = type.GetMethod("Enqueue", flags)!;
            var frame = type.GetMethod("OnFrame", flags)!;
            void Tick(int seconds) => frame.Invoke(host, [TimeSpan.FromSeconds(seconds)]);
            enqueue.Invoke(host, ["Countdown", Enum.Parse(enqueue.GetParameters()[1].ParameterType, "Success"), null]);
            var card = Assert.Single(layer.Children);
            Assert.True((bool)type.GetField("_pendingFrame", flags)!.GetValue(host)!);
            Tick(0);
            foreach (var (name, time) in new[] { ("IsPointerOver", 10), ("IsKeyboardFocusWithin", 20) })
            {
                var property = typeof(InputElement).GetProperty(name)!;
                property.SetValue(card, true);
                Tick(time);
                Assert.Single(layer.Children);
                property.SetValue(card, false);
                Tick(time + 1);
            }
            window.Hide();
            Tick(35);
            Assert.Single(layer.Children);
            window.Show();
            Assert.True((bool)type.GetField("_pendingFrame", flags)!.GetValue(host)!);
            Tick(40);
            Assert.Single(layer.Children);
            Tick(46);
            Tick(47);
            Assert.Empty(layer.Children);
        }
        finally { window.Close(); }
    }

    private static void CheckLiveSettings(Window host)
    {
        foreach (string language in new[] { "en", "zh-Hans" })
        {
            var format = Texts.ResourceManager.GetString(nameof(Texts.PushSuccessMessage), CultureInfo.GetCultureInfo(language))!;
            Assert.Equal(language == "en"
                ? "Pushed {0} file(s) ({1}).\nIf the game is running, open \"Add-ons\" in-game to refresh mods."
                : "已推送 {0} 个文件（{1}）。\n若游戏运行中，请进入\"附加内容\"菜单以刷新模组", format.ReplaceLineEndings("\n"));
            var card = new GuiViews.ResultNoticeCard();
            var label = card.FindControl<TextBlock>("message")!;
            host.Content = card;
            string Localized(string key) => Texts.ResourceManager.GetString(key, CultureInfo.GetCultureInfo(language))!;
            foreach (var text in new[]
            {
                string.Format(format, 1234, "12.34 GB"),
                string.Format(Localized(nameof(Texts.AutoPushDone)), 123, 456, 1234, "12.34 GB"),
                string.Format(Localized(nameof(Texts.AutoPushReordered)), 123, 456, 789, 1234, "12.34 GB")
            })
            {
                label.Text = text;
                host.UpdateLayout();
                Assert.Contains("1234", text);
                Assert.Contains("12.34 GB", text);
                Assert.InRange(label.TextLayout.TextLines.Count, 2, 3);
                Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(label.TextLayout.Height <= label.Bounds.Height + 1);
            }
        }
        var layer = new Canvas();
        host.Content = layer;
        host.UpdateLayout();
        var type = typeof(GuiViews.ResultNoticeCard).Assembly.GetType("FireAxe.Views.ResultNoticeHost")!;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var notices = Activator.CreateInstance(type, flags, null, [host, layer], null);
        var enqueue = type.GetMethod("Enqueue", flags)!;
        var kindType = enqueue.GetParameters()[1].ParameterType;
        foreach (string kind in new[] { "Warning", "Success", "Info" })
        {
            enqueue.Invoke(notices, [kind, Enum.Parse(kindType, kind), null]);
            var card = layer.Children.OfType<GuiViews.ResultNoticeCard>().Single(c => AutomationProperties.GetName(c) == kind);
            Assert.Equal(kind == "Warning" ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite,
                AutomationProperties.GetLiveSetting(card));
        }
    }

    private static void CheckVersionAndAbout(Window host)
    {
        var about = new GuiViews.AboutWindow();
        try
        {
            ShowHidden(about);
            var repo = about.FindControl<HyperlinkButton>("repoHyperlink")!;
            Assert.Equal("HadwinOFE/Fireaxe-Next", repo.Content);
            Assert.Equal(new Uri(Gui::FireAxe.AppGlobal.GithubRepoLink), repo.NavigateUri);
            Assert.Equal(Gui::FireAxe.AppGlobal.GithubRepoLink, ToolTip.GetTip(repo));
            Assert.Equal(Gui::FireAxe.AppGlobal.UpstreamGithubRepoLink,
                ToolTip.GetTip(about.FindControl<HyperlinkButton>("upstreamRepoHyperlink")!));
        }
        finally { about.Close(); }

        var method = typeof(GuiViews.CommonMessageBoxes).GetMethod("ConfirmOpenHigherVersionDirectory",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var result = (Task<bool>)method.Invoke(null, [host, @"D:\mods", new Version(0, 8, 6, 0), new Version(0, 8, 5, 0)])!;
        var dialog = Assert.Single(host.OwnedWindows);
        try
        {
            dialog.Opacity = 0;
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            var values = dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(b => b.Text).ToArray();
            Assert.Contains(@"D:\mods", values);
            Assert.Contains("v0.8.6", values);
            Assert.Contains("v0.8.5", values);
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
            Assert.Contains(buttons, b => b.IsDefault && b.Content as string == Texts.Cancel);
            Assert.Contains(buttons, b => !b.IsDefault && b.Classes.Contains("Danger") && b.Content as string == Texts.ContinueAnyway);
        }
        finally { dialog.Close(); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(result.IsCompletedSuccessfully && !result.Result);
    }

    private static void CheckErrorDialog(Window host)
    {
        var error = new IOException("Short summary\nMore details", 32);
        var result = GuiViews.CommonMessageBoxes.ShowException(host, error);
        var dialog = Assert.Single(host.OwnedWindows);
        dialog.Opacity = 0;
        try
        {
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            var controls = dialog.GetVisualDescendants().OfType<Control>().ToArray();
            var details = Assert.Single(controls.OfType<Expander>());
            Assert.False(details.IsExpanded);
            var scroll = Assert.IsType<ScrollViewer>(details.Content);
            Assert.Equal(error.ToString(), Assert.IsType<SelectableTextBlock>(scroll.Content).Text);
            Assert.Contains(controls.OfType<Button>(), b => b.Content as string == Texts.CopyErrorDetails);
            var labels = controls.OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains(Texts.FileInUseExceptionMessage, labels);
            Assert.Contains("IOException: Short summary More details", labels);
            Assert.Contains(labels, text => text?.Contains(Gui::FireAxe.App.GetLogDirectoryPath()) == true);
        }
        finally { dialog.Close(); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(result.IsCompletedSuccessfully);
    }

    private static void CheckDeletionPrompts(Window host, AddonRoot root, AddonGroup group, AddonGroup child)
    {
        AddonNode.Create<AddonGroup>(root, child);
        var other = AddonNode.Create<AddonGroup>(root);
        using var explorer = new Models.AddonNodeExplorerViewModel(root);
        Models.AddonNodeExplorerViewModel.DeletionPrompt? prompt = null;
        using var handler = explorer.ConfirmDeleteInteraction.RegisterHandler(context =>
        {
            prompt = context.Input;
            context.SetOutput(false);
        });
        explorer.SelectNodes([group, other]);
        ((System.Windows.Input.ICommand)explorer.DeleteCommand).Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new Models.AddonNodeExplorerViewModel.DeletionPrompt(2, 2, group.Name, false), prompt);
        explorer.SelectNodes([other]);
        ((System.Windows.Input.ICommand)explorer.PermanentDeleteCommand).Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new Models.AddonNodeExplorerViewModel.DeletionPrompt(1, 0, other.Name, true), prompt);
        Assert.False(other.IsPendingDeletion);

        // A command can fail after the key event, for example if its dialog cannot open.
        var view = new GuiViews.AddonNodeExplorerView { ViewModel = explorer };
        host.Content = view;
        Dispatcher.UIThread.RunJobs();
        explorer.SelectNodes([other]);
        Dispatcher.UIThread.RunJobs();
        Assert.True(((System.Windows.Input.ICommand)explorer.DeleteCommand).CanExecute(null));
        bool attempted = false;
        using var failure = explorer.ConfirmDeleteInteraction.RegisterHandler(context =>
        {
            attempted = true;
            throw new InvalidOperationException("Injected dialog failure.");
        });
        var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete };
        view.RaiseEvent(key);
        Assert.True(key.Handled, "Delete shortcut was not handled.");
        Dispatcher.UIThread.RunJobs();
        Assert.True(attempted);
        Assert.Single(host.OwnedWindows).Close();
        Dispatcher.UIThread.RunJobs();
        host.Content = null;
    }

    private static void CheckSearch(AddonRoot root)
    {
        var matches = Enumerable.Range(0, 131).Select(i =>
        {
            var node = AddonNode.Create<AddonGroup>(root);
            node.Name = $"match-{i}";
            return node;
        }).ToArray();
        using var explorer = new Models.AddonNodeExplorerViewModel(root) { SearchText = "match-" };
        explorer.Refresh();
        bool faulted = false;
        ((INotifyCollectionChanged)explorer.CurrentNodes).CollectionChanged += (_, _) =>
        {
            faulted = true;
            throw new InvalidOperationException("Injected search result failure.");
        };
        WaitForSearch();
        Assert.True(faulted);

        explorer.SearchText = "match-1";
        explorer.Refresh();
        explorer.SearchText = "match-";
        explorer.Refresh();
        explorer.SelectNodes([matches[^1], root.Nodes[0]]);
        WaitForSearch();
        Assert.Equal(matches, explorer.CurrentNodes);
        Assert.Same(matches[^1], Assert.Single(explorer.SelectedNodes));

        void WaitForSearch()
        {
            var timeout = DateTime.UtcNow.AddSeconds(5);
            while (explorer.IsSearching && DateTime.UtcNow < timeout)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
            Assert.False(explorer.IsSearching);
        }
    }

    private static void CheckUnifiedDialogs(Window host)
    {
        var warningTask = GuiViews.CommonMessageBoxes.ShowWarning(host, "Careful", Texts.Warning);
        var warningDialog = Assert.IsType<Ursa.Controls.CustomDialogWindow>(Assert.Single(host.OwnedWindows));
        warningDialog.Opacity = 0;
        try
        {
            Dispatcher.UIThread.RunJobs();
            var content = Assert.IsType<GuiViews.FireAxeDialogContent>(warningDialog.Content);
            Assert.Equal(Texts.Warning, warningDialog.Title);
            Assert.Equal(Application.Current!.TryGetResource("color_warning", warningDialog.ActualThemeVariant, out var expectedWarning) ? expectedWarning : null,
                content.FindControl<PathIcon>("SemanticIcon")!.Foreground);
            Assert.Contains(content.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text == "Careful");
        }
        finally { warningDialog.Close(); }
        AwaitOnDispatcher(warningTask);

        var successTask = GuiViews.CommonMessageBoxes.ShowSuccess(host, "Done");
        var successDialog = Assert.IsType<Ursa.Controls.CustomDialogWindow>(Assert.Single(host.OwnedWindows));
        successDialog.Opacity = 0;
        try
        {
            Dispatcher.UIThread.RunJobs();
            var content = Assert.IsType<GuiViews.FireAxeDialogContent>(successDialog.Content);
            Assert.Equal(Application.Current!.TryGetResource("color_success", successDialog.ActualThemeVariant, out var expectedSuccess) ? expectedSuccess : null,
                content.FindControl<PathIcon>("SemanticIcon")!.Foreground);
        }
        finally { successDialog.Close(); }
        AwaitOnDispatcher(successTask);

        var dangerTask = GuiViews.CommonMessageBoxes.ConfirmDanger(host, "Delete all?", Texts.ConfirmDelete);
        var dangerDialog = Assert.IsType<Ursa.Controls.CustomDialogWindow>(Assert.Single(host.OwnedWindows));
        dangerDialog.Opacity = 0;
        try
        {
            Dispatcher.UIThread.RunJobs();
            var content = Assert.IsType<GuiViews.FireAxeDialogContent>(dangerDialog.Content);
            var buttons = content.GetVisualDescendants().OfType<Button>().ToArray();
            var yes = Assert.Single(buttons, b => b.Content as string == Texts.Yes);
            var no = Assert.Single(buttons, b => b.Content as string == Texts.No);
            Assert.False(yes.IsDefault);
            Assert.Contains("Danger", yes.Classes);
            Assert.True(no.IsDefault && no.IsCancel);
            content.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        }
        finally { if (dangerDialog.IsVisible) dangerDialog.Close(); }
        AwaitOnDispatcher(dangerTask);
        Assert.False(dangerTask.Result);

        var confirmTask = GuiViews.CommonMessageBoxes.Confirm(host, "Proceed?");
        var confirmDialog = Assert.IsType<Ursa.Controls.CustomDialogWindow>(Assert.Single(host.OwnedWindows));
        confirmDialog.Opacity = 0;
        try
        {
            Dispatcher.UIThread.RunJobs();
            var buttons = Assert.IsType<GuiViews.FireAxeDialogContent>(confirmDialog.Content)
                .GetVisualDescendants().OfType<Button>().ToArray();
            Click(Assert.Single(buttons, b => b.Content as string == Texts.Yes));
        }
        finally { if (confirmDialog.IsVisible) confirmDialog.Close(); }
        AwaitOnDispatcher(confirmTask);
        Assert.True(confirmTask.Result);
    }

    [Fact]
    public void ToolsPanelMapsAllEntriesAndAdaptsColumnsOnSta() => RunOnSta(nameof(CheckToolsPanel));

    private static void CheckToolsPanel()
    {
        SetupGui();
        var panel = new GuiViews.ToolsPanel();
        var window = new Window { Width = 720, Height = 560, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Content = panel };
        try
        {
            window.Show();
            panel.PrepareOpen(900, 700);
            Assert.True(panel.IsTwoColumnMode);
            var scroller = panel.FindControl<ScrollViewer>("PanelScrollViewer")!;
            Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, scroller.VerticalScrollBarVisibility);
            var entries = panel.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("ToolEntryButton")).ToArray();
            Assert.Equal(15, entries.Length);

            panel.ApplyResponsiveLayout(900, 220);
            Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, scroller.VerticalScrollBarVisibility);

            panel.ApplyResponsiveLayout(480, 600);
            Assert.False(panel.IsTwoColumnMode);
            Assert.Equal(15, panel.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("ToolEntryButton")).Count());
            panel.ApplyResponsiveLayout(900, 700);
            Assert.True(panel.IsTwoColumnMode);
            Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, scroller.VerticalScrollBarVisibility);

            int executions = 0;
            bool closed = false;
            panel.RequestClose = () => closed = true;
            var testButton = entries[0];
            testButton.Command = new CountingCommand(() => executions++);
            testButton.IsEnabled = true;
            testButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(closed);
            Assert.True(panel.LaunchedTool);
            Assert.Equal(1, executions);
        }
        finally { window.Close(); }

        var toolsDoc = XDocument.Load(GuiFile("Views", "ToolsPanel.axaml"));
        var expectedCommands = new[]
        {
            "OpenProblemListWindowCommand", "OpenDownloadListWindowCommand", "OpenDeploymentWindowCommand", "OpenTagManagerWindowCommand",
            "AddonNodeExplorerViewModel.OpenWorkshopToLocalCommand", "OpenIgnoredWorkshopUpdatesWindowCommand", "OpenWorkshopVpkFinderWindowCommand",
            "OpenVpkConflictListWindowCommand", "OpenIgnoreManagerCommand", "OpenVpkResourceUsageWindowCommand", "OpenVpkDuplicateFinderWindowCommand",
            "OpenDependencyTreeWindowCommand", "OpenFileCleanerWindowCommand", "OpenAddonNameAutoSetterWindowCommand", "OpenFileNameFixerWindowCommand"
        };
        var actualCommands = toolsDoc.Descendants()
            .Where(e => e.Name.LocalName == "Button")
            .Select(e => (string?)e.Attribute("Command"))
            .Where(c => c is not null)
            .Select(c => c!.Trim('{', '}').Replace("Binding ", ""))
            .ToArray();
        Assert.Equal(expectedCommands.Order(StringComparer.Ordinal), actualCommands.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void StagePipelineUsesFixedThreeRowBaselineAndArrowFlyoutCursor()
    {
        var doc = XDocument.Load(GuiFile("Views", "WorkshopDependencyWindow.axaml"));
        var pipeline = doc.Descendants().Single(e => e.Name.LocalName == "ItemsControl"
            && (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "StagePipeline");
        var template = pipeline.Elements().Single(e => e.Name.LocalName == "ItemsControl.ItemTemplate")
            .Elements().Single(e => e.Name.LocalName == "DataTemplate");
        var wrapper = template.Elements().Single();
        Assert.Equal("Panel", wrapper.Name.LocalName);
        Assert.Equal("{Binding HoverTip}", (string?)wrapper.Attribute("ToolTip.Tip"));
        var grid = wrapper.Descendants().First(e => e.Name.LocalName == "Grid"
            && (string?)e.Attribute("RowDefinitions") == "18,34,16");
        Assert.Equal("3", (string?)grid.Attribute("RowSpacing"));
        Assert.Single(grid.Descendants(), e => e.Name.LocalName == "TextBlock" && (string?)e.Attribute("Classes") == "StageTitle");

        string Setter(string selector, string property)
        {
            var style = doc.Descendants().Single(e => e.Name.LocalName == "Style" && (string?)e.Attribute("Selector") == selector);
            return (string)style.Elements().Single(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == property).Attribute("Value")!;
        }
        Assert.Equal("Hand", Setter("Button.StageStepButton.interactive", "Cursor"));
        Assert.Equal("Arrow", Setter("FlyoutPresenter.StageDetailsFlyout", "Cursor"));
        Assert.Equal("Hand", Setter("Button.CopyDiagnosticsButton", "Cursor"));
    }

    [Fact]
    public void ToolsPanelMatchesMenuFlyoutTokens()
    {
        var mainDoc = XDocument.Load(GuiFile("Views", "MainWindow.axaml"));
        var toolsDoc = XDocument.Load(GuiFile("Views", "ToolsPanel.axaml"));
        var sharedDoc = XDocument.Load(GuiFile("Assets", "HeaderMenuStyles.axaml"));
        var appDoc = XDocument.Load(GuiFile("", "App.axaml"));
        var xName = XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
        string Setter(XDocument doc, string selector, string property)
        {
            var style = doc.Descendants().Single(e => e.Name.LocalName == "Style" && (string?)e.Attribute("Selector") == selector);
            return (string)style.Elements().Single(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == property).Attribute("Value")!;
        }

        foreach (var buttonName in new[] { "fileMenuButton", "toolsMenuButton", "operationsMenuButton", "helpMenuButton" })
        {
            var button = mainDoc.Descendants().Single(e => e.Name.LocalName == "HeaderMenuButton" && (string?)e.Attribute(xName) == buttonName);
            var flyout = button.Descendants().Single(e => e.Name.LocalName == "Flyout");
            Assert.Equal("HeaderMenuPresenter", (string?)flyout.Attribute("FlyoutPresenterClasses"));
        }

        Assert.Equal("12", Setter(sharedDoc, "FlyoutPresenter.HeaderMenuPresenter", "Padding"));
        Assert.Equal("12", Setter(sharedDoc, "FlyoutPresenter.HeaderMenuPresenter", "CornerRadius"));
        Assert.Equal("Infinity", Setter(sharedDoc, "FlyoutPresenter.HeaderMenuPresenter", "MaxWidth"));
        Assert.Equal("Infinity", Setter(sharedDoc, "FlyoutPresenter.HeaderMenuPresenter", "MaxHeight"));
        Assert.Equal("Disabled", Setter(sharedDoc, "FlyoutPresenter.HeaderMenuPresenter", "ScrollViewer.HorizontalScrollBarVisibility"));
        Assert.Equal("Disabled", Setter(sharedDoc, "FlyoutPresenter.HeaderMenuPresenter", "ScrollViewer.VerticalScrollBarVisibility"));
        Assert.Equal("8", Setter(sharedDoc, "Button.HeaderMenuEntry", "CornerRadius"));
        Assert.Equal("34", Setter(sharedDoc, "Button.HeaderMenuEntry", "MinHeight"));
        Assert.Equal("10,6", Setter(sharedDoc, "Button.HeaderMenuEntry", "Padding"));
        Assert.Equal("13.5", Setter(sharedDoc, "Button.HeaderMenuEntry", "FontSize"));

        var columnsGrid = toolsDoc.Descendants().Single(e => e.Name.LocalName == "Grid" && (string?)e.Attribute(xName) == "ColumnsGrid");
        Assert.Null(columnsGrid.Attribute("Width"));
        Assert.Equal("16", (string?)columnsGrid.Attribute("ColumnSpacing"));

        Assert.Equal("4", Setter(appDoc, "MenuFlyoutPresenter, ContextMenu", "Padding"));
        Assert.Equal("10", Setter(appDoc, "MenuFlyoutPresenter, ContextMenu", "CornerRadius"));
    }

    [Fact]
    public void MainWindowHeaderMenusSharePresenterAvoidClippingAndExcludeEachOtherOnSta()
        => RunOnSta(nameof(CheckMainWindowHeaderMenus));

    [Fact]
    public void HeaderHoverSharesOneTimerAndRespectsKeyboardAndActivation() => RunOnSta(nameof(CheckHeaderHover));

    // Send window lifecycle events without activating real windows on the user's desktop.
    private static void SetActive(Window window, bool active) =>
        typeof(WindowBase).GetMethod(active ? "HandleActivated" : "HandleDeactivated",
            BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);

    private static void CheckHeaderHover()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        settings.IsAutoCheckAppUpdateEnabled = false;
        WithMainWindow(settings, new AnnouncementHandler(), (window, main) =>
        {
            // Keep the invisible native flyouts away from the desktop's centre. A real
            // PointerEntered on a presenter otherwise cancels the simulated header leave.
            if (window.Screens.Primary is { } display) window.Position = display.WorkingArea.Position;
            SetActive(window, true);
            var headers = new[] { "file", "tools", "operations", "help" }
                .Select(id => window.FindControl<Button>(id + "MenuButton")!).ToArray();
            var menus = headers.Select(button => Assert.IsType<Flyout>(button.Flyout)).ToArray();
            var pointer = new Avalonia.Input.Pointer(1, PointerType.Mouse, true);
            void Move(Control control, bool enter) =>
                control.RaiseEvent(new PointerEventArgs(enter ? InputElement.PointerEnteredEvent : InputElement.PointerExitedEvent,
                    control, pointer, window, default, 0, new PointerPointProperties(), KeyModifiers.None));
            void StayClosed()
            {
                AwaitOnDispatcher(Task.Delay(260));
                Assert.DoesNotContain(menus, menu => menu.IsOpen);
            }

            Move(headers[0], true);
            Assert.False(menus[0].IsOpen);
            Move(headers[0], false);
            Move(headers[1], true);
            WaitForFrame(() => menus[1].IsOpen);
            Assert.Single(menus, m => m.IsOpen);
            Assert.Equal(FlyoutShowMode.Transient, menus[1].ShowMode);
            Move(headers[1], false);
            var tools = window.FindControl<GuiViews.ToolsPanel>("toolsPanel")!;
            var presenter = tools.FindAncestorOfType<FlyoutPresenter>()!;
            Move(presenter, true);
            AwaitOnDispatcher(Task.Delay(240));
            Assert.True(menus[1].IsOpen);
            Move(presenter, false);
            Move(headers[2], true);
            WaitForFrame(() => menus[2].IsOpen);
            Assert.Single(menus, m => m.IsOpen);
            Move(headers[2], false);
            WaitForFrame(() => !menus[2].IsOpen);
            Move(headers[3], true);
            WaitForFrame(() => menus[3].IsOpen);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            StayClosed();

            for (int i = 0; i < 20; i++)
            {
                Move(headers[i % 4], true);
                Move(headers[i % 4], false);
            }
            StayClosed();
            Move(headers[3], true);
            WaitForFrame(() => menus[3].IsOpen);
            var help = window.FindControl<GuiViews.HeaderMenuPanel>("helpMenuPanel")!;
            Assert.Contains(help.Items.OfType<TextBlock>(), t => t.Text == Texts.PushTip && t.Text.Contains("Ctrl+P"));
            var first = help.Items.OfType<Button>().First(b => b.IsEffectivelyEnabled && b.IsEffectivelyVisible);
            int executions = 0;
            first.Command = new CountingCommand(() => executions++);
            var tab = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab };
            window.RaiseEvent(tab);
            Assert.True(tab.Handled);
            Assert.True(first.IsFocused);
            Move(headers[3], false);
            AwaitOnDispatcher(Task.Delay(240));
            Assert.True(menus[3].IsOpen);
            first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            WaitForFrame(() => executions > 0);
            Assert.Equal(1, executions);
            Assert.False(menus[3].IsOpen);

            // A click on an already visible hover menu pins the same popup.
            // Crossing back to the panel or another header must not unpin it.
            for (int i = 0; i < headers.Length; i++)
            {
                var menu = menus[i];
                Move(headers[i], true);
                WaitForFrame(() => menu.IsOpen);
                int closes = 0;
                menu.Closed += (_, _) => closes++;
                Click(headers[i]);
                Assert.True(menu.IsOpen);
                Assert.Equal(FlyoutShowMode.Standard, menu.ShowMode);
                Move(headers[i], false);
                var panel = ((Control)menu.Content!).FindAncestorOfType<FlyoutPresenter>()!;
                Move(panel, true);
                Move(panel, false);
                AwaitOnDispatcher(Task.Delay(250));
                Assert.True(menu.IsOpen);
                Assert.Equal(0, closes);
                Click(headers[i]);
                Assert.False(menu.IsOpen);
                Assert.Equal(1, closes);
            }

            Move(headers[0], true);
            WaitForFrame(() => menus[0].IsOpen);
            Click(headers[0]);
            var pinnedPanel = window.FindControl<GuiViews.HeaderMenuPanel>("fileMenuPanel")!;
            pinnedPanel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            StayClosed();
            Assert.True(headers[0].IsFocused);

            Click(headers[0]);
            Assert.True(menus[0].IsOpen);
            Assert.Equal(FlyoutShowMode.Standard, menus[0].ShowMode);
            Move(headers[0], false);
            Move(headers[1], true);
            AwaitOnDispatcher(Task.Delay(250));
            Assert.True(menus[0].IsOpen);
            Assert.False(menus[1].IsOpen);
            Click(headers[1]);
            Assert.False(menus[0].IsOpen);
            Assert.True(menus[1].IsOpen);
            Move(headers[1], false);
            AwaitOnDispatcher(Task.Delay(250));
            Assert.True(menus[1].IsOpen);
            Click(headers[0]);
            Assert.False(menus[1].IsOpen);
            var file = window.FindControl<GuiViews.HeaderMenuPanel>("fileMenuPanel")!;
            file.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            Move(headers[0], false);
            AwaitOnDispatcher(Task.Delay(230));
            Assert.True(menus[0].IsOpen);
            Click(headers[0]);
            Assert.False(menus[0].IsOpen);
            Move(headers[1], true);
            SetActive(window, false);
            StayClosed();
            SetActive(window, true);
            Move(headers[0], true);
            var modal = new Window { ShowInTaskbar = false, Opacity = 0, ShowActivated = false };
            var dialog = modal.ShowDialog(window);
            try { StayClosed(); }
            finally { modal.Close(); AwaitOnDispatcher(dialog); }
        });
    }

    [Fact]
    public void ZipPreviewAndCtrlPUseTheExistingDropAndDeploymentCommands() => RunOnSta(nameof(CheckZipAndPush));

    private static void CheckZipAndPush()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        settings.IsAutoCheckAppUpdateEnabled = false;
        settings.IsAutoDetectWorkshopItemLinkInClipboard = false;
        settings.ShowPushPreview = true;
        WithMainWindow(settings, new AnnouncementHandler(), (window, main) =>
        {
            string library = Directory.CreateDirectory(Path.Join(temp.Path, "mods")).FullName;
            AwaitOnDispatcher(main.OpenDirectoryAsync(library));
            var root = main.AddonRoot!;
            using var block = root.BlockAutoCheck();
            root.GamePath = Path.Join(temp.Path, "game");
            var addons = Directory.CreateDirectory(GamePathUtils.GetAddonsPath(root.GamePath));
            var job = main.AddonNodeExplorerViewModel!.ImportDroppedFilesAsync([ZipImportTests.CreateSample(temp.Path)]);
            WaitForFrame(() => window.OwnedWindows.Count > 0 || job.IsCompleted);
            var dialog = Assert.Single(window.OwnedWindows);
            dialog.Opacity = 0;
            dialog.UpdateLayout();
            var body = Assert.IsType<GuiViews.FireAxeDialogContent>(dialog.Content);
            const string name = "【Map】猎人巢穴 Lair of the Hunters";
            var combo = body.GetVisualDescendants().OfType<ComboBox>().Single();
            Assert.Contains("GBK", combo.SelectedItem?.ToString());
            Assert.Contains(body.GetVisualDescendants().OfType<SelectableTextBlock>(), b => b.Text == name + ".vpk");
            Assert.Empty(root.Nodes);
            combo.SelectedIndex = combo.ItemCount - 1;
            Assert.DoesNotContain(body.GetVisualDescendants().OfType<SelectableTextBlock>(), b => b.Text == name + ".vpk");
            combo.SelectedIndex = 0;
            Click(body.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault));
            AwaitOnDispatcher(job);
            var mod = Assert.Single(root.GetDescendants().OfType<LocalVpkAddon>());
            Assert.Equal(name, mod.Name);
            Assert.Single(root.Nodes).IsEnabled = mod.IsEnabled = true;
            WaitForFrame(() => main.IsPushDirty);
            Assert.Empty(addons.GetFileSystemInfos());
            var panel = window.FindControl<GuiViews.HeaderMenuPanel>("operationsMenuPanel")!;
            Assert.Contains(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(panel).OfType<TextBlock>(),
                t => t.Text == "Ctrl+P");
            SetActive(window, true);
            bool Shortcut(KeyModifiers modifiers, Control? source = null)
            {
                var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.P,
                    KeyModifiers = modifiers };
                (source ?? window).RaiseEvent(args);
                return args.Handled;
            }
            var search = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "searchTextBox");
            Assert.True(search.Focus());
            Shortcut(KeyModifiers.Control, search);
            Assert.Empty(window.OwnedWindows);
            Assert.True(window.FindControl<Button>("operationsMenuButton")!.Focus());
            Assert.False(Shortcut(KeyModifiers.Control | KeyModifiers.Shift));
            Assert.Empty(window.OwnedWindows);
            Assert.True(Shortcut(KeyModifiers.Control));
            WaitForFrame(() => window.OwnedWindows.Count > 0);
            var deployment = Assert.IsType<GuiViews.DeploymentWindow>(Assert.Single(window.OwnedWindows));
            deployment.Opacity = 0;
            Shortcut(KeyModifiers.Control);
            Assert.Same(deployment, Assert.Single(window.OwnedWindows));
            deployment.Close(Models.DeploymentDecision.Cancel);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(addons.GetFileSystemInfos());
            Assert.True(settings.ShowPushPreview);
            Assert.True(main.IsPushDirty);
            Assert.Empty(window.OwnedWindows);
        });
    }

    private static void CheckMainWindowHeaderMenus()
    {
        SetupGui();
        using var temp = new TempDirectory();
        using var settings = LoadSettings(temp.Path);
        settings.IsAutoCheckAppUpdateEnabled = false;
        var handler = new AnnouncementHandler();
        WithMainWindow(settings, handler, (window, _) =>
        {
            var fileBtn = window.FindControl<Button>("fileMenuButton")!;
            var toolsBtn = window.FindControl<Button>("toolsMenuButton")!;
            var opsBtn = window.FindControl<Button>("operationsMenuButton")!;
            var helpBtn = window.FindControl<Button>("helpMenuButton")!;
            var fileFlyout = Assert.IsType<Flyout>(fileBtn.Flyout);
            var toolsFlyout = Assert.IsType<Flyout>(toolsBtn.Flyout);
            var opsFlyout = Assert.IsType<Flyout>(opsBtn.Flyout);
            var helpFlyout = Assert.IsType<Flyout>(helpBtn.Flyout);

            var filePanel = window.FindControl<GuiViews.HeaderMenuPanel>("fileMenuPanel")!;
            var toolsPanel = window.FindControl<GuiViews.ToolsPanel>("toolsPanel")!;
            var opsPanel = window.FindControl<GuiViews.HeaderMenuPanel>("operationsMenuPanel")!;
            var helpPanel = window.FindControl<GuiViews.HeaderMenuPanel>("helpMenuPanel")!;

            Assert.Equal(5, filePanel.Items.OfType<Button>().Count());
            Assert.Contains(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(filePanel).OfType<TextBlock>(), t => t.Text == "Ctrl+O");
            Assert.Equal(15, Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(toolsPanel).OfType<Button>().Count(b => b.Classes.Contains("ToolEntryButton")));
            Assert.Equal(12, opsPanel.Items.OfType<Button>().Count()); // 10 operations + Crash? + Crash!!!
            Assert.Equal(5, helpPanel.Items.OfType<Button>().Count());

            // Verify mutual exclusion across all 4 header menus.
            fileFlyout.ShowAt(fileBtn);
            Dispatcher.UIThread.RunJobs();
            Assert.True(fileFlyout.IsOpen);

            toolsFlyout.ShowAt(toolsBtn);
            Dispatcher.UIThread.RunJobs();
            Assert.False(fileFlyout.IsOpen);
            Assert.True(toolsFlyout.IsOpen);

            // Verify live ToolsPanel FlyoutPresenter dimensions and outer hover corner clearance.
            var presenter = toolsPanel.FindAncestorOfType<FlyoutPresenter>();
            Assert.NotNull(presenter);
            presenter!.UpdateLayout();
            var scroller = toolsPanel.FindControl<ScrollViewer>("PanelScrollViewer")!;
            var grid = toolsPanel.FindControl<Grid>("ColumnsGrid")!;
            Assert.Equal(new Thickness(12), presenter.Padding);
            Assert.InRange(presenter.Bounds.Width, 550, 600.5);
            Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, scroller.VerticalScrollBarVisibility);
            Assert.True(grid.Bounds.Width <= scroller.Viewport.Width + 0.5, $"grid={grid.Bounds.Width}, viewport={scroller.Viewport.Width}");
            Assert.True(scroller.Extent.Width <= scroller.Viewport.Width + 0.5, $"extent={scroller.Extent.Width}, viewport={scroller.Viewport.Width}");

            var leftEntries = toolsPanel.FindControl<StackPanel>("CommonSection")!.Children.OfType<Button>().ToArray();
            var rightEntries = toolsPanel.FindControl<StackPanel>("AnalysisSection")!.Children.OfType<Button>().ToArray();
            var leftOrigin = leftEntries[0].TranslatePoint(new Point(0, 0), presenter);
            var rightEdge = rightEntries[0].TranslatePoint(new Point(rightEntries[0].Bounds.Width, 0), presenter);
            Assert.NotNull(leftOrigin);
            Assert.NotNull(rightEdge);
            Assert.True(leftOrigin!.Value.X >= 12.0, $"left edge clipped: {leftOrigin.Value.X}");
            Assert.True(rightEdge!.Value.X <= presenter.Bounds.Width - 12.0, $"right edge clipped: {rightEdge.Value.X} vs {presenter.Bounds.Width}");

            // Mutual exclusion continues for Operations and Help.
            opsFlyout.ShowAt(opsBtn);
            Dispatcher.UIThread.RunJobs();
            Assert.False(toolsFlyout.IsOpen);
            Assert.True(opsFlyout.IsOpen);

            helpFlyout.ShowAt(helpBtn);
            Dispatcher.UIThread.RunJobs();
            Assert.False(opsFlyout.IsOpen);
            Assert.True(helpFlyout.IsOpen);

            // Verify single command execution & auto-close on click.
            int executions = 0;
            var aboutBtn = helpPanel.Items.OfType<Button>().Last();
            aboutBtn.Command = new CountingCommand(() => executions++);
            aboutBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(helpFlyout.IsOpen);
            Assert.Equal(1, executions);
        });
    }

    [Fact]
    public void SteamApiKeyAndMetadataPriorityHelpCopyMatchConfirmedText()
    {
        var previous = Texts.Culture;
        try
        {
            Texts.Culture = System.Globalization.CultureInfo.GetCultureInfo("zh-Hans");
            Assert.Equal(
                "可选。用于通过 Steam 官方 Web API 获取更完整的工坊详情和依赖信息，也有助于查询未列出的模组。密钥使用 Windows DPAPI 加密后保存在本地，仅发送至 Steam 官方 API。",
                Texts.SteamApiKeyHelp);
            Assert.Equal(
                "按所选顺序查询，跳过禁用的数据源；信息完整后停止，否则继续补全。官方优先模式下，若匿名 Steam 已确认依赖关系，则优先复用该会话查询子依赖。第三方优先模式严格遵循所选顺序。",
                Texts.MetadataPriorityHelp);

            Texts.Culture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal(
                "Optional. Retrieves more complete Workshop details and dependency information through the official Steam Web API, and can help query unlisted items. Your key is encrypted locally using Windows DPAPI and sent only to the official Steam API.",
                Texts.SteamApiKeyHelp);
            Assert.Equal(
                "Enabled sources are queried in the selected order until the required information is complete. Steam-first modes prioritize the existing anonymous session for child dependencies discovered through it. Third-party-first mode strictly follows the selected order.",
                Texts.MetadataPriorityHelp);
        }
        finally
        {
            Texts.Culture = previous;
        }
    }

    [Fact]
    public void IssueTemplatesHaveValidStructureLabelsAndUniqueIds()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(GuiFile("Views", "MainWindow.axaml"))!, "..", "..", ".github", "ISSUE_TEMPLATE"));
        var formLabels = new Dictionary<string, string>
        {
            ["bug_report.yml"] = "labels: [\"bug\"]",
            ["workshop_issue.yml"] = "labels: [\"bug\"]",
            ["feature_request.yml"] = "labels: [\"enhancement\"]"
        };
        foreach (var (file, expectedLabel) in formLabels)
        {
            string text = File.ReadAllText(Path.Combine(dir, file));
            Assert.Contains(expectedLabel, text);
            Assert.DoesNotContain("area: workshop", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(" / ", text);
            var ids = Regex.Matches(text, @"(?m)^\s+id:\s*([a-z0-9_]+)\s*$")
                .Select(m => m.Groups[1].Value).ToArray();
            Assert.NotEmpty(ids);
            Assert.Distinct(ids);
            Assert.All(Regex.Matches(text, @"(?m)^\s+label:\s*(.+)$"), m => Assert.Contains(" / ", m.Groups[1].Value));
        }

        string bugText = File.ReadAllText(Path.Combine(dir, "bug_report.yml"));
        var fsBlock = Regex.Match(bugText, @"(?s)id:\s*filesystem\b.*?(?=\r?\n  - type:|\z)").Value;
        Assert.NotEmpty(fsBlock);
        Assert.DoesNotContain("required: true", fsBlock);

        string configText = File.ReadAllText(Path.Combine(dir, "config.yml"));
        Assert.Contains("blank_issues_enabled: true", configText);
        Assert.DoesNotContain("contact_links", configText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("security/advisories/new", configText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("area: workshop", configText, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class CountingCommand(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}

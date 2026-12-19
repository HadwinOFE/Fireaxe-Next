extern alias Gui;

using System.Collections.Specialized;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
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

namespace FireAxe.Core.Tests;

[Collection("AvaloniaGuiSta")]
public sealed class AuditGuiUxTests
{
    private static string GuiFile(string directory, string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(root.FullName, "FireAxe.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException("FireAxe.sln");
        return Path.Join(root.FullName, "FireAxe.GUI", directory, name);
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
    public void ResourceNamesAndDesignerLookupsAreUniqueAndInSync()
    {
        static string[] Keys(string file) => XDocument.Load(GuiFile("Resources", file)).Root!
            .Elements("data").Select(e => e.Attribute("name")!.Value).Order(StringComparer.Ordinal).ToArray();
        var english = Keys("Texts.resx");
        Assert.NotEmpty(english);
        Assert.Distinct(english);
        Assert.Equal(english, Keys("Texts.zh-Hans.resx"));
        string source = File.ReadAllText(GuiFile("Resources", "Texts.Designer.cs"));
        foreach (string pattern in new[] { @"public static string (\w+)\b", """ResourceManager\.GetString\("(\w+)",""" })
            Assert.Equal(english, Regex.Matches(source, pattern).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
        foreach (string removed in new[] { "InvalidUri", "RestartNow", "SaveAddonRootFileSuccess", "WebProxyChangedRestartMessage" })
            Assert.DoesNotContain(removed, english);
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
            var label = toggle.Descendants().Single(e => e.Name.LocalName == "SettingsHelpLabel");
            Assert.Equal($"{{x:Static r:Texts.{key}Help}}", (string?)label.Attribute("HelpText"));
            Assert.Equal(label.Attribute("HelpText")!.Value, (string?)toggle.Attribute("AutomationProperties.HelpText"));
        }
    }

    // Avalonia allows one AppBuilder per load context. Keep the compiled resources,
    // dispatcher, culture and default explanation registry local to this STA.
    private sealed class ViewContext(string location) : AssemblyLoadContext("AuditGuiUx", isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(location);
        protected override Assembly? Load(AssemblyName name) =>
            _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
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
            var context = new ViewContext(type.Assembly.Location);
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

    private static void ExerciseGui()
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
            CheckErrorDialog(host);
            CheckDeletionPrompts(host, root, group, child);
            CheckSearch(root);
        }
        finally
        {
            host.Close();
            root.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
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

    private static void CheckLiveSettings(Window host)
    {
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
}

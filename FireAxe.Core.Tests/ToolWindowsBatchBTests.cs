extern alias Gui;

using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReactiveUI.Avalonia;
using SteamDatabase.ValvePak;
using Xunit;
using AppSettings = Gui::FireAxe.AppSettings;
using Models = Gui::FireAxe.ViewModels;
using Texts = Gui::FireAxe.Resources.Texts;
using GuiViews = Gui::FireAxe.Views;

namespace FireAxe.Core.Tests;

// ResourceInclude in the explorer fixture resolves assemblies by name across
// the process. Don't expose a second FireAxe assembly while it is loading.
[CollectionDefinition(nameof(ToolWindowsBatchBTests), DisableParallelization = true)]
public sealed class ToolWindowsBatchBCollection;

[Collection(nameof(ToolWindowsBatchBTests))]
public sealed class ToolWindowsBatchBTests
{
    // Avalonia allows only one AppBuilder per load context. Keep this STA independent
    // of the explorer and dependency-tree tests, including compiled XAML resources.
    private sealed class ViewContext(string path) : AssemblyLoadContext("ToolWindowsB", isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);

        protected override Assembly? Load(AssemblyName name) =>
            _resolver.ResolveAssemblyToPath(name) is { } file ? LoadFromAssemblyPath(file) : null;
    }

    [Fact]
    public void ToolWindowsLayoutOnSta()
    {
        var type = typeof(ToolWindowsBatchBTests);
        var context = new ViewContext(type.Assembly.Location);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                context.LoadFromAssemblyPath(type.Assembly.Location).GetType(type.FullName!)!
                    .GetMethod(nameof(Render), BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex is TargetInvocationException { InnerException: { } inner } ? inner : ex);
            }
            finally
            {
                context.Unload();
            }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Tool window layout timed out.");
        failure?.Throw();
    }

    private static void Render()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().WithInterFont().UseReactiveUI(_ => { }).SetupWithoutStarting();
        var app = Application.Current!;
        app.Styles.Add(new Semi.Avalonia.SemiTheme());
        app.Styles.Add(new Ursa.Themes.Semi.UrsaSemiTheme());
        var load = typeof(GuiViews.ToolWindowHeader).Assembly.GetType("CompiledAvaloniaXaml.!XamlLoader")!
            .GetMethod("TryLoad", [typeof(string)])!;
        app.Resources.MergedDictionaries.Add((IResourceDictionary)load.Invoke(null,
            ["avares://FireAxe/Assets/CommonResources.axaml"])!);

        foreach (var culture in new[] { "zh-Hans", "en" })
        {
            Texts.Culture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            foreach (bool minimum in new[] { false, true })
                CheckWindows(minimum);
        }
    }

    // Workshop lookups use only the in-memory test transport.
    private sealed class Routes(HttpClient http) : IProxyGenerationProvider, IProxyLease
    {
        public IProxyLease Acquire() => this;
        public IProxyLease Retain() => this;
        public ProxyGenerationId GenerationId => new(1);
        public ProxyRoute Route => new(ProxyMode.Direct, null);
        public HttpClient Http => http;
        public void Dispose() { }
    }

    private static void CheckWindows(bool minimum)
    {
        using var temp = new TempDirectory();
        using var settings = (AppSettings)Activator.CreateInstance(typeof(AppSettings),
            BindingFlags.NonPublic | BindingFlags.Instance, null, [temp.Path, null], null)!;
        using var http = new HttpClient(new StubHttpMessageHandler());
        var routes = new Routes(http);
        using var saves = new Gui::FireAxe.SaveManager();
        using var downloads = new Models.DownloadItemListViewModel();
        var manager = new Gui::FireAxe.AppWindowManager(settings, downloads, routes);
        using var main = new Models.MainWindowViewModel(saves, settings, manager, new FakeDownloadService(), routes, downloads);
        var directory = Directory.CreateDirectory(Path.Join(temp.Path, "mods")).FullName;
        var opening = main.OpenDirectoryAsync(directory);
        Dispatcher.UIThread.RunJobs();
        Assert.True(opening.IsCompletedSuccessfully);
        var root = Assert.IsType<AddonRoot>(main.AddonRoot);
        using var block = root.BlockAutoCheck();
        string longName = new('W', 85);

        var tags = new Models.AddonTagManagerViewModel(main);
        Check(new GuiViews.AddonTagManagerWindow { DataContext = tags }, minimum, Texts.ToolEmptyTagManager, () =>
        {
            root.AddCustomTag(longName);
            for (int i = 0; i < 300; i++) root.AddCustomTag($"Tag {i}");
        }, list =>
        {
            Assert.Equal(SelectionMode.Multiple, list.SelectionMode);
            Assert.Same(tags.SelectedTags, list.SelectedItems);
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
        });

        using var finder = new Models.WorkshopVpkFinderViewModel(main, routes);
        Check(new GuiViews.WorkshopVpkFinderWindow { DataContext = finder }, minimum, Texts.ToolEmptyWorkshopVpkFinder, () =>
        {
            File.WriteAllText(Path.Join(directory, "1234567890.vpk"), "");
            Assert.Equal(1, finder.FindFromDirectory(directory));
        }, list => AssertVisibleText(list, Texts.HintFailedGetTitle));

        var addon = AddonNode.Create<LocalVpkAddon>(root);
        addon.Name = longName;
        using (var package = new Package())
        {
            package.AddFile("addoninfo.txt", "\"AddonInfo\" { \"addontitle\" \"Suggested title\" }"u8.ToArray());
            package.Write(addon.VpkFilePath!);
        }
        var cleaner = new Models.FileCleanerViewModel(root);
        var cleanerWindow = new GuiViews.FileCleanerWindow { DataContext = cleaner };
        Check(cleanerWindow, minimum, Texts.ToolEmptyFileCleaner, () =>
        {
            Directory.CreateDirectory(Path.Join(directory, longName + "-unused"));
            Assert.True(cleaner.FindEmptyDirectories() > 0);
            cleaner.IsGlobalSearch = false;
            cleaner.AddSourceAddon(addon.Id);
        }, _ =>
        {
            Assert.True(cleanerWindow.FindControl<Button>("addSourceButton")!.IsEffectivelyVisible);
            AssertVisibleText(cleanerWindow, Texts.GlobalSearch);
        });

        using var setter = new Models.AddonNameAutoSetterViewModel(root);
        var setterWindow = new GuiViews.AddonNameAutoSetterWindow { DataContext = setter };
        Check(setterWindow, minimum, Texts.ToolEmptyAddonNameAutoSetter, () =>
        {
            setter.AddTargetAddon(addon.Id);
            Assert.True(setter.Start());
        }, list =>
        {
            Assert.True(setterWindow.FindControl<Button>("addTargetButton")!.IsEffectivelyVisible);
            AssertVisibleText(setterWindow, Texts.ForceUseWorkshopTitle);
            var job = Assert.Single(setter.JobViewModels);
            Assert.True(Assert.Single(list.GetVisualDescendants().OfType<TextBox>()).IsEffectivelyVisible);
            var remove = list.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter == job);
            remove.Command!.Execute(job);
            Assert.Empty(setter.JobViewModels);
            Layout(setterWindow);
            Assert.True(setterWindow.FindControl<StackPanel>("EmptyState")!.IsEffectivelyVisible);
        });

        var fixer = new GuiViews.FileNameFixerWindow { DataContext = new Models.FileNameFixerViewModel(root) };
        Check(fixer, minimum, Texts.ToolEmptyFileNameFixer, () =>
        {
            File.WriteAllText(Path.Join(directory, longName + " .vpk"), "");
            fixer.DataContext = new Models.FileNameFixerViewModel(root);
        }, _ =>
        {
            Assert.DoesNotContain(fixer.GetVisualDescendants().OfType<TextBlock>(),
                t => t.IsEffectivelyVisible && t.Text == Texts.FileNameFixerTip);
            Assert.Single(fixer.ViewModel!.Items).Fix();
            Layout(fixer);
            AssertVisibleText(fixer, Texts.Fixed);
            CheckBounds(fixer);
        });
    }

    private static void AssertVisibleText(Control parent, string text) =>
        Assert.Contains(parent.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == text);

    private static void Check(Window window, bool minimum, string hint, Action populate, Action<ListBox>? verify = null)
    {
        if (minimum)
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
        }
        var size = new Size(window.Width, window.Height);
        window.RequestedThemeVariant = minimum ? ThemeVariant.Dark : ThemeVariant.Light;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Opacity = 0;
        window.Show();
        try
        {
            Layout(window);
            Assert.Equal(size, window.Bounds.Size);
            var header = Assert.Single(window.GetVisualDescendants().OfType<GuiViews.ToolWindowHeader>());
            Assert.Equal(window.Title, header.Title);
            Assert.False(string.IsNullOrWhiteSpace(header.HelpText));
            Assert.NotNull(header.IconData);
            AssertVisibleText(header, window.Title!);
            var actions = header.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.NotEmpty(actions);
            Assert.All(actions, action => Assert.NotNull(action.Command));
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
            Assert.Null(list.FindAncestorOfType<ScrollViewer>());
            Assert.Equal(ScrollBarVisibility.Disabled, list.GetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty));
            Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);
            var empty = window.FindControl<StackPanel>("EmptyState")!;
            Assert.Equal(0, list.ItemCount);
            Assert.True(empty.IsEffectivelyVisible);
            AssertVisibleText(empty, hint);
            CheckBounds(window);

            populate();
            Layout(window);
            Assert.True(list.ItemCount > 0);
            Assert.False(empty.IsVisible);
            Assert.NotEmpty(list.GetVisualDescendants().OfType<ListBoxItem>());
            CheckBounds(window);
            verify?.Invoke(list);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Layout(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        var size = new Size(window.Width, window.Height);
        window.Measure(size);
        window.Arrange(new Rect(size));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void CheckBounds(Window window)
    {
        var content = (Control)window.Content!;
        foreach (var control in content.GetVisualDescendants().OfType<Control>()
                     .Where(x => x.IsEffectivelyVisible && x is Button or TextBlock))
        {
            var label = control as TextBlock;
            if (label != null && string.IsNullOrEmpty(label.Text)) continue;
            var container = control.FindAncestorOfType<Button>() ?? content;
            double x = control.TranslatePoint(default, container)!.Value.X;
            string description = $"{window.Title} ({window.Width}) {control} {label?.Text} at {x} + {control.Bounds.Width} / {container.Bounds.Width}";
            Assert.True(x >= -1 && control.Bounds.Width > 0 && x + control.Bounds.Width <= container.Bounds.Width + 1, description);
            if (label != null)
            {
                Assert.True(label.TextLayout.Width <= label.Bounds.Width + 1, description);
                Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
            }
        }
    }
}

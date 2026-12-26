extern alias Gui;

using System.Globalization;
using System.Reactive.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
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
using SortMethod = Gui::FireAxe.ViewModels.FileCleanerSortMethod;
using Texts = Gui::FireAxe.Resources.Texts;
using GuiViews = Gui::FireAxe.Views;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public sealed class ToolWindowsBatchBTests
{
    [Fact]
    public async Task FileCleanerSortsCachedMetadataAndKeepsScansAndRetentionInSync()
    {
        using var temp = new TempDirectory();
        await using var root = new AddonRoot { DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.Default };
        var cleaner = new Models.FileCleanerViewModel(root);
        var items = cleaner.StagedItems;
        // Enter through the same staging path as a scan, including a file lost before metadata lookup.
        var stage = typeof(Models.FileCleanerViewModel).GetMethod("TryAddStagedItem",
            BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Func<string, bool>>(cleaner);
        var time = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        void StageFile(string name, int size, int day)
        {
            string path = Path.Join(temp.Path, name);
            File.WriteAllBytes(path, new byte[size]);
            File.SetLastWriteTimeUtc(path, time.AddDays(day));
            Assert.True(stage(path));
        }
        void AssertOrder(params string[] paths) => Assert.Equal(paths, items.Select(item => item.RelativePath));

        StageFile("delta", 2, 0);
        StageFile("Bravo", 4, 1);
        StageFile("alpha", 2, 1);
        Directory.CreateDirectory(Path.Join(temp.Path, "Echo")).LastWriteTimeUtc = time.AddDays(3);
        Assert.Equal(1, cleaner.FindEmptyDirectories());
        Assert.True(stage(Path.Join(temp.Path, "charlie")));
        Assert.Equal(SortMethod.FileSize, cleaner.SortMethod);
        Assert.False(cleaner.IsAscendingOrder);
        AssertOrder("Bravo", "alpha", "delta", "charlie", "Echo");
        Assert.Null(items[^1].FileSize);
        Assert.Equal(time.AddDays(3), items[^1].LastWriteTime);
        Assert.Null(items[^2].LastWriteTime);
        Assert.Equal(8, cleaner.TotalFileSize);
        await cleaner.ToggleOrderDirectionCommand.Execute();
        AssertOrder("alpha", "delta", "Bravo", "charlie", "Echo");

        cleaner.SortMethod = SortMethod.RelativePath;
        AssertOrder("alpha", "Bravo", "charlie", "delta", "Echo");
        cleaner.IsAscendingOrder = false;
        AssertOrder("Echo", "delta", "charlie", "Bravo", "alpha");

        File.SetLastWriteTimeUtc(Path.Join(temp.Path, "delta"), time.AddDays(5));
        cleaner.SortMethod = SortMethod.LastWriteTime;
        AssertOrder("Echo", "alpha", "Bravo", "delta", "charlie");
        cleaner.IsAscendingOrder = true;
        AssertOrder("delta", "alpha", "Bravo", "Echo", "charlie");
        Directory.CreateDirectory(Path.Join(temp.Path, "foxtrot")).LastWriteTimeUtc = time.AddDays(2);
        Assert.Equal(1, cleaner.FindEmptyDirectories());
        Assert.Equal(0, cleaner.FindEmptyDirectories());
        AssertOrder("delta", "alpha", "Bravo", "foxtrot", "Echo", "charlie");
        Assert.Equal(8, cleaner.TotalFileSize);
        await items[2].RetainCommand.Execute();
        AssertOrder("delta", "alpha", "foxtrot", "Echo", "charlie");
        Assert.Equal(4, cleaner.TotalFileSize);
        await cleaner.RetainAllCommand.Execute();
        Assert.Empty(items);
        Assert.Equal(0, cleaner.TotalFileSize);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoSetterKeepsWorkshopPartSeparatorAndWaitsForApply(bool forceWorkshopTitle)
    {
        using var temp = new TempDirectory();
        var response = Fixtures.DetailsJson("""
            "publishedfileid":"575658578","result":1,"consumer_app_id":550,"title":"Dark Wood (Extended) Part 1/5",
            "file_url":"https://example.invalid/mod.vpk","time_updated":1724057952,"file_size":205369631
            """);
        using var http = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, System.Net.HttpStatusCode.OK, response));
        await using var root = new AddonRoot { DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.Default, HttpClient = http };
        using var block = root.BlockAutoCheck();
        var addon = AddonNode.Create<WorkshopVpkAddon>(root);
        addon.Name = "Dark Wood (Extended) Part 15";
        addon.PublishedFileId = 575658578;
        var details = await addon.GetPublishedFileDetailsAllowCacheAsync();

        using var setter = new Models.AddonNameAutoSetterViewModel(root) { ForceUseWorkshopTitle = forceWorkshopTitle };
        Assert.True(setter.AddTargetAddon(addon.Id));
        Assert.True(setter.Start());
        var job = Assert.Single(setter.JobViewModels);
        Assert.Equal("Dark Wood (Extended) Part 1-5", job.TargetName);
        Assert.Equal("Dark Wood (Extended) Part 15", addon.Name);
        Assert.True(job.Apply());
        Assert.Equal("Dark Wood (Extended) Part 1-5", addon.Name);
        Assert.Equal("Dark Wood (Extended) Part 1/5", details?.Title);
    }

    [Fact]
    public void ToolWindowsLayoutOnSta() => RunOnSta(nameof(Render));

    [Fact]
    public void ClearCachesRemovesThumbnailsAndOnlyOrphanOriginals() => RunOnSta(nameof(CheckCacheCleanup));

    private static void RunOnSta(string method)
    {
        var type = typeof(ToolWindowsBatchBTests);
        // Avalonia allows only one AppBuilder per load context. Keep this STA independent
        // of the explorer and dependency-tree tests, including compiled XAML resources.
        var context = new IsolatedAvaloniaLoadContext("ToolWindowsB", type.Assembly.Location);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                context.LoadFromAssemblyPath(type.Assembly.Location).GetType(type.FullName!)!
                    .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), $"{method} timed out.");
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
                WithOpenLibrary((main, root, routes) => CheckWindows(main, root, routes, minimum));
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

    private static void WithOpenLibrary(Action<Models.MainWindowViewModel, AddonRoot, Routes> check)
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
        check(main, root, routes);
    }

    private static void CheckCacheCleanup()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        WithOpenLibrary((main, root, _) =>
        {
            var group = AddonNode.Create<AddonGroup>(root);
            var workshop = AddonNode.Create<WorkshopVpkAddon>(root, group);
            workshop.PublishedFileId = 11;
            AddonNode.Create<RefAddonNode>(root).SourceAddonId = workshop.Id;
            var converted = AddonNode.Create<LocalVpkAddon>(root, group);
            converted.FormerPublishedFileId = 22;
            converted.IsEnabled = false;
            var pending = AddonNode.Create<WorkshopVpkAddon>(root);
            pending.PublishedFileId = 33;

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
                ((System.Windows.Input.ICommand)main.ClearCachesCommand).Execute(null);
                Dispatcher.UIThread.RunJobs();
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
                Dispatcher.UIThread.RunJobs();
            }
        });
    }

    private static void CheckWindows(Models.MainWindowViewModel main, AddonRoot root, Routes routes, bool minimum)
    {
        var directory = root.DirectoryPath;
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
        Assert.Equal(640, cleanerWindow.MinWidth);
        Check(cleanerWindow, minimum, Texts.ToolEmptyFileCleaner, () =>
        {
            AssertVisibleText(cleanerWindow, string.Format(Texts.FileCleanerItemCount, 0));
            Directory.CreateDirectory(Path.Join(directory, longName + "-unused"));
            Assert.True(cleaner.FindEmptyDirectories() > 0);
            cleaner.IsGlobalSearch = false;
            cleaner.AddSourceAddon(addon.Id);
        }, list =>
        {
            Assert.True(cleanerWindow.FindControl<Button>("addSourceButton")!.IsEffectivelyVisible);
            AssertVisibleText(cleanerWindow, Texts.GlobalSearch);
            AssertVisibleText(cleanerWindow, string.Format(Texts.FileCleanerItemCount, list.ItemCount));
            Assert.Equal(addon.Id, Assert.Single(cleaner.SourceAddonViewModels).AddonId);
            var sort = Assert.Single(cleanerWindow.GetVisualDescendants().OfType<ComboBox>());
            var direction = cleanerWindow.FindControl<Button>("sortDirection")!;
            Assert.True(sort.IsEffectivelyVisible && direction.IsEffectivelyVisible);
            Assert.Contains("EnumComboBox", sort.Classes);
            Assert.Equal(Enum.GetValues<SortMethod>(), sort.Items.Cast<SortMethod>());
            Assert.Equal(SortMethod.FileSize, sort.SelectedItem);
            Assert.Equal(Texts.SortMethodLabel, AutomationProperties.GetName(sort));
            Assert.Same(cleaner.ToggleOrderDirectionCommand, direction.Command);
            var icon = Assert.IsType<PathIcon>(direction.Content);
            Assert.Same(cleanerWindow.FindResource("icon_arrow_down"), icon.Data);
            Assert.Equal(Texts.Descending, AutomationProperties.GetName(direction));
            Assert.Equal(Texts.Descending, ToolTip.GetTip(direction));
            sort.SelectedItem = SortMethod.LastWriteTime;
            new ButtonAutomationPeer(direction).Invoke();
            Layout(cleanerWindow);
            Assert.Equal(SortMethod.LastWriteTime, cleaner.SortMethod);
            Assert.True(cleaner.IsAscendingOrder);
            Assert.Same(cleanerWindow.FindResource("icon_arrow_up"), icon.Data);
            Assert.Equal(Texts.Ascending, AutomationProperties.GetName(direction));
            Assert.Equal(Texts.Ascending, ToolTip.GetTip(direction));
            CheckBounds(cleanerWindow);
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
                     .Where(x => x.IsEffectivelyVisible && x is Button or TextBlock or ComboBox))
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

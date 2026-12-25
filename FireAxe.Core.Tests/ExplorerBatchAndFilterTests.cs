extern alias Gui;

using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using ReactiveUI.Avalonia;
using Xunit;
using System.Globalization;
using System.Reflection;
using System.Reactive.Disposables;
using System.Xml.Linq;
using Texts = Gui::FireAxe.Resources.Texts;
using GuiViews = Gui::FireAxe.Views;
using Explorer = Gui::FireAxe.ViewModels.AddonNodeExplorerViewModel;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public sealed class ExplorerBatchAndFilterTests
{
    private static AddonRoot Root() => new()
    {
        TaskScheduler = TaskScheduler.Default,
        DownloadService = new FakeDownloadService(),
        HttpClient = new HttpClient(new StubHttpMessageHandler())
    };

    [Fact]
    public async Task SearchCombinesFlagsOnOneDescendantAndPreservesGroups()
    {
        await using var root = Root();
        using var block = root.BlockAutoCheck();
        var group = AddonNode.Create<AddonGroup>(root);
        var child = AddonNode.Create<AddonGroup>(root, group);
        var mod = AddonNode.Create<WorkshopVpkAddon>(root, child);
        var local = AddonNode.Create<LocalVpkAddon>(root, child);
        var reference = AddonNode.Create<RefAddonNode>(root);
        mod.IsEnabled = true;
        local.IsEnabled = false;
        mod.AddProblem(new AddonUpdateAvailableProblem(mod, 42));
        local.AddProblem(new VpkAddonConflictProblem(local));

        async Task<List<AddonNode>> Find(AddonNodeSearchOptions options)
        {
            List<AddonNode> results = [];
            await AddonNodeSearchUtils.SearchAsync(root.Nodes, "", options, results.Add, default);
            return results;
        }

        Assert.Equal(root.Nodes, await Find(new()));
        Assert.Equal([reference], await Find(new() { KindFilter = AddonNodeKindFilter.Reference }));
        Assert.Equal([group], await Find(new() { KindFilter = AddonNodeKindFilter.Group }));
        Assert.Equal([local], await Find(new()
        {
            IsFlatten = true, EnableFilter = AddonEnableFilter.Disabled, KindFilter = AddonNodeKindFilter.Local,
            StatusFilter = AddonStatusFilter.HasVpkConflict
        }));
        var filters = new AddonNodeSearchOptions
        {
            KindFilter = AddonNodeKindFilter.Workshop, EnableFilter = AddonEnableFilter.Enabled,
            StatusFilter = AddonStatusFilter.HasProblems | AddonStatusFilter.HasUpdateAvailable | AddonStatusFilter.HasVpkConflict
        };
        Assert.Empty(await Find(filters));
        mod.AddProblem(new VpkAddonConflictProblem(mod));
        Assert.Equal([group], await Find(filters));
        mod.IsEnabled = false;
        Assert.Empty(await Find(filters));
    }

    [Fact]
    public void ExplorerFiltersWithoutTextAndBatchUsesLiveSelection()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
                _ = typeof(Explorer).Assembly.GetName();
                Application.Current!.Styles.Add(new Semi.Avalonia.SemiTheme());
                Application.Current.Styles.Add(new Ursa.Themes.Semi.UrsaSemiTheme());
                Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude((Uri?)null)
                {
                    Source = new Uri("avares://FireAxe/Assets/CommonResources.axaml")
                });
                CheckQuickFilterFlatten();
                ExerciseExplorer();
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        failure?.Throw();
    }

    private static void WaitFor(Func<bool> done)
    {
        var timeout = DateTime.UtcNow.AddSeconds(4);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < timeout);
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    private static void CheckLayout(Explorer explorer)
    {
        var view = new Gui::FireAxe.Views.AddonNodeExplorerView { DataContext = explorer };
        var host = new Window { Content = view, Width = 900, Height = 560 };
        var grid = view.FindControl<Grid>("rootGrid")!;
        var size = new Size(900, 560);
        host.Measure(size);
        host.Arrange(new Rect(size));
        host.UpdateLayout();
        grid.ColumnDefinitions[2].MaxWidth = 360;
        grid.ColumnDefinitions[2].Width = new GridLength(360);
        view.Measure(size);
        view.Arrange(new Rect(size));
        Assert.Equal(size, view.Bounds.Size);
        var panel = view.GetVisualDescendants().OfType<Gui::FireAxe.Views.AddonBatchSelectionView>().Single();
        Assert.InRange(panel.Bounds.Width, 350, 360);
        Assert.True(panel.Bounds.Height > 0);
        var bar = grid.Children.OfType<Grid>().Single(control => Grid.GetRow(control) == 2);
        CheckQuickFilter(view, explorer, bar);
        CheckMenuIcons(view);
        var chips = bar.Children.OfType<WrapPanel>().Single();
        Assert.Equal(6, chips.Children.Count);
        Assert.True(chips.Bounds.Right <= bar.Children[1].Bounds.X);
        Assert.All(chips.Children, chip => Assert.InRange(chip.Bounds.Right, 1, chips.Bounds.Width));
        var list = view.FindControl<Border>("nodesContainerBorder")!;
        Assert.True(list.Bounds.Y > view.FindControl<DockPanel>("listToolbar")!.Bounds.Bottom);
        var buttons = panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible).ToArray();
        Assert.True(buttons.Length >= 10);
        Assert.Contains(buttons, b => b.Content as string == Gui::FireAxe.Resources.Texts.ConflictIgnoreAddon && b.Bounds.Width > 0);
        Assert.Contains(buttons, b => b.Content as string == Gui::FireAxe.Resources.Texts.ConflictIgnoreRestore && b.Bounds.Width > 0);
        foreach (var button in buttons)
        {
            var start = button.TranslatePoint(default, panel);
            Assert.NotNull(start);
            Assert.True(start.Value.X >= 0);
            Assert.InRange(start.Value.X + button.Bounds.Width, 0, panel.Bounds.Width);
            foreach (var label in button.GetVisualDescendants().OfType<TextBlock>())
            {
                Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(label.TextLayout.Width <= label.Bounds.Width + 1, label.Text);
            }
        }
        view.DataContext = null;
        host.Content = null;
        host.Close();
    }

    private static void CheckQuickFilter(GuiViews.AddonNodeExplorerView view, Explorer explorer, Grid bar)
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Join(temp.Path, "Settings.json"), "{}");
        using var settings = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.True(settings.ShowQuickFilterBar);
        Assert.True(explorer.IsQuickFilterBarVisible);
        Assert.True(bar.IsVisible);
        using var subscriptions = new CompositeDisposable();
        typeof(Gui::FireAxe.ViewModels.MainWindowViewModel)
            .GetMethod("BindQuickFilterBar", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [settings, explorer, subscriptions]);
        var options = view.FindControl<Border>("searchOptionsControl")!;
        var toggle = options.GetLogicalDescendants().OfType<CheckBox>()
            .Single(c => Grid.GetRow(c) == 4 && c.Parent is Grid { RowDefinitions.Count: 8 });
        settings.RequestSave = false;
        toggle.IsChecked = false;
        Assert.False(bar.IsVisible);
        Assert.False(settings.ShowQuickFilterBar);
        Assert.True(settings.RequestSave);
        Assert.True(settings.TrySave());
        using var reloaded = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.False(reloaded.ShowQuickFilterBar);
        settings.ShowQuickFilterBar = true;
        Assert.True(bar.IsVisible);
        Assert.True(toggle.IsChecked);
    }

    private static void CheckMenuIcons(GuiViews.AddonNodeExplorerView view)
    {
        static int CountIcons(ItemsControl menu)
        {
            int count = 0;
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                Assert.NotNull(item.Icon);
                if (item.Icon is PathIcon icon) Assert.NotNull(icon.Data);
                count += 1 + CountIcons(item);
            }
            return count;
        }

        Assert.Equal(26, CountIcons(view.FindControl<Border>("nodesContainerBorder")!.ContextMenu!));
        var downloads = new GuiViews.DownloadItemListView();
        var list = ((Panel)downloads.Content!).Children.OfType<ListBox>().Single();
        Assert.Equal(3, CountIcons(list.ContextMenu!));
        foreach (var key in new[] { "add", "collection", "cut", "move_here", "enable_recursive",
                     "disable_recursive", "delete_forever", "broom", "ignore", "conflict" })
        {
            var geometry = Assert.IsAssignableFrom<Avalonia.Media.Geometry>(view.FindResource("icon_" + key));
            var bounds = geometry.Bounds;
            Assert.InRange(bounds.Width, 1, 24);
            Assert.InRange(bounds.Height, 1, 24);
            Assert.True(bounds.X >= 0 && bounds.Y >= 0 && bounds.Right <= 24 && bounds.Bottom <= 24, key);
        }

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Join(root.FullName, "Directory.Build.props"))) root = root.Parent!;
        var window = XDocument.Load(Path.Join(root.FullName, "FireAxe.GUI", "Views", "ToolsPanel.axaml"));
        var manager = window.Descendants().Single(e => (string?)e.Attribute("Command") == "{Binding OpenIgnoreManagerCommand}");
        var icons = manager.Descendants().Where(e => e.Name.LocalName == "PathIcon").ToArray();
        Assert.Equal(["{StaticResource icon_conflict}", "{StaticResource icon_ignore}"],
            icons.Select(e => (string?)e.Attribute("Data")));
        Assert.NotNull(icons[0].Attribute("Clip"));
    }

    private static void CheckVpkLayout(LocalVpkAddon local)
    {
        var original = Texts.Culture;
        try
        {
            foreach (var language in new[] { "en", "zh-Hans" })
            {
                Texts.Culture = CultureInfo.GetCultureInfo(language);
                var model = new Gui::FireAxe.ViewModels.LocalVpkAddonViewModel(local);
                var view = new GuiViews.AddonNodeView { ViewModel = model };
                var host = new Window { Width = 360, Height = 1800, Content = view };
                var size = new Size(360, 1800);
                host.Measure(size);
                host.Arrange(new Rect(size));
                host.UpdateLayout();
                view.Measure(size);
                view.Arrange(new Rect(size));
                Assert.DoesNotContain(view.GetVisualDescendants().OfType<CheckBox>(),
                    c => c.Content as string == Texts.ConflictIgnoreAddon);
                using var activation = model.Activator.Activate();
                var section = new GuiViews.VpkAddonSectionView { DataContext = model };
                host.Content = section;
                host.Opacity = 0;
                host.ShowInTaskbar = false;
                host.ShowActivated = false;
                host.Show();
                host.Measure(size);
                host.Arrange(new Rect(size));
                host.UpdateLayout();
                section.Measure(size);
                section.Arrange(new Rect(size));
                var stack = (StackPanel)section.Content!;
                var details = stack.Children.OfType<Expander>().Single(e => (e.Header as TextBlock)?.Text == Texts.ConflictingDetails);
                Assert.False(details.IsExpanded);
                var content = Assert.IsType<StackPanel>(details.Content);
                var row = Assert.IsType<DockPanel>(content.Children[0]);
                Assert.IsType<GuiViews.VpkAddonConflictingDetailsView>(content.Children[1]);
                Assert.Equal(Texts.ConflictIgnoreTooltip, ToolTip.GetTip(row));
                var label = row.Children.OfType<TextBlock>().Single();
                var toggle = row.Children.OfType<ToggleSwitch>().Single();
                details.ContentTransition = null;
                details.IsExpanded = true;
                WaitFor(() => row.Bounds.Width > 0);
                section.Measure(size);
                section.Arrange(new Rect(size));
                host.UpdateLayout();
                Assert.InRange(details.Bounds.Right, 1, 360);
                Assert.Equal(Texts.ConflictIgnoreAddon, label.Text);
                Assert.Equal(language == "en" ? "Show Quick Filter Bar" : "显示快捷筛选条", Texts.ShowQuickFilterBar);
                Assert.InRange(row.Bounds.Width, 1, 360);
                Assert.InRange(toggle.Bounds.Width, 1, 360);
                Assert.True(label.Bounds.Right <= toggle.Bounds.Left && toggle.Bounds.Right <= row.Bounds.Width);
                Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.InRange(label.TextLayout.Width, 1, label.Bounds.Width + 1);
                toggle.IsChecked = true;
                Assert.True(local.IsConflictCheckIgnored);
                local.IsConflictCheckIgnored = false;
                Assert.False(toggle.IsChecked);
                host.Content = null;
                host.Close();
            }
        }
        finally { Texts.Culture = original; }
    }

    private static void CheckQuickFilterFlatten()
    {
        var root = Root();
        using var block = root.BlockAutoCheck();
        var group = AddonNode.Create<AddonGroup>(root);
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root, group);
        var local = AddonNode.Create<LocalVpkAddon>(root, group);
        local.AddProblem(new VpkAddonConflictProblem(local));
        workshop.IsEnabled = true;
        local.IsEnabled = false;
        using var explorer = new Explorer(root);
        explorer.Refresh();
        var updates = 0;
        explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Explorer.SearchOptions)) updates++;
        };

        void CheckResults(bool flattened, AddonNode expected)
        {
            Assert.Equal(flattened, explorer.IsSearchFlatten);
            Assert.Equal(flattened, explorer.SearchOptions.IsFlatten);
            WaitFor(() => !explorer.IsSearching);
            Assert.Equal([expected], explorer.CurrentNodes);
        }

        CheckResults(false, group);
        explorer.WorkshopOnly = true;
        CheckResults(true, workshop);
        Assert.Equal(1, updates);
        explorer.LocalOnly = true;
        CheckResults(true, local);
        Assert.Equal(2, updates);
        explorer.LocalOnly = false;
        CheckResults(false, group);
        explorer.ConflictsOnly = true;
        CheckResults(true, local);
        explorer.ClearSearchAndFilter();
        CheckResults(false, group);
        explorer.EnabledOnly = true;
        CheckResults(true, workshop);
        explorer.IsSearchFlatten = false;
        explorer.EnabledOnly = false;
        CheckResults(false, group);
        explorer.IsSearchFlatten = true;
        explorer.WorkshopOnly = true;
        explorer.WorkshopOnly = false;
        Assert.True(explorer.IsSearchFlatten);
        WaitFor(() => !explorer.IsSearching);
        explorer.Dispose();
        root.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void ExerciseExplorer()
    {
        var root = Root();
        using var block = root.BlockAutoCheck();
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root);
        var local = AddonNode.Create<LocalVpkAddon>(root);
        var group = AddonNode.Create<AddonGroup>(root);
        using var temp = new TempDirectory();
        root.DirectoryPath = temp.Path;
        CheckVpkLayout(local);
        workshop.IsEnabled = true;
        local.IsEnabled = group.IsEnabled = false;
        workshop.AddProblem(new VpkAddonConflictProblem(workshop));
        typeof(AddonNode).GetProperty(nameof(AddonNode.FileSize))!.SetValue(local, 512L);
        using var explorer = new Explorer(root);
        explorer.Refresh();
        explorer.ConflictsOnly = true;
        WaitFor(() => !explorer.IsSearching);
        Assert.Equal("", explorer.SearchText);
        Assert.Equal([workshop], explorer.CurrentNodes);
        Assert.Contains("1", explorer.ResultCount);
        Assert.Contains("2", explorer.ResultCount);
        Assert.True(explorer.IsSearchFlatten);
        explorer.WorkshopOnly = true;
        WaitFor(() => !explorer.IsSearching);
        Assert.Contains("2", explorer.ResultCount);
        explorer.LocalOnly = true;
        Assert.False(explorer.WorkshopOnly);
        Assert.Equal(AddonNodeKindFilter.Local, explorer.KindFilter);
        explorer.IsSearchFlatten = false;

        void Activate()
        {
            explorer.SearchText = "hidden";
            explorer.IsFilterEnabled = true;
            explorer.EnabledOnly = explorer.WorkshopOnly = explorer.ProblemsOnly = true;
        }
        void AssertClear()
        {
            Assert.Equal("", explorer.SearchText);
            Assert.False(explorer.IsFilterEnabled);
            Assert.False(explorer.SearchOptions.HasFilters);
            Assert.Equal(3, explorer.CurrentNodes.Count);
        }

        Activate();
        explorer.ClearSearchAndFilter();
        AssertClear();
        Activate();
        explorer.IsSearchFlatten = true;
        explorer.JumpToNode(local);
        AssertClear();
        Assert.Equal(local, explorer.SelectedNode);
        Assert.False(explorer.IsSearchFlatten);

        local.AddTag("partial");
        explorer.SelectNodes([local, workshop, group]);
        var batch = explorer.Batch;
        WaitFor(() => batch.GroupCount == 1);
        Assert.Equal(1, batch.LocalCount);
        Assert.Equal(1, batch.WorkshopCount);
        Assert.Equal(1, batch.EnabledCount);
        Assert.Equal(512, batch.KnownBytes);
        root.RequestSave = false;
        batch.PriorityText = "-3";
        batch.ApplyPriority();
        Assert.True(root.RequestSave);
        Assert.All(explorer.SelectedNodes, n => Assert.Equal(-3, n.Priority));
        batch.Increase();
        Assert.Equal(-2, local.Priority);
        batch.Decrease();
        batch.PriorityText = "1.5";
        batch.ApplyPriority();
        Assert.Equal(-3, local.Priority);
        Assert.False(Assert.Single(batch.Tags).Shared);
        batch.Tags.Single().Toggle();
        Assert.True(Assert.Single(batch.Tags).Shared);
        batch.Tags.Single().Toggle();
        Assert.Empty(batch.Tags);
        batch.TagText = "new";
        batch.AddTag();
        Assert.Contains("new", root.CustomTags);
        Assert.All(explorer.SelectedNodes, n => Assert.True(n.ContainsTag("new")));
        var child = AddonNode.Create<LocalVpkAddon>(root, group);
        var source = AddonNode.Create<WorkshopVpkAddon>(root);
        var reference = Assert.IsType<RefAddonNode>(Assert.Single(RefAddonNode.CreateBasedOn([source], null)));
        explorer.SelectNodes([local, workshop, group, reference]);
        WaitFor(() => batch.ReferenceCount == 1 && batch.HasVpkAddons);
        Assert.True(batch.CanIgnoreConflictCheck);
        Assert.False(batch.CanRestoreConflictCheck);
        batch.IgnoreConflictCheck();
        Assert.True(local.IsConflictCheckIgnored);
        Assert.True(workshop.IsConflictCheckIgnored);
        Assert.False(child.IsConflictCheckIgnored);
        Assert.False(source.IsConflictCheckIgnored);
        Assert.Same(source, reference.ActualSourceAddon);
        Assert.False(batch.CanIgnoreConflictCheck);
        Assert.True(batch.CanRestoreConflictCheck);
        CheckLayout(explorer);
        child.IsConflictCheckIgnored = source.IsConflictCheckIgnored = true;
        batch.RestoreConflictCheck();
        Assert.False(local.IsConflictCheckIgnored);
        Assert.False(workshop.IsConflictCheckIgnored);
        Assert.True(child.IsConflictCheckIgnored);
        Assert.True(source.IsConflictCheckIgnored);
        explorer.SelectNodes([group, reference]);
        batch.RestoreConflictCheck();
        WaitFor(() => !batch.HasVpkAddons);
        Assert.True(child.IsConflictCheckIgnored);
        Assert.True(source.IsConflictCheckIgnored);

        explorer.SelectNodes([local, group]);
        WaitFor(() => batch.LocalCount == 1);
        batch.Increase();
        Assert.Equal(-3, workshop.Priority);
        local.DestroyAsync().GetAwaiter().GetResult();
        WaitFor(() => batch.LocalCount == 0);
        Assert.Equal([group], explorer.SelectedNodes);
        Assert.Equal(0, batch.KnownBytes);
        explorer.SelectNodes([workshop, group]);
        WaitFor(() => batch.WorkshopCount == 1);
        CheckLayout(explorer);
        explorer.Dispose();
        root.DisposeAsync().AsTask().GetAwaiter().GetResult();
        root.HttpClient.Dispose();
    }
}

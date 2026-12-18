extern alias Gui;

using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Markup.Xaml.Styling;
using ReactiveUI.Avalonia;
using Xunit;
using Explorer = Gui::FireAxe.ViewModels.AddonNodeExplorerViewModel;

namespace FireAxe.Core.Tests;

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

    private static void ExerciseExplorer()
    {
        var root = Root();
        using var block = root.BlockAutoCheck();
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root);
        var local = AddonNode.Create<LocalVpkAddon>(root);
        var group = AddonNode.Create<AddonGroup>(root);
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
        Assert.Contains("3", explorer.ResultCount);
        explorer.IsSearchFlatten = true;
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

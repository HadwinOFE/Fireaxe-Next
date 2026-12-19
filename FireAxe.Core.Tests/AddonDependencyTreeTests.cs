extern alias Gui;

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using ReactiveUI;
using JumpMessage = Gui::FireAxe.AddonNodeJumpMessage;
using Row = Gui::FireAxe.ViewModels.AddonDependencyTreeViewModel.Row;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReactiveUI.Avalonia;
using Xunit;
using Xunit.Abstractions;
using Texts = Gui::FireAxe.Resources.Texts;
using GuiViews = Gui::FireAxe.Views;
using Models = Gui::FireAxe.ViewModels;
using Graph = FireAxe.AddonDependencyGraph;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public sealed class AddonDependencyTreeTests(ITestOutputHelper output)
{
    private sealed class Settings : IAddonRootParentSettings
    {
        public bool IsAutoEnableDependenciesOnCheck { get; set; }
        public bool IsAutoUpdateWorkshopItem => false;
        public bool IsAutoDownloadOnCheck => false;
        public string SteamApiKey => "";
        public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings => VpkAddonConflictCheckSettings.Default;
    }

    private static AddonRoot Root() => new()
    {
        TaskScheduler = TaskScheduler.Default,
        DownloadService = new FakeDownloadService(),
        HttpClient = new HttpClient(new StubHttpMessageHandler())
    };

    private static AddonGroup Mod(AddonRoot root, string name, bool enabled = false, AddonGroup? parent = null)
    {
        var node = AddonNode.Create<AddonGroup>(root, parent);
        node.Name = name;
        node.IsEnabled = enabled;
        return node;
    }

    [Fact]
    public async Task IndexAndActiveChainRespectParentAndSwitch()
    {
        await using var root = Root();
        using var block = root.BlockAutoCheck();
        var a = Mod(root, "A", true);
        var b = Mod(root, "B");
        var c = Mod(root, "C");
        var d = Mod(root, "D", true, Mod(root, "Disabled"));
        a.AddDependentAddon(b.Id);
        b.AddDependentAddon(c.Id);
        d.AddDependentAddon(c.Id);
        var graph = Graph.Build(root);
        Assert.Same(b, Assert.Single(graph.Dependencies(a.Id)).Dependency);
        Assert.Equal([d, b], graph.Dependents(c.Id).Select(e => e.Dependent));
        Assert.Same(a, Assert.Single(graph.ActiveEnablingChain(c.Id)));
        Assert.False(graph.IsActive(graph.Dependents(c.Id).First()));
        root.ParentSettings = new Settings();
        Assert.Empty(Graph.Build(root).ActiveEnablingChain(c.Id));
    }

    [Fact]
    public async Task PendingSubtreeIsExcludedUntilUndo()
    {
        using var temp = new TempDirectory();
        await using var root = Root();
        root.DirectoryPath = temp.Path;
        using var block = root.BlockAutoCheck();
        var group = Mod(root, "Group", true);
        var child = Mod(root, "Child", true, group);
        var other = Mod(root, "Other");
        child.AddDependentAddon(other.Id);
        other.AddDependentAddon(child.Id);
        var batch = root.Deletions.Begin([group], DeletionMode.Permanent)!;
        var graph = Graph.Build(root);
        Assert.Empty(graph.Dependents(other.Id));
        Assert.Null(Assert.Single(graph.Dependencies(other.Id)).Dependency);
        Assert.True(batch.Undo());
        Assert.True((await batch.Completion).Undone);
        Assert.Empty(Graph.FindDanglingDependencies(root));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task CyclesStopInBothDirections(int length)
    {
        await using var root = Root();
        using var block = root.BlockAutoCheck();
        var nodes = Enumerable.Range(0, length).Select(i => Mod(root, $"M{i}")).ToArray();
        for (int i = 0; i < length; i++) nodes[i].AddDependentAddon(nodes[(i + 1) % length].Id);
        var graph = Graph.Build(root);
        foreach (var reverse in new[] { true, false })
        {
            var row = graph.Tree(nodes[0].Id, reverse);
            for (int i = 0; i < length; i++)
            {
                Assert.False(row.IsCycle);
                row = Assert.Single(row.Children);
            }
            Assert.True(row.IsCycle);
            Assert.Empty(row.Children);
        }
    }

    private static RefAddonNode Reference(AddonNode source)
    {
        var node = AddonNode.Create<RefAddonNode>(source.Root);
        node.SourceAddonId = source.Id;
        node.CheckDependenciesSync();
        return node;
    }

    [Fact]
    public async Task SyncedReferencesCanBeDetachedOrUpdatedAtSource()
    {
        using var temp = new TempDirectory();
        await using var root = Root();
        root.DirectoryPath = temp.Path;
        using var block = root.BlockAutoCheck();
        var source = Mod(root, "Source");
        var id = Mod(root, "Required").Id;
        source.AddDependentAddon(id);
        var first = Reference(source);
        var second = Reference(first);
        var local = Reference(source);
        Assert.Same(source, Assert.Single(Graph.Build(root).Dependencies(second.Id)).SyncSourceAddon);
        Graph.UnlinkDependency(local, id, DependencyUnlinkMode.DisableRefSyncAndRemove);
        local.Check();
        Assert.False(local.IsDependenciesSyncEnabled);
        Assert.Empty(local.DependentAddonIds);
        Assert.True(source.ContainsDependentAddon(id));
        Graph.UnlinkDependency(second, id, DependencyUnlinkMode.RemoveFromSource);
        foreach (var node in new AddonNode[] { source, first, second })
        {
            Assert.Empty(node.DependentAddonIds);
            node.Check();
            Assert.Empty(node.DependentAddonIds);
        }
    }

    [Fact]
    public async Task CleanupRemovesAllCopiesButKeepsExistingLinks()
    {
        using var temp = new TempDirectory();
        await using var root = Root();
        root.DirectoryPath = temp.Path;
        using var block = root.BlockAutoCheck();
        var source = Mod(root, "Source");
        var id = Mod(root, "Required").Id;
        source.AddDependentAddon(id);
        source.AddDependentAddon(Guid.NewGuid());
        var reference = Reference(source);
        Assert.Equal(2, Graph.FindDanglingDependencies(root).Count);
        Assert.Equal((2, 2), Graph.CleanupDanglingDependencies(root));
        reference.Check();
        Assert.Equal(id, Assert.Single(reference.DependentAddonIds));
        Assert.Empty(Graph.FindDanglingDependencies(root));
    }

    [Fact]
    public async Task ManualFixStillWorksWhenAutoEnableIsOff()
    {
        await using var root = Root();
        using var block = root.BlockAutoCheck();
        var a = Mod(root, "A", true);
        var b = Mod(root, "B");
        a.AddDependentAddon(b.Id);
        a.CheckDependencies();
        Assert.True(b.IsEnabled);
        root.ParentSettings = new Settings();
        b.IsEnabled = false;
        a.CheckDependencies();
        Assert.False(b.IsEnabled);
        var problem = Assert.Single(a.Problems.OfType<AddonDependencyProblem>());
        Assert.True(problem.CanAutomaticallyFix);
        Assert.True(problem.TryAutomaticallyFix());
        Assert.True(b.IsEnabled);
        Assert.False(problem.IsValid);
        Assert.Empty(a.Problems.OfType<AddonDependencyProblem>());
    }

    [Fact]
    public void LegacySettingsAndRoundTrip()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Join(temp.Path, "Settings.json"), "{}");
        using var settings = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.True(settings.IsAutoEnableDependenciesOnCheck);
        settings.RequestSave = false;
        settings.IsAutoEnableDependenciesOnCheck = false;
        Assert.True(settings.RequestSave);
        Assert.True(settings.TrySave());
        using var loaded = DocumentDirectoryMigrationTests.Open(temp.Path);
        Assert.False(loaded.IsAutoEnableDependenciesOnCheck);
    }

    [Fact]
    public void ToolResourcesAreCompleteInBothLanguages()
    {
        string[] required =
        [
            nameof(Texts.ToolHelpProblemList), nameof(Texts.ToolHelpTagManager),
            nameof(Texts.ToolHelpDownloadList), nameof(Texts.ToolHelpIgnoredWorkshopUpdates),
            nameof(Texts.ToolHelpVpkConflictIgnoreManager), nameof(Texts.ToolHelpVpkConflictList),
            nameof(Texts.ToolHelpDependencyTree), nameof(Texts.ToolHelpWorkshopVpkFinder),
            nameof(Texts.ToolHelpFileCleaner), nameof(Texts.ToolHelpAddonNameAutoSetter),
            nameof(Texts.ToolHelpFileNameFixer), nameof(Texts.ToolEmptyProblemList),
            nameof(Texts.ToolEmptyTagManager), nameof(Texts.ToolEmptyDownloadList),
            nameof(Texts.ToolEmptyVpkConflictList), nameof(Texts.ToolEmptyConflictIgnoreMods),
            nameof(Texts.ToolEmptyConflictIgnoreRules), nameof(Texts.ToolEmptyWorkshopVpkFinder),
            nameof(Texts.ToolEmptyFileCleaner), nameof(Texts.ToolEmptyAddonNameAutoSetter),
            nameof(Texts.ToolEmptyFileNameFixer), nameof(Texts.ToolLocateThumbnailHint),
        ];
        var properties = typeof(Texts).GetProperties(BindingFlags.Static | BindingFlags.Public)
            .Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).Order().ToArray();
        foreach (var culture in new[] { CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("zh-Hans") })
        {
            // Disable fallback so an absent translation cannot be masked by English.
            var set = Texts.ResourceManager.GetResourceSet(culture, true, false)!;
            Assert.Equal(properties, set.Cast<DictionaryEntry>().Select(entry => (string)entry.Key).Order());
            foreach (var key in required)
                Assert.False(string.IsNullOrWhiteSpace(set.GetString(key)), $"{culture.Name} {key}");
            Assert.Equal(culture == CultureInfo.InvariantCulture ? "Click thumbnail to locate mod" : "点击预览图定位此模组",
                set.GetString(nameof(Texts.ToolLocateThumbnailHint)));
        }
    }

    [Fact]
    public async Task FiltersPreserveOnlyMatchingLinksAndRefreshStatesInPlace()
    {
        await using var root = Root();
        using var block = root.BlockAutoCheck();
        var a = Mod(root, "A", true);
        var b = Mod(root, "B");
        var c = Mod(root, "Search target");
        a.AddDependentAddon(b.Id);
        b.AddDependentAddon(c.Id);
        b.AddDependentAddon(Guid.NewGuid());
        var tree = new Models.AddonDependencyTreeViewModel(root) { Filter = 2 };
        var rows = tree.VisibleRows;
        var missing = Assert.Single(rows);
        Assert.True(missing.IsMissing);
        tree.Expand(missing);
        tree.Expand(rows[1]);
        Assert.Equal([null, b, a], rows.Select(row => row.Addon));
        var user = rows[1];
        user.Toggle();
        Assert.Same(rows, tree.VisibleRows);
        Assert.Same(user, rows[1]);
        Assert.True(user.IsEnabledState);
        tree.ToggleExpand(missing);
        Assert.Same(missing, Assert.Single(rows));

        tree.Direction = 1;
        Assert.Equal(1, tree.VisibleRows.Single(row => row.Addon == b).ChildCount);
        tree.Filter = 0;
        tree.Search = c.Name;
        Assert.Equal(1, tree.VisibleRows.Single(row => row.Addon == b).ChildCount);
        tree.ClearSearch();
        tree.Filter = 1;
        rows = tree.VisibleRows;
        var first = rows.Single(row => row.Addon == a);
        tree.Expand(first);
        var second = rows.Single(row => row.Parent == first);
        second.Toggle();
        Assert.Same(rows, tree.VisibleRows);
        Assert.Same(second, rows[rows.IndexOf(first) + 1]);
        Assert.True(second.IsDisabledState);
        first.Toggle();
        Assert.Empty(tree.VisibleRows);
    }

    private sealed class ViewContext(string location) : AssemblyLoadContext("DependencyViews", isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(location);
        protected override Assembly? Load(AssemblyName name) =>
            _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
    }

    [Fact]
    public void DependencyViewsOnSta()
    {
        // AppBuilder can start only once. Isolate Avalonia from the explorer STA fixture.
        var assembly = typeof(AddonDependencyTreeTests).Assembly;
        var context = new ViewContext(assembly.Location);
        ExceptionDispatchInfo? failure = null;
        int realized = 0;
        var thread = new Thread(() =>
        {
            try
            {
                realized = (int)context.LoadFromAssemblyPath(assembly.Location).GetType(typeof(AddonDependencyTreeTests).FullName!)!
                    .GetMethod(nameof(Render), BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex.InnerException ?? ex); }
        });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(25)));
        context.Unload();
        failure?.Throw();
        output.WriteLine($"500 roots at 940 × 660: {realized} realized ListBoxItem containers.");
    }

    private static int Render()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        var gui = typeof(Models.AddonDependencyTreeViewModel).Assembly;
        Application.Current!.Styles.Add(new Semi.Avalonia.SemiTheme());
        Application.Current.Styles.Add(new Ursa.Themes.Semi.UrsaSemiTheme());
        // Resolve the compiled dictionary in this load context, not the default test host.
        var load = gui.GetType("CompiledAvaloniaXaml.!XamlLoader")!.GetMethod("TryLoad", [typeof(string)])!;
        Application.Current.Resources.MergedDictionaries.Add((IResourceDictionary)load.Invoke(null,
            ["avares://FireAxe/Assets/CommonResources.axaml"])!);
        using var temp = new TempDirectory();
        var root = Root();
        root.DirectoryPath = temp.Path;
        using var block = root.BlockAutoCheck();
        var a = Mod(root, "Alpha", true);
        var b = Mod(root, "Beta");
        var c = Mod(root, "Gamma");
        b.AddDependentAddon(c.Id);
        foreach (var language in new[] { "zh-Hans", "en" })
        {
            Texts.Culture = CultureInfo.GetCultureInfo(language);
            a.IsEnabled = true;
            a.AddDependentAddon(b.Id);
            var model = new Models.AddonNodeDependenciesViewModel(b);
            using var activation = model.Activator.Activate();
            var panel = new GuiViews.AddonNodeDependenciesView { DataContext = model, Width = 360 };
            var host = new Window { Content = panel, Width = 360, Height = 600 };
            Layout(host);
            Assert.Equal(360, panel.Bounds.Width);
            var labels = panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsVisible).ToArray();
            Assert.Contains(labels, t => t.Text == Texts.DependencyForward);
            Assert.Contains(labels, t => t.Text == Texts.DependencyReverse);
            foreach (var label in labels.Where(t => t.Bounds.Width > 0))
            {
                Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(label.TextLayout.Width <= label.Bounds.Width + 1, $"{label.Text} {label.TextLayout.Width} {label.Bounds}");
                Assert.True(label.TranslatePoint(default, panel)!.Value.X + label.Bounds.Width <= panel.Bounds.Width + 1, $"{label.Text} {label.Bounds} {panel.Bounds}");
            }
            Assert.Equal(string.Format(Texts.DependencyCounts, 1, 1), model.HeaderText);
            var buttons = panel.GetVisualDescendants().OfType<Button>().ToArray();
            var disable = buttons.Single(x => x.Content as string == Texts.Disable);
            Assert.True(disable.IsEnabled);
            disable.Command!.Execute(null);
            Assert.False(a.IsEnabled);
            buttons.Single(x => x.Content as string == Texts.DependencyUnlink).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Format(Texts.DependencyCounts, 1, 0), model.HeaderText);
            host.Content = null;
            host.Close();
        }

        foreach (var language in new[] { "zh-Hans", "en" })
        {
            Texts.Culture = CultureInfo.GetCultureInfo(language);
            foreach (var width in new[] { 760, 940 }) CheckTreeLayout(width);
        }

        a.IsEnabled = true;
        a.AddDependentAddon(b.Id);
        var tree = new Models.AddonDependencyTreeViewModel(root);
        var window = new GuiViews.AddonDependencyTreeWindow
        {
            DataContext = tree, ShowInTaskbar = false, ShowActivated = false, Opacity = 0
        };
        window.Show();
        Layout(window);
        tree.Filter = 1;
        Assert.Equal(2, tree.VisibleRows.Count);
        tree.Filter = 2;
        Assert.Empty(tree.VisibleRows);
        c.AddDependentAddon(a.Id);
        c.AddDependentAddon(Guid.NewGuid());
        tree.Refresh();
        Assert.Equal(4, tree.VisibleRows.Count);
        Assert.True(tree.CanClean);
        tree.Direction = 1;
        Assert.Equal(3, tree.VisibleRows.Count);
        tree.Search = "no such mod";
        Assert.Empty(tree.VisibleRows);
        Graph.CleanupDanglingDependencies(root);
        c.RemoveDependentAddon(a.Id);
        tree.Focus(b);
        Assert.False(tree.CanClean);
        foreach (int direction in new[] { 0, 1 })
        {
            tree.Direction = direction;
            tree.Search = direction == 0 ? "Alpha" : "Gamma";
            Layout(window);
            window.UpdateLayout();
            Assert.Equal(2, tree.VisibleRows.Count);
            var child = tree.VisibleRows[1];
            Assert.Same(tree.VisibleRows[0], child.Parent);
            Assert.Same(direction == 0 ? a : c, child.Addon);
            var items = window.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
            Assert.Contains(items, i => i.DataContext == child);
            var button = window.GetVisualDescendants().OfType<Button>()
                .Single(x => x.DataContext == child && AutomationProperties.GetName(x) == Texts.DependencyUnlink);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(child.Link!.Dependent.ContainsDependentAddon(child.Link.DependencyId));
            if (direction == 0) Assert.True(b.ContainsDependentAddon(c.Id));
        }
        tree.ClearFocus();
        Layout(window);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
            x => x.IsEffectivelyVisible && x.Text == Texts.DependencyLibraryEmpty);
        Assert.False(tree.HasFocus);
        Assert.Empty(tree.VisibleRows);
        window.Close();
        root.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return CheckVirtualization();
    }

    private static int CheckVirtualization()
    {
        var root = Root();
        using var block = root.BlockAutoCheck();
        var mods = Enumerable.Range(0, 500).Select(i => Mod(root, $"Mod {i:D3}")).ToArray();
        for (int i = 0; i < mods.Length; i++)
            mods[i].AddDependentAddon(mods[(i + 1) % mods.Length].Id);

        var tree = new Models.AddonDependencyTreeViewModel(root);
        var window = new GuiViews.AddonDependencyTreeWindow
        {
            DataContext = tree, Width = 940, Height = 660, ShowInTaskbar = false, ShowActivated = false, Opacity = 0
        };
        window.Show();
        Layout(window);
        var view = window.FindControl<ListBox>("rows")!;
        var rows = tree.VisibleRows;
        Assert.Equal(500, rows.Count);
        Assert.IsType<VirtualizingStackPanel>(view.ItemsPanelRoot);
        var realized = view.GetVisualDescendants().OfType<ListBoxItem>().Count();
        Assert.InRange(realized, 1, 59);
        var created = typeof(Row).GetProperty("AreChildrenCreated", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var preview = typeof(Row).GetField("_preview", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.All(rows, row =>
        {
            Assert.Equal(0, row.Depth);
            Assert.Equal(1, row.ChildCount);
            Assert.False(row.IsExpanded);
            Assert.False((bool)created.GetValue(row)!);
        });
        Assert.InRange(rows.Count(row => preview.GetValue(row) != null), 1, 59);

        var first = rows[0];
        var next = rows[1];
        var summary = tree.Summary;
        view.SelectedIndex = 0;
        Press(view, Key.Right);
        Assert.Same(rows, tree.VisibleRows);
        Assert.Equal(501, rows.Count);
        Assert.Equal(summary, tree.Summary);
        Assert.True(first.IsExpanded);
        Assert.True((bool)created.GetValue(first)!);
        var child = rows[1];
        Assert.Equal(1, child.Depth);
        Assert.Equal(new Thickness(22, 0, 0, 0), child.IndentMargin);
        Assert.True(child.ShowGuide);
        Assert.Same(first, child.Parent);
        Assert.Same(next, rows[2]);
        Assert.False((bool)created.GetValue(child)!);
        Press(view, Key.Right);
        Assert.Same(child, view.SelectedItem);
        Press(view, Key.Left);
        Assert.Same(first, view.SelectedItem);
        tree.Expand(child);
        Assert.Equal(2, rows[2].Depth);
        Press(view, Key.Left);
        Assert.False(first.IsExpanded);
        Assert.Equal(500, rows.Count);
        Assert.Same(next, rows[1]);
        Assert.Same(first, view.SelectedItem);
        Layout(window);
        var arrow = view.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.DataContext == first);
        Assert.NotNull(((PathIcon)arrow.Content!).Data);
        arrow.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        Assert.True(first.IsExpanded);
        Assert.Equal(501, rows.Count);
        arrow.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        Assert.Equal(500, rows.Count);
        view.ScrollIntoView(rows.Count - 1);
        Layout(window);
        Assert.NotNull(view.ContainerFromIndex(rows.Count - 1));
        Assert.InRange(view.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 59);
        Assert.InRange(rows.Count(row => preview.GetValue(row) != null), 1, 59);
        CheckHeader(window);
        window.Close();
        root.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return realized;
    }

    private static void Press(Control target, Key key)
    {
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
        target.RaiseEvent(args);
        Assert.True(args.Handled);
    }

    private static void CheckHeader(Window window)
    {
        var header = window.GetVisualDescendants().OfType<GuiViews.ToolWindowHeader>().Single();
        var badge = header.FindControl<Border>("badge")!;
        var target = header.FindControl<Border>("target")!;
        var tip = header.FindControl<Popup>("tip")!;
        var card = header.FindControl<Border>("card")!;
        Assert.True(badge.IsEffectivelyVisible);
        Assert.Equal(new Size(32, 32), badge.Bounds.Size);
        Assert.NotNull(((PathIcon)badge.Child!).Data);
        Assert.Contains(header.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Texts.DependencyTree);
        Assert.True(target.IsEffectivelyVisible && target.Focusable);
        Assert.Equal(new Size(24, 24), target.Bounds.Size);
        Assert.Equal(new Size(16, 16), header.FindControl<Border>("ring")!.Bounds.Size);
        Assert.Equal(Texts.DependencyTree, AutomationProperties.GetName(target));
        Assert.Equal(Texts.ToolHelpDependencyTree, AutomationProperties.GetHelpText(target));
        Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, tip.Placement);
        var actions = Assert.IsType<StackPanel>(header.RightContent);
        Assert.NotNull(((Button)actions.Children[0]).Command);
        Assert.False(((Button)actions.Children[1]).IsEnabled);

        GuiViews.Motion.Register(() => false, () => false);
        target.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent) { NavigationMethod = NavigationMethod.Tab });
        Layout(window);
        Assert.True(tip.IsOpen);
        Assert.False(card.FindAncestorOfType<OverlayPopupHost>()!.IsHitTestVisible);
        Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Texts.ToolHelpDependencyTree);
        Assert.Equal(Texts.DependencyTree, header.FindControl<TextBlock>("tipTitle")!.Text);
        Press(target, Key.Escape);
        Assert.False(tip.IsOpen);
        target.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent) { NavigationMethod = NavigationMethod.Pointer });
        Assert.False(tip.IsOpen);
        var pointer = new Avalonia.Input.Pointer(1, PointerType.Mouse, true);
        var press = new PointerPressedEventArgs(target, pointer, window, default, 0,
            PointerPointProperties.None, KeyModifiers.None, 1);
        target.RaiseEvent(press);
        Assert.True(press.Handled);
        target.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, target, pointer, window,
            default, 0, PointerPointProperties.None, KeyModifiers.None));
        Assert.False(tip.IsOpen);
        using (var delay = new CancellationTokenSource(TimeSpan.FromMilliseconds(450)))
            Dispatcher.UIThread.MainLoop(delay.Token);
        Assert.True(tip.IsOpen);
        Press(window, Key.Escape);
        Assert.False(tip.IsOpen);
        GuiViews.Motion.Register(() => true, () => true);

        header.Title = new string('W', 180);
        header.HelpTitle = "Help";
        Layout(window);
        Assert.Equal(header.HelpTitle, AutomationProperties.GetName(target));
        Assert.True(target.TranslatePoint(default, header)!.Value.X + target.Bounds.Width <=
            actions.TranslatePoint(default, header)!.Value.X + 1);
        header.HelpText = "  ";
        header.IconData = null;
        Assert.False(target.IsVisible);
        Assert.False(badge.IsVisible);
    }

    private static void CheckTreeLayout(int width)
    {
        var root = Root();
        using var block = root.BlockAutoCheck();
        var a = Mod(root, new string('M', 140), true, Mod(root, "Disabled parent"));
        var b = Mod(root, "Beta");
        var c = Mod(root, new string('W', 140), true, Mod(root, "Parent"));
        a.AddDependentAddon(b.Id);
        b.AddDependentAddon(c.Id);
        b.AddDependentAddon(Guid.NewGuid());
        c.AddDependentAddon(a.Id);
        var tree = new Models.AddonDependencyTreeViewModel(root);
        var window = new GuiViews.AddonDependencyTreeWindow
        {
            DataContext = tree, Width = width, Height = 660, ShowInTaskbar = false, ShowActivated = false, Opacity = 0,
            RequestedThemeVariant = width == 760 ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light
        };
        window.Show();
        Layout(window);
        var empty = window.FindControl<StackPanel>("EmptyState")!;
        Assert.False(empty.IsVisible);
        tree.Search = "no matches";
        Layout(window);
        Assert.True(empty.IsVisible);
        Assert.Contains(empty.GetVisualDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text == Texts.DependencyNoMatches);
        window.GetVisualDescendants().OfType<Button>().Single(x => AutomationProperties.GetName(x) == Texts.ClearSearch)
            .Command!.Execute(null);
        Layout(window);
        Assert.True(string.IsNullOrEmpty(tree.Search));
        Assert.NotEmpty(tree.VisibleRows);
        Assert.False(empty.IsVisible);

        CheckBounds();
        tree.Focus(a);
        tree.Direction = 1;
        var first = tree.VisibleRows[0];
        var second = tree.VisibleRows[1];
        var third = tree.VisibleRows.Single(x => x.Addon == c);
        Assert.True(first.IsExpanded);
        Assert.True(second.IsExpanded);
        Assert.Same(first, second.Parent);
        Assert.Same(second, third.Parent);
        Assert.False(third.IsExpanded);
        third.IsExpanded = true;
        var cycle = tree.VisibleRows.Single(x => x.Parent == third);
        Assert.True(cycle.IsCycle);
        Assert.False(cycle.CanExpand);
        Assert.Equal(3, cycle.Depth);
        Assert.True(third.IsBlockedState);
        Assert.Equal("Parent", third.PathText);
        Layout(window);
        Assert.Equal(width, window.Bounds.Width);
        var controls = window.GetVisualDescendants().OfType<Control>().Where(x => x.IsEffectivelyVisible).ToArray();
        var missing = tree.VisibleRows.Single(x => x.IsMissing);
        Assert.Null(missing.Preview);
        Assert.Contains(controls, x => x.DataContext == missing && x.Classes.Contains("MissingPreview") && x.Bounds.Width == 44);
        Assert.DoesNotContain(controls, x => x.DataContext == missing && x.Classes.Contains("PreviewLocateButton"));
        Assert.Contains(controls, x => x is TextBlock t && t.Text == Texts.DependencyCycle);
        var preview = controls.OfType<Button>().Single(x => x.DataContext == third && x.Classes.Contains("PreviewLocateButton"));
        var thumbnail = Assert.IsType<Models.CompactAddonPreviewViewModel>(third.Preview);
        Assert.Equal(80, thumbnail.ImageDecodingWidth);
        Assert.Same(third.Preview, Assert.Single(preview.GetVisualDescendants().OfType<GuiViews.AddonIconView>()).DataContext);
        var name = controls.OfType<TextBlock>().Single(x => x.DataContext == third && x.Text == c.Name);
        double Left(Control x) => x.TranslatePoint(default, window)!.Value.X;
        Assert.True(name.Bounds.Width > 0 && Left(preview) + preview.Bounds.Width < Left(name));
        var targets = new List<AddonNode>();
        using var subscription = MessageBus.Current.Listen<JumpMessage>().Subscribe(m => targets.Add(m.Target));
        preview.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(c, Assert.Single(targets));
        CheckBounds();
        controls.OfType<Button>().Single(x => x.DataContext == third && AutomationProperties.GetName(x) == Texts.Disable)
            .Command!.Execute(null);
        Assert.False(c.IsEnabled);
        Layout(window);
        Assert.Same(third, tree.VisibleRows.Single(x => x.Addon == c));
        Assert.Same(thumbnail, third.Preview);
        Assert.True(third.IsExpanded);
        Assert.Equal(Texts.DependencyOff, third.StatusText);
        Assert.Equal(Texts.Enable, third.ToggleText);
        var badge = controls.OfType<Border>().Single(x => x.DataContext == third && x.Classes.Contains("StatusBadge"));
        Assert.Contains("status-off", badge.Classes);
        Assert.Equal(Texts.DependencyOff, ((TextBlock)badge.Child!).Text);
        window.GetVisualDescendants().OfType<Button>().Single(x => x.DataContext is Row row && row.Addon == c
            && AutomationProperties.GetName(x) == Texts.Enable).Command!.Execute(null);
        Assert.True(c.IsEnabled);
        Layout(window);
        Assert.Contains("status-blocked", badge.Classes);
        Assert.Equal(Texts.DependencyBlocked, third.StatusText);

        // Exercise the widest combination at depth three: blocked, synced, cycle, both actions.
        var reference = Reference(c);
        b.AddDependentAddon(reference.Id);
        tree.Refresh();
        tree.Expand(tree.VisibleRows.Single(row => row.Addon == reference));
        var synced = tree.VisibleRows.Single(row => row.IsSyncedFromSource);
        Assert.True(synced.IsCycle && synced.IsBlockedState && synced.Depth == 3);
        Layout(window);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
            t => t.DataContext == synced && t.IsEffectivelyVisible && t.Text == Texts.DependencySync);
        CheckBounds();
        window.Close();
        root.DisposeAsync().AsTask().GetAwaiter().GetResult();

        void CheckBounds()
        {
            var view = window.FindControl<ListBox>("rows")!;
            var rows = view.GetVisualDescendants().OfType<Control>()
                .Where(x => x.IsEffectivelyVisible && x.DataContext is Row);
            Assert.Contains(rows, x => x.Classes.Contains("Badge"));
            foreach (var control in rows.Where(x => x is Button or TextBlock || x.Classes.Contains("Badge")))
            {
                Assert.True(Left(control) >= Left(view) && Left(control) + control.Bounds.Width <= Left(view) + view.Bounds.Width,
                    $"{control} {(control as TextBlock)?.Text} at {Left(control)} + {control.Bounds.Width} / {width}");
                if (control is TextBlock label && label.TextTrimming == Avalonia.Media.TextTrimming.None)
                    Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
            }
        }
    }

    private static void Layout(Window window)
    {
        var size = new Size(window.Width, window.Height);
        window.Measure(size);
        window.Arrange(new Rect(size));
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}

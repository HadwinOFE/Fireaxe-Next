extern alias Gui;

using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReactiveUI;
using ReactiveUI.Avalonia;
using Xunit;
using AppSettings = Gui::FireAxe.AppSettings;
using JumpMessage = Gui::FireAxe.AddonNodeJumpMessage;
using Models = Gui::FireAxe.ViewModels;
using Texts = Gui::FireAxe.Resources.Texts;
using GuiViews = Gui::FireAxe.Views;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public sealed class ToolWindowsBatchATests
{
    [Fact]
    public void ToolWindowsRenderAndRespondInBothLanguagesOnSta()
    {
        var type = typeof(ToolWindowsBatchATests);
        // Avalonia's AppBuilder can only start once per load context. Keep this STA
        // independent of the explorer and dependency tree fixtures.
        var context = new IsolatedAvaloniaLoadContext("ToolWindowsA", type.Assembly.Location);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                context.LoadFromAssemblyPath(type.Assembly.Location).GetType(type.FullName!)!
                    .GetMethod(nameof(Render), BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex.InnerException ?? ex);
            }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Tool window STA did not finish.");
        context.Unload();
        failure?.Throw();
    }

    private static void Render()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        Application.Current!.Styles.Add(new Semi.Avalonia.SemiTheme());
        Application.Current.Styles.Add(new Ursa.Themes.Semi.UrsaSemiTheme());
        var load = typeof(GuiViews.ToolWindowHeader).Assembly.GetType("CompiledAvaloniaXaml.!XamlLoader")!
            .GetMethod("TryLoad", [typeof(string)])!;
        Application.Current.Resources.MergedDictionaries.Add((IResourceDictionary)load.Invoke(null,
            ["avares://FireAxe/Assets/CommonResources.axaml"])!);
        GuiViews.Motion.Register(() => false, () => false);

        foreach (var language in new[] { "zh-Hans", "en" })
        {
            Texts.Culture = CultureInfo.GetCultureInfo(language);
            Application.Current.RequestedThemeVariant = language == "en" ? ThemeVariant.Dark : ThemeVariant.Light;
            using var temp = new TempDirectory();
            using var settings = (AppSettings)Activator.CreateInstance(typeof(AppSettings), BindingFlags.NonPublic | BindingFlags.Instance,
                null, [temp.Path, null], null)!;
            using var downloads = new Models.DownloadItemListViewModel();
            var manager = new Gui::FireAxe.AppWindowManager(settings, downloads, settings.Routes);
            var root = new AddonRoot
            {
                DirectoryPath = temp.Path,
                TaskScheduler = TaskScheduler.Default,
                DownloadService = new FakeDownloadService(),
                HttpClient = new HttpClient(new StubHttpMessageHandler())
            };
            using var block = root.BlockAutoCheck();
            try
            {
                foreach (var name in new[] { "First mod", "Second mod" })
                {
                    var addon = AddonNode.Create<LocalVpkAddon>(root);
                    addon.Name = name;
                    addon.IsEnabled = true;
                    using var package = new SteamDatabase.ValvePak.Package();
                    package.AddFile("scripts/shared.txt", "hello"u8.ToArray());
                    package.Write(addon.VpkFilePath!);
                }
                CheckWindow(new GuiViews.AddonProblemListWindow(), new Models.AddonProblemListViewModel(root),
                    Texts.ToolHelpProblemList, w => CheckTabs(w, Texts.ToolEmptyProblemList));
                CheckWindow(new GuiViews.VpkAddonConflictListWindow(), new Models.VpkAddonConflictListViewModel(root, manager),
                    Texts.ToolHelpVpkConflictList, w => CheckTabs(w, Texts.ToolEmptyVpkConflictList));
                using var finder = new Models.VpkDuplicateFinderViewModel(root);
                CheckWindow(new GuiViews.VpkDuplicateFinderWindow(), finder, Texts.ToolHelpVpkDuplicateFinder, window =>
                {
                    if (finder.Report == null)
                    {
                        Assert.False(finder.Busy);
                        Assert.Equal(Texts.VpkDuplicateIdle, finder.Prompt);
                        var start = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == Texts.VpkDuplicateStart);
                        start.Command!.Execute(null);
                        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        using var watch = finder.Changed.Subscribe(_ => { if (!finder.Busy) deadline.Cancel(); });
                        if (finder.Busy) Dispatcher.UIThread.MainLoop(deadline.Token);
                        Layout(window);
                    }
                    Assert.Equal(2, Assert.Single(finder.Groups).Mods.Length);
                    Assert.Contains(window.GetVisualDescendants().OfType<Expander>(), e => e.IsEffectivelyVisible && e.IsExpanded);
                    CheckBounds(window);
                });
                CheckWindow(new GuiViews.DownloadItemListWindow(), downloads, Texts.ToolHelpDownloadList, CheckDownloads);

                for (int i = 0; i < 100; i++)
                {
                    var addon = AddonNode.Create<WorkshopVpkAddon>(root);
                    addon.Name = $"Mod {i:D3} {new string('W', 100)}";
                    addon.IgnoredUpdateTimeUpdated = 100;
                    addon.IsConflictCheckIgnored = i < 2;
                    addon.IsEnabled = i == 0;
                    if (i == 0) addon.AddProblem(new AddonUpdateAvailableProblem(addon, 101));
                }
                CheckWindow(new GuiViews.IgnoredWorkshopUpdatesWindow(), new Models.IgnoredWorkshopUpdatesViewModel(root),
                    Texts.ToolHelpIgnoredWorkshopUpdates, CheckWorkshop);
                CheckWindow(new GuiViews.VpkConflictIgnoreManagerWindow(), new Models.VpkConflictIgnoreManagerViewModel(root, settings),
                    Texts.ToolHelpVpkConflictIgnoreManager, CheckIgnoreManager);
            }
            finally
            {
                root.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
    }

    private static void CheckWindow(Window window, object model, string help, Action<Window> exercise)
    {
        window.DataContext = model;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Opacity = 0;
        var defaultWidth = window.Width;
        window.Show();
        try
        {
            foreach (var width in new[] { defaultWidth, window.MinWidth }.Where(w => w > 0).Distinct())
            {
                window.Width = width;
                Layout(window);
                Assert.Equal(width, window.Bounds.Width);
                var header = Assert.Single(window.GetVisualDescendants().OfType<GuiViews.ToolWindowHeader>());
                Assert.Equal(window.Title, header.Title);
                Assert.NotNull(header.IconData);
                Assert.False(string.IsNullOrWhiteSpace(header.HelpText));
                Assert.Equal(help, header.HelpText);
                Assert.True(header.FindControl<Border>("target")!.IsEffectivelyVisible);
                Assert.All(header.GetVisualDescendants().OfType<Button>(), b =>
                {
                    Assert.NotNull(b.Command);
                    Assert.IsAssignableFrom<Geometry>(b.Tag);
                });
                CheckBounds(window);
                exercise(window);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void Layout(Window window)
    {
        var size = new Size(window.Width, window.Height);
        window.Measure(size);
        window.Arrange(new Rect(size));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void CheckBounds(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0);
        foreach (var control in controls.Where(c => c is Button or TextBlock or ListBox or ListBoxItem or TextBox or ComboBox or TabStripItem))
        {
            Visual container = control.FindAncestorOfType<ListBox>() ?? (Visual)window;
            var x = control.TranslatePoint(default, container)!.Value.X;
            Assert.True(x >= -1 && x + control.Bounds.Width <= container.Bounds.Width + 1,
                $"{window.Title} ({window.Width}): {control} {(control as TextBlock)?.Text} at {x} + {control.Bounds.Width} / {container.Bounds.Width}");
            if (control is TextBlock label && label.TextTrimming == TextTrimming.None)
            {
                Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed);
                Assert.True(label.TextLayout.Width <= label.Bounds.Width + 1, $"{label.Text} {label.TextLayout.Width} / {label.Bounds}");
            }
        }
    }

    private static void CheckTabs(Window window, string emptyText)
    {
        var tabs = Assert.Single(window.GetVisualDescendants().OfType<TabStrip>());
        Assert.Equal(2, tabs.ItemCount);
        VpkAddonConflictProblem? addedProblem = null;
        var conflicts = window.DataContext as Models.VpkAddonConflictListViewModel;
        if (conflicts != null)
        {
            if (conflicts.IsRefreshing)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var watch = conflicts.Changed.Subscribe(_ =>
                {
                    if (!conflicts.IsRefreshing) timeout.Cancel();
                });
                Dispatcher.UIThread.MainLoop(timeout.Token);
            }
            Assert.Equal(2, conflicts.VpkConflictingDetailsViewModels.Count);
            conflicts.Search = "no match";
        }
        foreach (var index in new[] { 0, 1 })
        {
            tabs.SelectedIndex = index;
            Layout(window);
            Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == emptyText);
            CheckBounds(window);
        }
        if (conflicts != null)
            conflicts.Search = "";
        else
        {
            var model = Assert.IsType<Models.AddonProblemListViewModel>(window.DataContext);
            var addon = model.AddonRoot.Nodes.OfType<LocalVpkAddon>().First();
            addedProblem = new VpkAddonConflictProblem(addon);
            addon.AddProblem(addedProblem);
        }
        foreach (var index in new[] { 0, 1 })
        {
            tabs.SelectedIndex = index;
            Layout(window);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == emptyText);
            var expander = window.GetVisualDescendants().OfType<Expander>().FirstOrDefault(e => e.IsEffectivelyVisible);
            if (expander != null)
            {
                expander.IsExpanded = true;
                Layout(window);
            }
            if (conflicts == null)
                Assert.Contains(window.GetVisualDescendants().OfType<GuiViews.AddonRefView>(), v => v.IsEffectivelyVisible);
            else
            {
                var card = window.GetVisualDescendants().OfType<GuiViews.ConflictModCard>().First(v => v.IsEffectivelyVisible);
                Assert.Contains(card.GetVisualDescendants().OfType<GuiViews.AddonIconView>(), v => v.IsEffectivelyVisible);
                var toolbar = window.GetVisualDescendants().OfType<GuiViews.ConflictBatchView>().First(v => v.IsEffectivelyVisible);
                var button = Assert.Single(toolbar.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("Primary"));
                Assert.NotNull(button.Command);
                button.Command.Execute(null);
                var batch = Assert.IsType<Models.ConflictBatchViewModel>(toolbar.DataContext);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var watch = batch.Changed.Subscribe(_ =>
                {
                    if (!batch.Running) timeout.Cancel();
                });
                if (batch.Running) Dispatcher.UIThread.MainLoop(timeout.Token);
                Assert.Equal(string.Format(Texts.ConflictBatchSummary, 1, 0, 0), batch.Summary);
                Layout(window);
                Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.IsEffectivelyVisible && b.Classes.Contains("identical"));
                if (index == 1)
                {
                    var diff = window.GetVisualDescendants().OfType<GuiViews.ConflictTextDiffView>().First(v => v.IsEffectivelyVisible);
                    var file = Assert.IsType<Models.ConflictingVpkFileWithAddonsViewModel>(diff.DataContext);
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    using var ready = file.Changed.Subscribe(_ =>
                    {
                        if (file.Diff != null) deadline.Cancel();
                    });
                    if (file.Diff == null) Dispatcher.UIThread.MainLoop(deadline.Token);
                    Layout(window);
                    Assert.Equal("hello", Assert.Single(file.Diff!.Lines).Left.Text);
                    Assert.Contains(diff.GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.IsEffectivelyVisible && t.Text == "hello");
                }
            }
            if (conflicts != null && index == 0)
                Assert.Contains(window.GetVisualDescendants().OfType<GuiViews.VpkAddonConflictingDetailsView>(),
                    v => v.IsEffectivelyVisible && v.DataContext is Models.VpkAddonConflictingDetailsViewModel);
            CheckBounds(window);
        }
        // The same model is exercised again at the minimum width.
        addedProblem?.Invalidate();
    }

    private static void CheckDownloads(Window window)
    {
        var model = Assert.IsType<Models.DownloadItemListViewModel>(window.DataContext);
        var view = Assert.Single(window.GetVisualDescendants().OfType<GuiViews.DownloadItemListView>());
        var list = Assert.Single(view.GetVisualDescendants().OfType<ListBox>());
        Assert.Equal(SelectionMode.Multiple, list.SelectionMode);
        var items = list.ContextMenu!.Items.Cast<MenuItem>().ToArray();
        Assert.Equal([Texts.Pause, Texts.Resume, Texts.Cancel], items.Select(item => item.Header));
        Assert.All(items, item => Assert.NotNull(Assert.IsType<PathIcon>(item.Icon).Data));
        var empty = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Texts.ToolEmptyDownloadList);
        Assert.True(empty.IsEffectivelyVisible);
        using var item = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Paused).Download("test", "test.vpk");
        model.Add(item);
        Layout(window);
        Assert.False(empty.IsEffectivelyVisible);
        Assert.Single(list.Items);
        CheckBounds(window);
        model.Remove(item);
        Layout(window);
        Assert.True(empty.IsEffectivelyVisible);
    }

    private static void CheckWorkshop(Window window)
    {
        var model = Assert.IsType<Models.IgnoredWorkshopUpdatesViewModel>(window.DataContext);
        var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
        Assert.Equal(100, list.ItemCount);
        Assert.Same(model.SelectedRows, list.SelectedItems);
        var preview = typeof(Models.IgnoredWorkshopUpdatesViewModel.RowViewModel)
            .GetField("_preview", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.InRange(model.Rows.Count(row => preview.GetValue(row) != null), 1, 40);
        Assert.InRange(CheckPreviews(list, 44), 1, 25);
        list.ScrollIntoView(99);
        Layout(window);
        Assert.NotNull(list.ContainerFromIndex(99));
        Assert.InRange(CheckPreviews(list, 44), 1, 25);
        CheckBounds(window);
        list.ScrollIntoView(0);
        Layout(window);
    }

    private static void CheckIgnoreManager(Window window)
    {
        var model = Assert.IsType<Models.VpkConflictIgnoreManagerViewModel>(window.DataContext);
        var tabs = Assert.Single(window.GetVisualDescendants().OfType<TabStrip>());
        Assert.Collection(tabs.Items.Cast<TabStripItem>(),
            tab => Assert.Equal(Texts.ConflictIgnoreMods, tab.Content),
            tab => Assert.Equal(Texts.ConflictIgnoreRules, tab.Content));
        Assert.Equal(0, tabs.SelectedIndex);
        var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), l => l.IsEffectivelyVisible);
        var rules = window.FindControl<ListBox>("rules")!;
        Assert.False(rules.IsEffectivelyVisible);
        Assert.Same(model.Selected, list.SelectedItems);
        Assert.Equal(2, CheckPreviews(list, 42));
        var badges = list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("StatusBadge"));
        Assert.Single(badges, badge => badge.Classes.Contains("status-on"));

        tabs.SelectedIndex = 1;
        Layout(window);
        Assert.False(list.IsEffectivelyVisible);
        Assert.True(rules.IsEffectivelyVisible);
        Assert.Same(model.SelectedRules, rules.SelectedItems);
        Assert.IsType<VirtualizingStackPanel>(rules.ItemsPanelRoot);
        var empty = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Texts.ToolEmptyConflictIgnoreRules);
        model.Settings.CustomVpkConflictIgnoreRules = ["materials/" + new string('m', 150) + ".vmt"];
        Layout(window);
        Assert.Single(rules.Items);
        Assert.False(empty.IsEffectivelyVisible);
        CheckBounds(window);
        model.Search = "no match";
        Layout(window);
        Assert.True(empty.IsEffectivelyVisible);
        model.Search = "";
        tabs.SelectedIndex = 0;
        Layout(window);
        Assert.True(list.IsEffectivelyVisible);
        Assert.False(rules.IsEffectivelyVisible);
        Assert.Equal(2, list.SelectedItems!.Count);
        CheckBounds(window);
    }

    private static int CheckPreviews(ListBox list, int size)
    {
        Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);
        Assert.Equal(SelectionMode.Multiple, list.SelectionMode);
        var rows = list.GetRealizedContainers().Cast<ListBoxItem>().ToArray();
        if (list.SelectedItems!.Count == 0)
        {
            ClickName(rows[0], KeyModifiers.None);
            ClickName(rows[1], KeyModifiers.Control);
        }
        Assert.Equal(2, list.SelectedItems.Count);
        var selected = list.SelectedItems.Cast<object>().ToArray();
        var jumps = new List<AddonNode>();
        using var subscription = MessageBus.Current.Listen<JumpMessage>().Subscribe(m => jumps.Add(m.Target));
        foreach (var row in rows)
        {
            var addon = row.DataContext switch
            {
                Models.IgnoredWorkshopUpdatesViewModel.RowViewModel workshop => workshop.Addon,
                Models.VpkConflictIgnoreManagerViewModel.ConflictIgnoreAddonRow excluded => excluded.Addon,
                _ => throw new InvalidOperationException()
            };
            var button = Assert.Single(row.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("PreviewLocateButton"));
            Assert.Equal(new Size(size, size), button.Bounds.Size);
            Assert.Equal(Texts.LocateAddon, AutomationProperties.GetName(button));
            Assert.Equal(Texts.ToolLocateThumbnailHint, ToolTip.GetTip(button));
            var icon = Assert.Single(button.GetVisualDescendants().OfType<GuiViews.AddonIconView>());
            var preview = Assert.IsType<Models.CompactAddonPreviewViewModel>(icon.DataContext);
            Assert.Equal(80, preview.ImageDecodingWidth);
            Assert.Same(addon, preview.Addon);
            Assert.Equal(size - 6, icon.ImageSize);
            var name = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == addon.Name);
            var right = button.TranslatePoint(default, row)!.Value.X + button.Bounds.Width;
            Assert.True(name.Bounds.Width > 0 && right < name.TranslatePoint(default, row)!.Value.X);
            new ButtonAutomationPeer(button).Invoke();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(addon, Assert.Single(jumps));
            jumps.Clear();
        }
        Assert.Equal(selected, list.SelectedItems.Cast<object>());
        return rows.Length;
    }

    private static void ClickName(ListBoxItem row, KeyModifiers keys)
    {
        var window = row.FindAncestorOfType<Window>()!;
        var name = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text?.StartsWith("Mod ") == true);
        var point = name.TranslatePoint(new Point(2, 2), window)!.Value;
        var pointer = new Avalonia.Input.Pointer(1, PointerType.Mouse, true);
        name.RaiseEvent(new PointerPressedEventArgs(name, pointer, window, point, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), keys, 1));
        name.RaiseEvent(new PointerReleasedEventArgs(name, pointer, window, point, 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), keys, MouseButton.Left));
    }
}

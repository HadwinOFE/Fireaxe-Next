extern alias Gui;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReactiveUI;
using ReactiveUI.Avalonia;
using Xunit;
using AppSettings = Gui::FireAxe.AppSettings;
using DeploymentWindow = Gui::FireAxe.Views.DeploymentWindow;
using DeploymentModel = Gui::FireAxe.ViewModels.DeploymentViewModel;
using Entry = Gui::FireAxe.ViewModels.DeploymentEntryRow;
using Header = Gui::FireAxe.ViewModels.DeploymentGroupHeaderRow;
using PathText = Gui::FireAxe.Views.DeploymentPathText;
using JumpMessage = Gui::FireAxe.AddonNodeJumpMessage;
using Texts = Gui::FireAxe.Resources.Texts;

namespace FireAxe.Core.Tests;

[Collection(AvaloniaGuiTestCollection.Name)]
public class DeploymentInspectionTests
{
    private sealed class Library : IDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly IDisposable _block;
        public AddonRoot Root { get; }
        public string Dir => GamePathUtils.GetAddonsPath(Root.GamePath);
        public string List => GamePathUtils.GetAddonListPath(Root.GamePath);

        public Library()
        {
            Root = new()
            {
                DirectoryPath = _temp.Path, GamePath = Path.Join(_temp.Path, "game"),
                TaskScheduler = TaskScheduler.Default, DownloadService = new FakeDownloadService(),
                HttpClient = new HttpClient(new StubHttpMessageHandler())
            };
            _block = Root.BlockAutoCheck();
            Directory.CreateDirectory(Dir);
        }

        public LocalVpkAddon Add(string name, int priority, AddonGroup? group = null)
        {
            var addon = AddonNode.Create<LocalVpkAddon>(Root, group);
            addon.Name = name;
            addon.Priority = priority;
            addon.IsEnabled = true;
            Directory.CreateDirectory(Path.GetDirectoryName(addon.FullFilePath)!);
            File.WriteAllBytes(addon.FullFilePath, [1]);
            return addon;
        }

        public void Link(int n, string target) =>
            File.CreateSymbolicLink(Path.Join(Dir, $"fireaxe_link_{n:x}.vpk"), target);

        public void Entries(params (int Id, string State)[] states) =>
            File.WriteAllText(List, "\"AddonList\"\n{\n" + string.Join("\n", states.Select(s =>
                $"\"fireaxe_link_{s.Id:x}.vpk\" \"{s.State}\"")) + "\n}");

        public string[] Inventory() => Directory.GetFileSystemEntries(Root.GamePath, "*", SearchOption.AllDirectories)
            .Order().Select(p => p + "|" + new FileInfo(p).LinkTarget).ToArray();

        public void Dispose()
        {
            _block.Dispose();
            Root.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _temp.Dispose();
        }
    }

    [Fact]
    public async Task ReferenceAndRenumberedRelativeLinkMatchOnceWithoutWrites()
    {
        using var lib = new Library();
        var a = lib.Add("source", 1);
        var alias = AddonNode.Create<RefAddonNode>(lib.Root);
        alias.Name = "alias";
        alias.SourceAddonId = a.Id;
        alias.Priority = 3;
        alias.IsEnabled = true;
        var relative = Path.GetRelativePath(lib.Dir, a.FullFilePath);
        lib.Link(42, OperatingSystem.IsWindows() ? relative.ToUpperInvariant() : relative);
        lib.Entries((42, "1"));
        var before = lib.Inventory();
        var bytes = File.ReadAllBytes(lib.List);
        var report = await lib.Root.InspectDeploymentAsync();
        Assert.Equal(DeploymentStatus.Complete, report.Status);
        var item = Assert.Single(report.Items);
        Assert.Equal(a.NodePath, item.Name);
        Assert.Equal(a.Id, item.AddonId);
        Assert.Equal((0, 0, 1, 0), (report.ToAdd, report.ToRemove, report.Unchanged, report.OrderChanged));
        Assert.Empty(report.Diagnostics);
        Assert.Equal(before, lib.Inventory());
        Assert.Equal(bytes, File.ReadAllBytes(lib.List));
    }

    [Fact]
    public async Task RemovalUsesDisabledLibrarySourceOrTargetFilename()
    {
        using var lib = new Library();
        var folder = AddonNode.Create<AddonGroup>(lib.Root);
        folder.Name = "Models";
        var source = lib.Add("Disabled", 1, folder);
        source.IsEnabled = false;
        lib.Link(1, source.FullFilePath);
        lib.Link(2, Path.Join(lib.Root.GamePath, "external.vpk"));
        lib.Entries((1, "1"), (2, "1"));
        var report = await lib.Root.InspectDeploymentAsync();
        Assert.Equal(2, report.ToRemove);
        var found = Assert.Single(report.Items, i => i.AddonId == source.Id);
        Assert.Equal(source.NodePath, found.Name);
        Assert.Equal(Path.Join(lib.Dir, "fireaxe_link_1.vpk"), found.LinkPath);
        Assert.Equal("external.vpk", Assert.Single(report.Items, i => i.AddonId == null).Name);
    }

    [Fact]
    public void MiddleEllipsisPreservesShortPathsAndBothEnds()
    {
        const string path = "C:/Game/VeryLongDirectory/AnotherLongDirectory/Mods/sample.vpk";
        Assert.Equal(path, PathText.Fit(path, s => s.Length <= path.Length));
        var trimmed = PathText.Fit(path, s => s.Length <= 30);
        Assert.StartsWith("C:/Game/", trimmed);
        Assert.Contains("…", trimmed);
        Assert.EndsWith("Mods/sample.vpk", trimmed);
        Assert.Equal(30, trimmed.Length);
    }

    [Fact]
    public async Task ReorderUsesOnlyCommonTargets()
    {
        using var lib = new Library();
        lib.Link(2, lib.Add("A", 3).FullFilePath);
        lib.Link(1, lib.Add("B", 1).FullFilePath);
        lib.Entries((1, "1"), (2, "1"));
        var report = await lib.Root.InspectDeploymentAsync();
        Assert.Equal(2, report.OrderChanged);
        Assert.Equal(2, report.Unchanged);
        Assert.Equal(2, report.Items[0].OldIndex);
        Assert.Equal(1, report.Items[0].NewIndex);
        lib.Add("C", 2);
        var removed = lib.Add("D", 4);
        removed.IsEnabled = false;
        lib.Link(3, removed.FullFilePath);
        lib.Entries((3, "1"), (2, "1"), (1, "1"));
        report = await lib.Root.InspectDeploymentAsync();
        Assert.Equal((1, 1, 2, 0), (report.ToAdd, report.ToRemove, report.Unchanged, report.OrderChanged));
    }

    [Fact]
    public async Task DuplicatesBrokenLinksAndManualFilesAreDistinct()
    {
        using var lib = new Library();
        var target = lib.Add("A", 1).FullFilePath;
        lib.Link(1, target);
        lib.Link(2, target);
        lib.Link(3, target + ".missing");
        File.WriteAllText(Path.Join(lib.Dir, "fireaxe_link_4.vpk"), "manual");
        File.CreateSymbolicLink(Path.Join(lib.Dir, "manual.vpk"), target);
        Directory.CreateDirectory(Path.Join(lib.Dir, "fireaxe_link_5.vpk"));
        lib.Entries((2, "1"), (1, "1"), (3, "1"), (4, "1"));
        var report = await lib.Root.InspectDeploymentAsync();
        Assert.Equal(3, report.ManualFiles.Length);
        Assert.Equal(2, report.ToRemove);
        Assert.Equal(1, report.Unchanged);
        Assert.Contains(report.Items, i => i.Flags == DeploymentItemFlags.Duplicate && i.LinkName == "fireaxe_link_1.vpk"
            && i.Change == DeploymentChangeKind.ToRemove);
        Assert.Contains(report.Items, i => i.Flags == DeploymentItemFlags.BrokenSymlink);
        Assert.DoesNotContain(report.Items, i => report.ManualFiles.Contains(i.LinkName!));
    }

    [Fact]
    public async Task OnlyDiagnosticGroupsExplainRebuildingManagedEntries()
    {
        using var lib = new Library();
        var target = lib.Add("Example", 1).FullFilePath;
        lib.Link(1, target);
        lib.Link(2, target);
        lib.Link(3, target + ".missing");
        lib.Entries((1, "1"), (2, "invalid"), (4, "1"));
        File.WriteAllText(Path.Join(lib.Dir, "manual.vpk"), "manual");
        using var model = new DeploymentModel(lib.Root, false);
        await model.RefreshAsync();
        var titles = model.VisibleRows.OfType<Header>().Select(h => h.Title).ToArray();
        Assert.Contains($"{Texts.DeploymentManual} (1)", titles);
        Assert.Equal(5, titles.Count(t => t.Contains(Texts.DeploymentDiagnosticNote)));
        foreach (var label in new[] { Texts.DeploymentBroken, Texts.DeploymentDuplicate,
            Texts.DeploymentMissingEntry, Texts.DeploymentMissingLink, Texts.DeploymentInvalid })
            Assert.Contains($"{label} · {Texts.DeploymentDiagnosticNote} (1)", titles);
    }

    [Fact]
    public async Task DisabledIsValidAndMismatchKindsAreSeparate()
    {
        using var lib = new Library();
        for (int i = 1; i <= 3; i++) lib.Link(i, lib.Add("addon" + i, i).FullFilePath);
        lib.Entries((1, "0"), (2, "bad"), (4, "1"));
        var report = await lib.Root.InspectDeploymentAsync();
        Assert.Contains(report.Items, i => i.LinkName == "fireaxe_link_1.vpk" && i.Flags == DeploymentItemFlags.WillEnable);
        Assert.Equal(new[] { DeploymentDiagnosticKind.LinkWithoutEntry, DeploymentDiagnosticKind.EntryWithoutLink,
            DeploymentDiagnosticKind.InvalidValue }, report.Diagnostics.Select(d => d.Kind).Order());
        Assert.Equal(0, report.OrderChanged);
    }

    [Theory]
    [InlineData(null, AddonListReadStatus.Missing)]
    [InlineData("  ", AddonListReadStatus.Blank)]
    [InlineData("\"AddonList\" { \"bad\"", AddonListReadStatus.Corrupt)]
    [InlineData("\"AddonList\" {}", AddonListReadStatus.Locked)]
    public async Task PartialNeverQuarantinesOrInfersMissingEntries(string? content, AddonListReadStatus expected)
    {
        using var lib = new Library();
        lib.Link(1, lib.Add("A", 1).FullFilePath);
        if (content != null) File.WriteAllText(lib.List, content);
        var before = lib.Inventory();
        DeploymentReport report;
        using (expected == AddonListReadStatus.Locked ? File.Open(lib.List, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            report = await lib.Root.InspectDeploymentAsync();
        Assert.Equal(DeploymentStatus.Partial, report.Status);
        Assert.Equal(expected, report.AddonListStatus);
        Assert.Equal(1, report.Unchanged);
        Assert.Equal(DeploymentDiagnosticKind.AddonListUnavailable, Assert.Single(report.Diagnostics).Kind);
        Assert.Equal(before, lib.Inventory());
        if (content != null) Assert.Equal(content, File.ReadAllText(lib.List));
    }

    [Fact]
    public async Task JournalIsLeftUntouchedAndMissingGameIsUnavailable()
    {
        using var lib = new Library();
        var journal = PushRecovery.JournalPath(lib.Root.GamePath);
        File.WriteAllText(journal, "pending");
        Assert.True((await lib.Root.InspectDeploymentAsync()).Stale);
        Assert.Equal("pending", File.ReadAllText(journal));
        lib.Root.GamePath = "";
        Assert.Equal(DeploymentStatus.Unavailable, (await lib.Root.InspectDeploymentAsync()).Status);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"ShowPushPreview\":false}", false)]
    public void LegacySettingsDefaultToPreview(string json, bool expected)
    {
        using var dir = new TempDirectory();
        File.WriteAllText(Path.Join(dir.Path, AppSettings.SettingsFileName), json);
        using var settings = (AppSettings)Activator.CreateInstance(typeof(AppSettings),
            BindingFlags.NonPublic | BindingFlags.Instance, null, [dir.Path, null], null)!;
        Assert.Equal(expected, settings.ShowPushPreview);
    }

    [Fact]
    public void PreviewWindowOnSta()
    {
        var assembly = typeof(DeploymentInspectionTests).Assembly;
        var context = new IsolatedAvaloniaLoadContext("DeploymentWindow", assembly.Location);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                context.LoadFromAssemblyPath(assembly.Location).GetType(typeof(DeploymentInspectionTests).FullName!)!
                    .GetMethod(nameof(Render), BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex.InnerException ?? ex); }
        });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        context.Unload();
        failure?.Throw();
    }

    private static void Render()
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().UseReactiveUI(_ => { }).SetupWithoutStarting();
        Application.Current!.Styles.Add(new Semi.Avalonia.SemiTheme());
        Application.Current.Styles.Add(new Ursa.Themes.Semi.UrsaSemiTheme());
        var load = typeof(DeploymentModel).Assembly.GetType("CompiledAvaloniaXaml.!XamlLoader")!.GetMethod("TryLoad", [typeof(string)])!;
        Application.Current.Resources.MergedDictionaries.Add((IResourceDictionary)load.Invoke(null,
            ["avares://FireAxe/Assets/CommonResources.axaml"])!);
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            using var lib = new Library();
            var disabled = lib.Add("Disabled", 1);
            disabled.IsEnabled = false;
            lib.Link(1, disabled.FullFilePath);
            lib.Link(2, Path.Join(lib.Root.GamePath, "gone.vpk"));
            for (int i = 3; i <= 205; i++)
                lib.Link(i, lib.Add("Example" + i, 206 - i).FullFilePath);
            lib.Entries(Enumerable.Range(1, 205).Select(i => (i, "1")).ToArray());
            var added = lib.Add("New", 300);
            var before = lib.Inventory();
            var model = new DeploymentModel(lib.Root, theme == ThemeVariant.Dark);
            var window = new DeploymentWindow { DataContext = model, RequestedThemeVariant = theme, Width = 640 };
            window.Show();
            for (int i = 0; i < 100 && (model.Busy || i < 3); i++)
            {
                using var delay = new CancellationTokenSource(15);
                Dispatcher.UIThread.MainLoop(delay.Token);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, model.Report?.ToAdd);
            Assert.Equal(203, model.Report?.Unchanged);
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
            Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);
            Assert.Single(model.VisibleRows.OfType<Header>(), h => !h.Expanded).Expanded = true;
            Dispatcher.UIThread.RunJobs();
            var rows = model.VisibleRows;
            Assert.True(rows.Length > 200);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 50);
            var entries = rows.OfType<Entry>().ToArray();
            var add = Assert.Single(entries, r => r.Addon == added);
            var remove = Assert.Single(entries, r => r.Addon == disabled);
            var broken = entries.First(r => r.Addon == null);
            Assert.False(add.CanRevealLink);
            Assert.True(add.CanRevealTarget);
            Assert.True(remove.CanRevealLink && remove.CanRevealTarget);
            Assert.True(broken.CanRevealLink && !broken.CanRevealTarget && broken.CanCopy);
            Assert.False(broken.CanLocate);
            Assert.Equal(Texts.DeploymentCannotLocate, broken.LocateHint);
            AddonNode? jumped = null;
            using var subscription = MessageBus.Current.Listen<JumpMessage>().Subscribe(m => jumped = m.Target);
            var header = Assert.IsType<Header>(rows[0]);
            Expander FindExpander(object row) => list.GetVisualDescendants().OfType<Expander>()
                .Single(e => e.DataContext == row);
            var groupExpander = FindExpander(header);
            Assert.True(groupExpander.IsExpanded);
            foreach (var selected in new object[] { header, add })
            {
                list.SelectedItem = selected;
                Dispatcher.UIThread.RunJobs();
                var container = Assert.IsType<ListBoxItem>(list.ContainerFromItem(selected));
                Assert.True(container.IsSelected);
                Assert.Equal(default, container.BorderThickness);
                Assert.Equal(default, container.Presenter!.BorderThickness);
                Assert.Equal(0, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(container.Presenter.Background).Color.A);
            }
            var entryExpander = FindExpander(add);
            Assert.Contains("ListRow", entryExpander.Classes);
            entryExpander.SetCurrentValue(Expander.IsExpandedProperty, true);
            Assert.True(add.Expanded);
            using (var delay = new CancellationTokenSource(350))
                Dispatcher.UIThread.MainLoop(delay.Token);
            var actions = Assert.IsType<StackPanel>(entryExpander.Content);
            Assert.Equal(3, actions.Children.Count);
            Assert.True(actions.Bounds.Width > 0);
            Assert.True(actions.Children[^1].Bounds.Right <= actions.Bounds.Width + 1);
            var groupBody = groupExpander.GetVisualDescendants().OfType<Control>()
                .Single(c => c.Name == "ExpanderContentLayoutContainer");
            Assert.Equal(0, groupBody.Bounds.Height);
            Assert.True(actions.Children[^1].TranslatePoint(new Point(actions.Children[^1].Bounds.Width, 0), list)!.Value.X
                <= list.Bounds.Width);
            remove.Jump();
            Assert.Same(disabled, jumped);
            jumped = null;
            broken.Jump();
            Assert.Null(jumped);
            Assert.True(add.Expanded);
            remove.Expanded = true;
            remove.Expanded = true;
            Assert.False(add.Expanded);
            Assert.False(entryExpander.IsExpanded);
            Assert.True(remove.Expanded);
            remove.Expanded = false;
            Assert.False(remove.Expanded);
            Assert.Same(rows, model.VisibleRows);
            var path = list.GetVisualDescendants().OfType<PathText>().First(t => t.DataContext == add);
            var order = list.GetVisualDescendants().OfType<TextBlock>().First(t => t.DataContext == add && t.Text == add.Order);
            Assert.True(path.TranslatePoint(new Point(path.Bounds.Width, 0), list)!.Value.X <=
                order.TranslatePoint(default, list)!.Value.X);
            Assert.True(order.Bounds.Width >= order.DesiredSize.Width - order.Margin.Left - order.Margin.Right - 1);
            add.Expanded = true;
            groupExpander.SetCurrentValue(Expander.IsExpandedProperty, false);
            Assert.False(header.Expanded);
            Assert.False(add.Expanded);
            Assert.DoesNotContain(add, model.VisibleRows);
            header.Expanded = true;
            Assert.Contains(add, model.VisibleRows);
            Assert.False(add.Expanded);
            Assert.Equal(before, lib.Inventory());
            lib.Root.Push();
            Dispatcher.UIThread.RunJobs();
            Assert.True(model.Stale);
            window.Close();
        }
    }
}

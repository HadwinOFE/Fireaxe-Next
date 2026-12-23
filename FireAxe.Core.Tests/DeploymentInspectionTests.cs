extern alias Gui;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReactiveUI.Avalonia;
using Xunit;
using AppSettings = Gui::FireAxe.AppSettings;
using DeploymentWindow = Gui::FireAxe.Views.DeploymentWindow;
using DeploymentModel = Gui::FireAxe.ViewModels.DeploymentViewModel;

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

        public LocalVpkAddon Add(string name, int priority)
        {
            var addon = AddonNode.Create<LocalVpkAddon>(Root);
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
        Assert.Equal(alias.NodePath, Assert.Single(report.Items).Name);
        Assert.Equal((0, 0, 1, 0), (report.ToAdd, report.ToRemove, report.Unchanged, report.OrderChanged));
        Assert.Empty(report.Diagnostics);
        Assert.Equal(before, lib.Inventory());
        Assert.Equal(bytes, File.ReadAllBytes(lib.List));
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(25)));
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
            lib.Add("Example", 1);
            lib.Entries();
            var model = new DeploymentModel(lib.Root, theme == ThemeVariant.Dark);
            var window = new DeploymentWindow { DataContext = model, RequestedThemeVariant = theme };
            window.Show();
            for (int i = 0; i < 100 && (model.Busy || i < 3); i++)
            {
                using var delay = new CancellationTokenSource(15);
                Dispatcher.UIThread.MainLoop(delay.Token);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, model.Report?.ToAdd);
            Assert.Single(model.Groups);
            Assert.Contains(window.GetVisualDescendants().OfType<Expander>(), e => e.Bounds.Width > 0);
            lib.Root.Push();
            Dispatcher.UIThread.RunJobs();
            Assert.True(model.Stale);
            window.Close();
        }
    }
}

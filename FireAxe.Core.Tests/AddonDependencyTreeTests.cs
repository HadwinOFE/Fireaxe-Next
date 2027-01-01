extern alias Gui;

using System.Collections;
using System.Globalization;
using System.Reflection;
using Xunit;
using Texts = Gui::FireAxe.Resources.Texts;
using Models = Gui::FireAxe.AwAUIApp.Services;
using Graph = FireAxe.AddonDependencyGraph;

namespace FireAxe.Core.Tests;

public sealed class AddonDependencyTreeTests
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
}

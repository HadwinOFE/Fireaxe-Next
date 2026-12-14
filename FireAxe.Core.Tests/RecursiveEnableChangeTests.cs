using Xunit;

namespace FireAxe.Core.Tests;

public class RecursiveEnableChangeTests
{
    private sealed class Library : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly IDisposable _block;
        private int _number;
        public AddonRoot Root { get; }

        public Library()
        {
            Root = new AddonRoot
            {
                TaskScheduler = TaskScheduler.Default,
                DirectoryPath = _temp.Path,
                DownloadService = new FakeDownloadService(),
                HttpClient = new HttpClient(new StubHttpMessageHandler())
            };
            _block = Root.BlockAutoCheck();
        }

        public T Add<T>(AddonGroup? parent = null, bool enabled = false) where T : AddonNode
        {
            var node = AddonNode.Create<T>(Root, parent);
            node.Name = "Item" + ++_number;
            if (node is AddonGroup) Directory.CreateDirectory(node.FullFilePath);
            node.IsEnabled = enabled;
            return node;
        }

        public async ValueTask DisposeAsync()
        {
            _block.Dispose();
            Root.HttpClient.Dispose();
            await Root.DisposeAsync();
            _temp.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GroupsOnlyKeepsEveryModSwitchAndRestoresNestedGroups(bool enabled)
    {
        await using var lib = new Library();
        var first = lib.Add<AddonGroup>(enabled: !enabled);
        var nested = lib.Add<AddonGroup>(first, !enabled);
        var on = lib.Add<LocalVpkAddon>(nested, true);
        var off = lib.Add<WorkshopVpkAddon>(nested);
        var reference = lib.Add<RefAddonNode>(first, true);
        var unrelated = lib.Add<LocalVpkAddon>(enabled: !enabled);

        var change = RecursiveEnableChange.Apply(lib.Root, [nested, first, unrelated], enabled, true);
        Assert.Equal(2, change.ChangedCount);
        Assert.Equal(enabled, nested.IsEnabled);
        Assert.Equal(enabled, on.IsEnabledInHierarchy);
        Assert.True(on.IsEnabled);
        Assert.False(off.IsEnabled);
        Assert.True(reference.IsEnabled);
        Assert.Equal(!enabled, unrelated.IsEnabled);
        Assert.Equal(2, change.Undo());
        Assert.Equal(!enabled, first.IsEnabled);
        Assert.Equal(!enabled, nested.IsEnabled);
        Assert.Equal(!enabled, on.IsEnabledInHierarchy);
        Assert.Equal(0, change.Undo());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllItemsCanUndoMixedSelectionsWithoutTouchingUnchangedItems(bool enabled)
    {
        await using var lib = new Library();
        var group = lib.Add<AddonGroup>(enabled: !enabled);
        var child = lib.Add<LocalVpkAddon>(group, !enabled);
        var unchanged = lib.Add<LocalVpkAddon>(group, enabled);
        var second = lib.Add<WorkshopVpkAddon>(enabled: !enabled);
        var change = RecursiveEnableChange.Apply(lib.Root, [group, second, child, group], enabled, false);
        Assert.Equal(3, change.ChangedCount);
        Assert.All(lib.Root.GetDescendants(), node => Assert.Equal(enabled, node.IsEnabled));
        unchanged.IsEnabled = !enabled;
        Assert.Equal(3, change.Undo());
        Assert.All(lib.Root.GetDescendants(), node => Assert.Equal(!enabled, node.IsEnabled));
    }

    [Theory]
    [InlineData(AddonGroupEnableStrategy.Single, true)]
    [InlineData(AddonGroupEnableStrategy.Single, false)]
    [InlineData(AddonGroupEnableStrategy.SingleRandom, true)]
    [InlineData(AddonGroupEnableStrategy.SingleRandom, false)]
    public async Task ExclusiveGroupKeepsChosenVariantAndInactiveBranch(AddonGroupEnableStrategy strategy, bool groupsOnly)
    {
        await using var lib = new Library();
        var parent = lib.Add<AddonGroup>();
        var exclusive = lib.Add<AddonGroup>(parent);
        exclusive.EnableStrategy = strategy;
        var chosen = lib.Add<LocalVpkAddon>(exclusive, true);
        var other = lib.Add<AddonGroup>(exclusive);
        var inactive = lib.Add<LocalVpkAddon>(other);
        var sibling = lib.Add<AddonGroup>(parent);
        var change = RecursiveEnableChange.Apply(lib.Root, [parent, other], true, groupsOnly);
        Assert.True(change.ProtectedGroups);
        Assert.True(chosen.IsEnabledInHierarchy);
        Assert.False(other.IsEnabled);
        Assert.False(inactive.IsEnabled);
        Assert.True(sibling.IsEnabled);
        var disable = RecursiveEnableChange.Apply(lib.Root, [parent], false, groupsOnly);
        Assert.False(chosen.IsEnabledInHierarchy);
        Assert.True(chosen.IsEnabled);
        Assert.Equal(3, disable.Undo());
        Assert.True(chosen.IsEnabledInHierarchy);
    }

    [Fact]
    public async Task GroupSwitchesPersistWithoutChangingSavedModChoices()
    {
        await using var lib = new Library();
        var group = lib.Add<AddonGroup>(enabled: true);
        var nested = lib.Add<AddonGroup>(group, true);
        lib.Add<LocalVpkAddon>(nested, true);
        lib.Add<LocalVpkAddon>(nested);
        var change = RecursiveEnableChange.Apply(lib.Root, [group], false, true);
        var outer = Assert.IsType<AddonGroupSave>(Assert.Single(lib.Root.CreateSave().Nodes));
        var inner = Assert.IsType<AddonGroupSave>(Assert.Single(outer.Children));
        Assert.False(outer.IsEnabled);
        Assert.False(inner.IsEnabled);
        Assert.Equal(new[] { true, false }, inner.Children.Select(child => child.IsEnabled));
        Assert.Equal(0, RecursiveEnableChange.Apply(lib.Root, [group], false, true).ChangedCount);
        Assert.Equal(2, change.Undo());
        Assert.True(Assert.Single(lib.Root.CreateSave().Nodes).IsEnabled);
    }

    [Fact]
    public async Task GroupsOnlyDoesNotPropagateThroughAllToMods()
    {
        await using var lib = new Library();
        var parent = lib.Add<AddonGroup>();
        var linked = lib.Add<AddonGroup>(parent);
        var sub = lib.Add<AddonGroup>(linked);
        var mod = lib.Add<LocalVpkAddon>(sub);
        linked.EnableStrategy = sub.EnableStrategy = AddonGroupEnableStrategy.All;
        var safe = RecursiveEnableChange.Apply(lib.Root, [parent], true, true);
        Assert.True(safe.ProtectedGroups);
        Assert.Equal(1, safe.ChangedCount);
        Assert.False(linked.IsEnabled);
        Assert.False(sub.IsEnabled);
        Assert.False(mod.IsEnabled);
        var all = RecursiveEnableChange.Apply(lib.Root, [linked], true, false);
        Assert.Equal(3, all.ChangedCount);
        Assert.True(mod.IsEnabledInHierarchy);
        Assert.Equal(3, all.Undo());
        Assert.False(mod.IsEnabled);
        Assert.False(AddonGroupEnableStrategyProblem.HasProblem(linked));
        Assert.False(AddonGroupEnableStrategyProblem.HasProblem(sub));
    }

    [Fact]
    public async Task GroupsOnlyAllowsAnAllGroupWithIndependentChildGroups()
    {
        await using var lib = new Library();
        var group = lib.Add<AddonGroup>();
        var sub = lib.Add<AddonGroup>(group);
        var mod = lib.Add<LocalVpkAddon>(sub);
        group.EnableStrategy = AddonGroupEnableStrategy.All;
        var change = RecursiveEnableChange.Apply(lib.Root, [group], true, true);
        Assert.Equal(2, change.ChangedCount);
        Assert.True(sub.IsEnabled);
        Assert.False(mod.IsEnabled);
        Assert.Equal(2, change.Undo());
        Assert.False(sub.IsEnabled);
    }

    [Fact]
    public async Task DirectSelectionsDoNotReconfigureUnselectedSiblings()
    {
        await using var lib = new Library();
        var unique = lib.Add<AddonGroup>();
        var a = lib.Add<LocalVpkAddon>(unique, true);
        var b = lib.Add<LocalVpkAddon>(unique);
        unique.EnableStrategy = AddonGroupEnableStrategy.Single;
        var linked = lib.Add<AddonGroup>();
        var child = lib.Add<AddonGroup>(linked);
        linked.EnableStrategy = AddonGroupEnableStrategy.All;
        var change = RecursiveEnableChange.Apply(lib.Root, [b, child], true, false);
        Assert.Equal(0, change.ChangedCount);
        Assert.True(change.ProtectedGroups);
        Assert.True(a.IsEnabled);
        Assert.False(b.IsEnabled);
        Assert.False(linked.IsEnabled);
    }

    [Fact]
    public async Task UndoSkipsMovedRemovedAndManuallyRetoggledItems()
    {
        await using var lib = new Library();
        var group = lib.Add<AddonGroup>();
        var manual = lib.Add<LocalVpkAddon>(group);
        var moved = lib.Add<LocalVpkAddon>(group);
        var deleted = lib.Add<LocalVpkAddon>(group);
        var untouched = lib.Add<LocalVpkAddon>(group);
        var change = RecursiveEnableChange.Apply(lib.Root, [group], true, false);
        manual.IsEnabled = false;
        manual.IsEnabled = true;
        moved.MoveTo(null);
        await deleted.DestroyAsync();
        Assert.Equal(2, change.Undo());
        Assert.False(group.IsEnabled);
        Assert.False(untouched.IsEnabled);
        Assert.True(manual.IsEnabled);
        Assert.True(moved.IsEnabled);
    }

    [Fact]
    public async Task UndoNeverReplacesNewExclusiveChoiceOrChangesNewLinkedChild()
    {
        await using var lib = new Library();
        var single = lib.Add<AddonGroup>();
        var old = lib.Add<LocalVpkAddon>(single, true);
        var next = lib.Add<LocalVpkAddon>(single);
        single.EnableStrategy = AddonGroupEnableStrategy.Single;
        var linked = lib.Add<AddonGroup>(enabled: true);
        linked.EnableStrategy = AddonGroupEnableStrategy.All;
        var change = RecursiveEnableChange.Apply(lib.Root, [old, linked], false, false);
        Assert.Equal(2, change.ChangedCount);
        next.IsEnabled = true;
        var newChild = lib.Add<LocalVpkAddon>(linked);
        Assert.Equal(0, change.Undo());
        Assert.True(next.IsEnabled);
        Assert.False(old.IsEnabled);
        Assert.False(newChild.IsEnabled);
    }

    [Fact]
    public async Task ClosedLibraryAndSameGuidReplacementAreNotUndoTargets()
    {
        var lib = new Library();
        var node = lib.Add<LocalVpkAddon>();
        var id = node.Id;
        var change = RecursiveEnableChange.Apply(lib.Root, [node], true, false);
        await node.DestroyAsync();
        var replacement = lib.Add<LocalVpkAddon>(enabled: true);
        replacement.Id = id;
        Assert.Equal(0, change.Undo());
        Assert.True(replacement.IsEnabled);
        var last = RecursiveEnableChange.Apply(lib.Root, [replacement], false, false);
        await lib.DisposeAsync();
        Assert.Equal(0, last.Undo());
    }
}

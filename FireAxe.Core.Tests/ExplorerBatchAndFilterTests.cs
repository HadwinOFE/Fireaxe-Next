
using Xunit;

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
}

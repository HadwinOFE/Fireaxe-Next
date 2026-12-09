using Xunit;

namespace FireAxe.Core.Tests;

public class WorkshopUpdatePromptPlannerTests
{
    [Theory]
    // Available update, nothing ignored: prompt.
    [InlineData(true, 200L, false, false, null, true)]
    // Ignored exactly this version: skip.
    [InlineData(true, 200L, false, false, 200L, false)]
    // A newer version than the ignored one: prompt again.
    [InlineData(true, 300L, false, false, 200L, true)]
    // No update problem: no prompt.
    [InlineData(true, null, false, false, null, false)]
    // Missing file only: not an update, no prompt.
    [InlineData(true, 200L, true, false, null, false)]
    // Already downloading/checking: no prompt.
    [InlineData(true, 200L, false, true, null, false)]
    // Invalid node: no prompt.
    [InlineData(false, 200L, false, false, null, false)]
    public void IsPromptCandidate_Matrix(
        bool isValid,
        long? updateTimeUpdated,
        bool hasDownloadRequiredProblem,
        bool isDownloadingOrChecking,
        long? ignoredUpdateTimeUpdated,
        bool expected)
    {
        Assert.Equal(expected, WorkshopUpdatePromptPlanner.IsPromptCandidate(
            isValid, (ulong?)updateTimeUpdated, hasDownloadRequiredProblem,
            isDownloadingOrChecking, (ulong?)ignoredUpdateTimeUpdated));
    }

    [Fact]
    public async Task GetPromptCandidates_FiltersAndSortsByName()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };
        using (root.BlockAutoCheck())
        {
            WorkshopVpkAddon Make(string name, ulong id, ulong? updateTimeUpdated, ulong? ignored = null)
            {
                var addon = AddonNode.Create<WorkshopVpkAddon>(root);
                addon.Name = name;
                addon.PublishedFileId = id;
                addon.IgnoredUpdateTimeUpdated = ignored;
                if (updateTimeUpdated.HasValue)
                {
                    addon.SetProblem(new AddonUpdateAvailableProblem(addon, updateTimeUpdated.Value));
                }
                return addon;
            }

            var beta = Make("Beta", 2, 200);
            var alpha = Make("alpha", 1, 200);
            Make("Ignored", 3, 200, ignored: 200);
            Make("NewerThanIgnored", 4, 300, ignored: 200);
            Make("NoUpdate", 5, null);

            var candidates = WorkshopUpdatePromptPlanner.GetPromptCandidates(
                root.GetDescendants().OfType<WorkshopVpkAddon>());

            Assert.Equal(["alpha", "Beta", "NewerThanIgnored"],
                candidates.Select(addon => addon.Name).ToArray());
            Assert.Same(alpha, candidates[0]);
            Assert.Same(beta, candidates[1]);
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task ChangingPublishedFileId_ClearsIgnoredUpdate()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };
        using (root.BlockAutoCheck())
        {
            var addon = AddonNode.Create<WorkshopVpkAddon>(root);
            addon.Name = "Mod";
            addon.PublishedFileId = 42;
            addon.IgnoredUpdateTimeUpdated = 200;
            Assert.Equal(200UL, addon.IgnoredUpdateTimeUpdated);

            addon.PublishedFileId = 43;
            Assert.Null(addon.IgnoredUpdateTimeUpdated);
        }
        await root.DisposeAsync();
    }
}

public class IgnoredWorkshopUpdateStatusTests
{
    [Theory]
    // Newer version than the ignored one.
    [InlineData(false, 300L, 200L, false, IgnoredWorkshopUpdateStatus.NewerVersionAvailable)]
    // The ignored version is still pending.
    [InlineData(false, 200L, 200L, false, IgnoredWorkshopUpdateStatus.IgnoredVersionPending)]
    // Downloading/checking wins over the marks.
    [InlineData(true, 300L, 200L, false, IgnoredWorkshopUpdateStatus.InProgress)]
    [InlineData(true, null, 200L, false, IgnoredWorkshopUpdateStatus.InProgress)]
    // Unknown/error problem without an update mark.
    [InlineData(false, null, 200L, true, IgnoredWorkshopUpdateStatus.Unknown)]
    // No marks at all.
    [InlineData(false, null, 200L, false, IgnoredWorkshopUpdateStatus.NoUpdateMarker)]
    public void ClassifyIgnoredUpdate_Matrix(
        bool isDownloadingOrChecking,
        long? updateTimeUpdated,
        long? ignoredUpdateTimeUpdated,
        bool hasUnknownProblem,
        IgnoredWorkshopUpdateStatus expected)
    {
        Assert.Equal(expected, WorkshopUpdatePromptPlanner.ClassifyIgnoredUpdate(
            isDownloadingOrChecking, (ulong?)updateTimeUpdated,
            (ulong?)ignoredUpdateTimeUpdated, hasUnknownProblem));
    }

    [Fact]
    public async Task GetIgnoredUpdates_SortsByStatusPriorityThenName()
    {
        using var temp = new TempDirectory();
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };
        using (root.BlockAutoCheck())
        {
            WorkshopVpkAddon Make(string name, ulong id, ulong? ignored, ulong? updateTimeUpdated = null)
            {
                var addon = AddonNode.Create<WorkshopVpkAddon>(root);
                addon.Name = name;
                addon.PublishedFileId = id;
                addon.IgnoredUpdateTimeUpdated = ignored;
                if (updateTimeUpdated.HasValue)
                {
                    addon.SetProblem(new AddonUpdateAvailableProblem(addon, updateTimeUpdated.Value));
                }
                return addon;
            }

            Make("ZNoMarker", 1, ignored: 200);
            Make("APending", 2, ignored: 200, updateTimeUpdated: 200);
            Make("MNewer", 3, ignored: 200, updateTimeUpdated: 300);
            Make("BNewer", 4, ignored: 200, updateTimeUpdated: 300);
            Make("NotIgnored", 5, ignored: null, updateTimeUpdated: 300);

            var ignored = WorkshopUpdatePromptPlanner.GetIgnoredUpdates(
                root.GetDescendants().OfType<WorkshopVpkAddon>());

            Assert.Equal(["BNewer", "MNewer", "APending", "ZNoMarker"],
                ignored.Select(addon => addon.Name).ToArray());
        }
        await root.DisposeAsync();
    }
}

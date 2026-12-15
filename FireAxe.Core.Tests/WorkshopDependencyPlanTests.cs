using System.Net;
using Newtonsoft.Json;
using Xunit;

namespace FireAxe.Core.Tests;

public class WorkshopDependencyPlanTests
{
    private sealed class DelayedDetails : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Started.TrySetResult();
            await Finish.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixtures.LegacyOk) };
        }
    }

    [Fact]
    public async Task LateResponseForOldIdCannotSupplyOrOverwriteNewDetails()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path, new FakeDownloadService());
        using var block = root.BlockAutoCheck();
        var node = Add(root, 1);
        using var immediate = root.HttpClient;
        var delayed = new DelayedDetails();
        using var slow = new HttpClient(delayed);
        root.HttpClient = slow;
        var previous = node.GetPublishedFileDetailsAsync();
        try
        {
            await delayed.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            root.HttpClient = immediate;
            node.PublishedFileId = 2;
            var current = await node.GetPublishedFileDetailsAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("B", current.Content.Title);
            delayed.Finish.SetResult();
            await previous;
            Assert.Same(current.Content, node.PublishedFileDetailsCache);
        }
        finally { delayed.Finish.TrySetResult(); }
    }

    private static AddonRoot CreateRoot(string path, IDownloadService service) => new()
    {
        DirectoryPath = path,
        DownloadService = service,
        TaskScheduler = TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK, """
            {"response":{"publishedfiledetails":[
              {"publishedfileid":1,"result":1,"consumer_app_id":550,"title":"A","file_url":"https://example.invalid/a.vpk","time_updated":20},
              {"publishedfileid":2,"result":1,"consumer_app_id":550,"title":"B","file_url":"https://example.invalid/b.vpk","time_updated":20},
              {"publishedfileid":3,"result":1,"consumer_app_id":550,"title":"C","file_url":"https://example.invalid/c.vpk","time_updated":20}
            ]}}
            """)),
    };

    private static WorkshopDependencies Items(params ulong[] ids) => new(ids.Select(id =>
        new WorkshopDependency(id, new PublishedFileDetails
        {
            Title = "Part " + id, FileUrl = "https://example.invalid/a.vpk", HasGameId = true
        }, true)).ToArray(), false);

    private static WorkshopVpkAddon Add(AddonRoot root, ulong id, AddonGroup? parent = null)
    {
        var node = AddonNode.Create<WorkshopVpkAddon>(root, parent);
        node.Name = node.Parent.GetUniqueChildName($"Mod {id}");
        node.PublishedFileId = id;
        return node;
    }

    private static Task WaitForChecks(AddonRoot root) =>
        Task.WhenAll(root.GetDescendants().OfType<WorkshopVpkAddon>()
            .Select(node => node.DownloadCheckTask ?? Task.CompletedTask)).WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public async Task ReusesChosenDuplicateAcrossGroupsAndPersistsLinks()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();
        var group = AddonNode.Create<AddonGroup>(root);
        group.Name = "Existing";
        var main = Add(root, 1);
        var manual = Add(root, 17);
        main.AddDependentAddon(manual.Id);
        var other = Add(root, 2);
        var chosen = Add(root, 2, group);
        var plan = new WorkshopDependencyPlan(Items(1, 2, 3), root, null, null);
        Assert.Equal(2, plan.Entries[1].Matches.Count);
        plan.Entries[1].Existing = chosen;
        plan.Entries[2].Selected = false;
        Assert.Same(main, plan.Apply("Unused", true));
        await WaitForChecks(root);
        Assert.Same(group, chosen.Group);
        Assert.False(chosen.IsEnabled);
        Assert.Null(other.VpkFilePath);
        Assert.True(File.Exists(chosen.VpkFilePath));
        Assert.True(File.Exists(main.VpkFilePath));
        Assert.Equal(4, root.Nodes.Count);
        Assert.Equal(new[] { manual.Id, chosen.Id }, main.DependentAddonIds);
        var save = root.CreateSave();
        await using var restored = CreateRoot(temp.Path, new FakeDownloadService());
        using var blocked = restored.BlockAutoCheck();
        restored.LoadSave(save);
        var copy = restored.GetDescendants().OfType<WorkshopVpkAddon>().Single(node => node.Id == main.Id);
        Assert.Equal(new[] { manual.Id, chosen.Id }, copy.DependentAddons.Select(node => node.Id));
    }

    [Fact]
    public async Task ExistingFileWithNewerWorkshopVersionIsNotRedownloadedEvenBeforeFirstCheck()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();
        var main = Add(root, 1);
        main.IsAutoUpdate = true;
        Directory.CreateDirectory(main.FullFilePath);
        string path = Path.Join(main.FullFilePath, "old.vpk");
        File.WriteAllText(path, "unchanged");
        File.WriteAllText(Path.Join(main.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
            JsonConvert.SerializeObject(new WorkshopVpkMetaInfo { CurrentFile = "old.vpk", PublishedFileId = 1, TimeUpdated = 10 }));
        var plan = new WorkshopDependencyPlan(Items(1, 2), root, null, main);
        Assert.Same(main, plan.Apply("Parts", false));
        await WaitForChecks(root);
        Assert.Equal(1, service.DownloadCount);
        Assert.Equal(path, main.VpkFilePath);
        Assert.Contains(main.Problems, problem => problem is AddonUpdateAvailableProblem);
        Assert.Empty(main.DependentAddonIds);
        var part = root.GetDescendants().OfType<WorkshopVpkAddon>().Single(node => node.PublishedFileId == 2);
        Assert.Equal("Parts", part.Group?.Name);
        Assert.True(File.Exists(part.VpkFilePath));
        Assert.Same(main, new WorkshopDependencyPlan(Items(1, 2), root, null, main).Apply("Extra", true));
        await WaitForChecks(root);
        Assert.Equal(1, service.DownloadCount);
        Assert.Equal(2, root.Nodes.Count);
        Assert.Equal(part.Id, Assert.Single(main.DependentAddonIds));
    }

    [Fact]
    public async Task UnconfirmedOrStalePlanCannotMutateLibrary()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();
        var plan = new WorkshopDependencyPlan(Items(1, 2), root, null, null);
        Assert.Empty(root.Nodes);
        var node = Add(root, 2);
        Assert.Null(plan.Apply("New", true));
        var manual = new WorkshopDependencyPlan(Items(1, 3), root, null, node);
        node.PublishedFileId = 9;
        Assert.Null(manual.Apply("New", true));
        Assert.Same(node, Assert.Single(root.Nodes));
        Assert.Equal(9UL, node.PublishedFileId);
        Assert.Equal(0, service.DownloadCount);
    }

    [Fact]
    public async Task FailedDownloadCanBeRetriedWithoutCreatingDuplicateNodes()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Failed);
        await using var root = CreateRoot(temp.Path, service);
        // The test awaits explicit downloads only. Problem changes can otherwise
        // start parent group checks on the thread pool during teardown.
        using var block = root.BlockAutoCheck();
        var plan = new WorkshopDependencyPlan(Items(1, 2), root, null, null);
        var main = plan.Apply("Test", true)!;
        await WaitForChecks(root);
        Assert.Contains(main.Problems, problem => problem is AddonDownloadFailedProblem);
        Assert.Single(main.DependentAddonIds);
        var retry = new WorkshopDependencyPlan(Items(1, 2), root, main.Group, main);
        root.DownloadService = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        Assert.Same(main, retry.Apply(null, true));
        await WaitForChecks(root);
        Assert.Single(root.Nodes);
        Assert.Equal(2, main.Group!.Children.Count);
        Assert.Single(main.DependentAddonIds);
        Assert.DoesNotContain(main.Problems, problem => problem is AddonDownloadFailedProblem);
        Assert.All(main.Group.Children.OfType<WorkshopVpkAddon>(), node => Assert.True(File.Exists(node.VpkFilePath)));
    }
}

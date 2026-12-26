extern alias Gui;

using System.Net;
using Model = Gui::FireAxe.ViewModels.WorkshopDependencyViewModel;
using Texts = Gui::FireAxe.Resources.Texts;
using Newtonsoft.Json;
using Xunit;

namespace FireAxe.Core.Tests;

public class WorkshopDependencyPlanTests
{
    private sealed class KeySettings(string key, bool auto = false) : IAddonRootParentSettings
    {
        public bool IsAutoEnableDependenciesOnCheck => false;
        public bool IsAutoUpdateWorkshopItem => false;
        public bool IsAutoDownloadOnCheck => auto;
        public string SteamApiKey => key;
        public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings => VpkAddonConflictCheckSettings.Default;
    }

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
        HttpClient = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK, $$$"""
            {"response":{"publishedfiledetails":[
              {"publishedfileid":1,"result":1,"consumer_app_id":550,"title":"A","file_url":"https://example.invalid/a.vpk","file_size":{{{WorkshopCheckScannerTests.DownloadSize}}},"time_updated":20},
              {"publishedfileid":2,"result":1,"consumer_app_id":550,"title":"B","file_url":"https://example.invalid/b.vpk","file_size":{{{WorkshopCheckScannerTests.DownloadSize}}},"time_updated":20},
              {"publishedfileid":3,"result":1,"consumer_app_id":550,"title":"C","file_url":"https://example.invalid/c.vpk","file_size":{{{WorkshopCheckScannerTests.DownloadSize}}},"time_updated":20}
            ]}}
            """)),
    };

    private static WorkshopDependency Item(ulong id, string title) => new(id, new PublishedFileDetails
    {
        Title = title, FileUrl = "https://example.invalid/a.vpk", HasGameId = true,
        TimeUpdated = 20, FileSize = (ulong)WorkshopCheckScannerTests.DownloadSize
    }, true);

    private static WorkshopDependencies Items(params ulong[] ids) => new(ids.Select(id => Item(id, "Part " + id)).ToArray(), false);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompactReviewDistinguishesUnknownDependenciesPendingAndRestricted(bool auto)
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path, new FakeDownloadService());
        root.ParentSettings = new KeySettings("", auto);
        var item = Items(1645404411).Items[0] with
        {
            Verified = false, FailureReason = NetworkError.Timeout,
            VerificationReason = WorkshopDependencyVerificationReason.PageTimeout
        };
        Model Single(WorkshopDependency entry, bool recheck = false) => new(new([entry], false), root, null, null, recheck);
        using var model = Single(item);
        Assert.True(model.IsCompactSingleItem && model.IsSingleDependenciesUnknown && model.HasVerificationReason);
        Assert.Equal(Texts.RequiredPageTimeout, model.VerificationReasonText);
        Assert.Equal(Texts.DiscoveryViewDetails, model.ViewTreeButtonText);
        Assert.True(model.ShowCompactSinglePrimaryAction);
        Assert.Equal(!auto, model.ShowCompactSingleExplicitDownload);
        Assert.Equal(auto ? Texts.RequiredSingleAddAndDownload : Texts.RequiredSingle, model.SinglePrimaryActionText);
        using var recheck = Single(item, true);
        Assert.False(recheck.CanSingle);
        Assert.Equal(Texts.RequiredSingleUnknownRecheck, recheck.CompactSingleDescription);
        using var pending = Single(new(1, null, false, WorkshopDependencyLookupStatus.Unverified));
        Assert.True(pending.IsMainPendingDetails && pending.ShowUnverifiedBanner);
        Assert.Equal(Texts.RequiredSingleAddPending, pending.SinglePrimaryActionText);
        Assert.False(pending.ShowCompactSingleExplicitDownload);
        using var restricted = Single(new(1, null, false, WorkshopDependencyLookupStatus.Unavailable)
            { FailureKind = WorkshopMetadataFailureKind.AccessRestricted });
        Assert.True(restricted.IsMainUnavailable);
        Assert.False(restricted.CanSingle || restricted.ShowCompactSingleExplicitDownload);
        using var multi = new Model(Items(1, 2), root, null, null, false);
        Assert.True(multi.IsMultiItem);
        Assert.False(multi.IsCompactSingleItem || multi.ShowCompactSinglePrimaryAction);
        Assert.Equal(Texts.DiscoveryViewTree, multi.ViewTreeButtonText);
    }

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

    [Theory]
    [InlineData("Dark Wood (Extended) Part 1/5", "Dark Wood (Extended) Part 1-5")]
    [InlineData("Part 2/10", "Part 2-10")]
    [InlineData("Part 10/12", "Part 10-12")]
    [InlineData("A/B/C", "A-B-C")]
    [InlineData("A／B//C", "A／B--C")]
    [InlineData("普通模组名称", "普通模组名称")]
    [InlineData("Normal Mod", "Normal Mod")]
    [InlineData("A/B:C*D?E\"F<G>H|I\\J", "A-BCDEFGHIJ")]
    [InlineData("CON", "UNNAMED")]
    [InlineData("?:*", "UNNAMED")]
    public async Task SingleImportPreservesWorkshopTitleAndSanitizesLocalName(string title, string expected)
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path, new FakeDownloadService());
        using var block = root.BlockAutoCheck();
        var item = Item(1, title);
        var plan = new WorkshopDependencyPlan(new([item], false), root, null, null);
        var node = plan.ApplySingle(WorkshopSingleAddDownloadIntent.AddOnly);
        await WaitForChecks(root);

        Assert.Equal(title, item.Details!.Title);
        Assert.Equal(title, item.DisplayTitle);
        Assert.Equal(expected, node?.Name);
    }

    [Fact]
    public async Task DependencyImportStripsPartSuffixBeforeNamingGroupAndResolvesFallbackTitleCollision()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path, new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded));
        using var block = root.BlockAutoCheck();
        var dependencies = new WorkshopDependencies([
            Item(1, "A/B Part 1/5"),
            Item(2, "Part 1-5"),
            new(3, null, false, WorkshopDependencyLookupStatus.Unverified, "Part 1/5")
        ], false);
        using var review = new Model(dependencies, root, null, null, false);
        var main = review.Plan.Apply(review.GroupName, link: true);
        await WaitForChecks(root);

        Assert.Equal("A/B Part 1/5", review.MainRow.Title);
        Assert.Equal("Part 1/5", review.Rows[2].Title);
        Assert.NotNull(main);
        Assert.Equal("A-B", main.Group?.Name);
        Assert.Equal("A-B Part 1-5", main.Name);
        Assert.Equal(["Part 1-5", "Part 1-5(1)"], main.DependentAddons.Select(node => node.Name));
    }

    [Theory]
    [InlineData(true, null, 1)]
    [InlineData(false, null, 0)]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 0)]
    public async Task SingleHonorsDownloadChoice(bool auto, bool? immediate, int downloads)
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        root.ParentSettings = new KeySettings("", auto);
        using var block = root.BlockAutoCheck();
        var node = new WorkshopDependencyPlan(Items(1), root, null, null).ApplySingle(immediate);
        Assert.NotNull(node);
        await WaitForChecks(root);
        Assert.Equal(downloads, service.DownloadCount);
        Assert.Equal(downloads == 0, node.Problems.OfType<AddonDownloadRequiredProblem>().Any());
        if (downloads == 0) return;

        var manual = Add(root, 88);
        node.AddDependentAddon(manual.Id);
        Assert.True(File.Exists(node.VpkFilePath));
        Assert.Same(node, new WorkshopDependencyPlan(Items(1), root, null, null).ApplySingle(true));
        await WaitForChecks(root);
        Assert.Equal([manual.Id], node.DependentAddonIds);
        Assert.Equal(1, service.DownloadCount);
        Assert.Equal(2, root.Nodes.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CommittedDownloadConvergesAcrossGenerationChange(bool newerInstalled, bool retarget)
    {
        using var temp = new TempDirectory();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded, release.Task);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();
        var node = Add(root, 1);
        node.IsEnabled = true;
        node.IgnoredUpdateTimeUpdated = 19;
        await node.CheckDownloadOnlyAsync();
        Assert.Contains(node.Problems, p => p is AddonDownloadRequiredProblem);
        string before = root.ComputeEffectivePushPlanSignature();
        var running = node.DownloadMissingAsync(1);
        string path = await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var metaPath = Path.Join(node.FullFilePath, WorkshopVpkAddon.MetaInfoFileName);
        PublishedFileDetails latest;
        try
        {
            root.UseSteamAnonymousWorkshopApi = true;
            using var old = root.HttpClient;
            root.HttpClient = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK,
                Fixtures.LegacyOk.Replace("Legacy Title", "New generation")));
            latest = (await node.GetPublishedFileDetailsAsync()).Content;
            if (newerInstalled)
            {
                string newer = Path.Join(node.FullFilePath, "newer.vpk");
                File.Copy(path, newer);
                path = newer;
                File.WriteAllText(metaPath, JsonConvert.SerializeObject(new WorkshopVpkMetaInfo
                    { PublishedFileId = 1, CurrentFile = "newer.vpk", TimeUpdated = 30 }));
            }
            if (retarget) node.PublishedFileId = 2;
        }
        finally { release.SetResult(); }
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, service.DownloadCount);
        if (retarget)
        {
            Assert.Null(node.VpkFilePath);
            Assert.Equal(before, root.ComputeEffectivePushPlanSignature());
            return;
        }
        var meta = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaPath))!;
        Assert.Equal(newerInstalled ? 30UL : 20UL, meta.TimeUpdated);
        Assert.Equal(Path.GetFileName(path), meta.CurrentFile);
        Assert.Equal(path, node.VpkFilePath);
        Assert.True(File.Exists(path));
        Assert.NotEqual(before, root.ComputeEffectivePushPlanSignature());
        Assert.Equal(19UL, node.IgnoredUpdateTimeUpdated);
        Assert.Same(latest, node.PublishedFileDetailsCache);
        Assert.Equal("New generation", latest.Title);
        Assert.DoesNotContain(node.Problems, p => p is AddonDownloadRequiredProblem or AddonDownloadFailedProblem or WorkshopVpkNotLoadedProblem);
    }

    [Fact]
    public async Task PendingAddOnlyAndVersionBoundVerificationSurviveSettingsChanges()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();
        var pending = new WorkshopDependencies([new(1, null, false, WorkshopDependencyLookupStatus.Unverified)], false);
        using var review = new Model(pending, root, null, null, false);
        root.ParentSettings = new KeySettings("", true);
        var node = review.Plan.ApplySingle(review.SingleIntent)!;
        await WaitForChecks(root);
        Assert.Equal(0, service.DownloadCount);
        Assert.Contains(node.Problems, p => p is AddonDownloadRequiredProblem);
        var item = Items(1).Items[0] with { Verified = false, VerificationReason = WorkshopDependencyVerificationReason.PageTimeout };
        var plan = new WorkshopDependencyPlan(new([item], false), root, null, null);
        Assert.Same(node, plan.ApplySingle(WorkshopSingleAddDownloadIntent.DownloadNow));
        await WaitForChecks(root);
        Assert.True(node.HasUnverifiedDependencies);
        var path = Path.Join(node.FullFilePath, WorkshopVpkAddon.MetaInfoFileName);
        WorkshopVpkMetaInfo Meta() => JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(path))!;
        Assert.True(Meta().DependenciesUnverified);
        Assert.Equal(20UL, Meta().DependenciesUnverifiedVersion);
        await using var restored = CreateRoot(temp.Path, new FakeDownloadService());
        using var hold = restored.BlockAutoCheck();
        restored.LoadSave(root.CreateSave());
        var copy = Assert.Single(restored.GetDescendants().OfType<WorkshopVpkAddon>());
        Assert.True(copy.HasUnverifiedDependencies);
        Assert.Equal(WorkshopDependencyVerificationReason.PageTimeout, copy.DependenciesVerificationReason);
        node.RecordDependencyVerification(item with { Verified = true });
        Assert.False(node.HasUnverifiedDependencies);
        Assert.Equal(20UL, node.DependenciesVerifiedVersion);
        Assert.Null(Meta().DependenciesUnverified);
        Assert.Equal(20UL, Meta().DependenciesVerifiedVersion);
        node.RecordDependencyVerification(item);
        using var old = root.HttpClient;
        root.HttpClient = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.LegacyOk));
        await node.GetPublishedFileDetailsAsync();
        Assert.True(node.HasUnverifiedDependencies);
        Assert.Equal(WorkshopDependencyVerificationReason.VersionChanged, node.DependenciesVerificationReason);
        Assert.Equal(12345UL, node.DependenciesUnverifiedVersion);
        Assert.Equal(20UL, node.DependenciesVerifiedVersion);
        Assert.True(Meta().DependenciesUnverified);
        Assert.Equal(12345UL, Meta().DependenciesUnverifiedVersion);
        Assert.Equal(20UL, Meta().DependenciesVerifiedVersion);
        node.RecordDependencyVerification(item);
        node.PublishedFileId = 2;
        Assert.False(node.HasUnverifiedDependencies);
        Assert.Null(node.DependenciesVerifiedVersion);
        Assert.Null(node.DependenciesVerificationReason);
        Assert.Equal(1, service.DownloadCount);
    }

    [Fact]
    public async Task PendingSingleChecksWithoutForcingDownload()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();
        var result = new WorkshopDependencies([new(99, null, false, WorkshopDependencyLookupStatus.Unverified)], false);
        var node = new WorkshopDependencyPlan(result, root, null, null).ApplySingle(true);
        Assert.NotNull(node);
        await WaitForChecks(root);
        Assert.Equal(0, service.DownloadCount);
        Assert.Contains(node.Problems, p => p is AddonDetailsUnavailableProblem);
    }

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

    [Fact]
    public async Task UnverifiedMainWithAvailableDependencyCanApplyAndLink()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var oldClient = root.HttpClient;
        using var packClient = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK, $$$"""
            {"response":{"publishedfiledetails":[
              {"publishedfileid":2618683747,"result":1,"consumer_app_id":550,"title":"Content Pack","file_url":"https://example.invalid/pack.vpk","file_size":{{{WorkshopCheckScannerTests.DownloadSize}}},"time_updated":20}
            ]}}
            """));
        root.HttpClient = packClient;
        using var block = root.BlockAutoCheck();
        var unverifiedDeps = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified),
            new(2618683747, new PublishedFileDetails
            {
                Title = "Content Pack", FileUrl = "https://example.invalid/pack.vpk", HasGameId = true, TimeUpdated = 20, FileSize = (ulong)WorkshopCheckScannerTests.DownloadSize
            }, true, WorkshopDependencyLookupStatus.Succeeded)
        ], false);
        var plan = new WorkshopDependencyPlan(unverifiedDeps, root, null, null);
        Assert.True(plan.CanApplyMain);
        Assert.True(plan.Entries[0].Selected);
        Assert.True(plan.Entries[1].Selected);
        var main = plan.Apply("Undead Zone", true);
        Assert.NotNull(main);
        await WaitForChecks(root);
        Assert.Equal(2419345608UL, main!.PublishedFileId);
        Assert.Equal("2419345608", main.Name);
        var pack = main.Group!.Children.OfType<WorkshopVpkAddon>().Single(n => n.PublishedFileId == 2618683747);
        Assert.Equal([pack.Id], main.DependentAddonIds);
        Assert.True(File.Exists(pack.VpkFilePath));

        var unavailableDeps = new WorkshopDependencies(
        [
            new(999, null, false, WorkshopDependencyLookupStatus.Unavailable),
            new(2618683747, new PublishedFileDetails
            {
                Title = "Content Pack", FileUrl = "https://example.invalid/pack.vpk", HasGameId = true, TimeUpdated = 20, FileSize = (ulong)WorkshopCheckScannerTests.DownloadSize
            }, true, WorkshopDependencyLookupStatus.Succeeded)
        ], false);
        var blockedPlan = new WorkshopDependencyPlan(unavailableDeps, root, null, null);
        Assert.False(blockedPlan.CanApplyMain);
        Assert.False(blockedPlan.CanApplySingle);
        Assert.Null(blockedPlan.Apply("Blocked", true));
        Assert.Null(blockedPlan.ApplySingle());
    }

    [Fact]
    public async Task BothUnverified_AddLinkReusesExistingAndCompletesWithKey()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var oldClient = root.HttpClient;
        using var keylessClient = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.Result9));
        root.HttpClient = keylessClient;
        using var block = root.BlockAutoCheck();

        var bothUnverified = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone (Remastered)"),
            new(2618683747, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone [Content Pack]")
        ], false);
        var plan = new WorkshopDependencyPlan(bothUnverified, root, null, null);
        Assert.True(plan.CanApplyMain);
        Assert.True(plan.Entries[0].Selected);
        Assert.True(plan.Entries[1].Selected);
        var main = plan.Apply("Undead Zone", true);
        Assert.NotNull(main);
        await WaitForChecks(root);
        Assert.Equal("The Undead Zone (Remastered)", main!.Name);
        var pack = main.Group!.Children.OfType<WorkshopVpkAddon>().Single(n => n.PublishedFileId == 2618683747);
        Assert.Equal("The Undead Zone [Content Pack]", pack.Name);
        Assert.Equal([pack.Id], main.DependentAddonIds);

        // Now simulate configuring a Steam API key and running check/download on both nodes.
        using var keyedClient = new HttpClient(new StubHttpMessageHandler().Map("IPublishedFileService/GetDetails", HttpStatusCode.OK, $$$"""
            {"response":{"publishedfiledetails":[
              {"publishedfileid":"2419345608","result":1,"consumer_appid":550,"title":"The Undead Zone (Remastered)","url":"https://example.invalid/main.vpk","file_size":{{{WorkshopCheckScannerTests.DownloadSize}}},"time_updated":30},
              {"publishedfileid":"2618683747","result":1,"consumer_appid":550,"title":"The Undead Zone [Content Pack]","url":"https://example.invalid/pack.vpk","file_size":{{{WorkshopCheckScannerTests.DownloadSize}}},"time_updated":30}
            ]}}
            """));
        root.HttpClient = keyedClient;
        root.ParentSettings = new KeySettings("0123456789ABCDEF0123456789ABCDEF");
        await main.DownloadMissingAsync(2419345608);
        await pack.DownloadMissingAsync(2618683747);
        Assert.True(File.Exists(main.VpkFilePath));
        Assert.True(File.Exists(pack.VpkFilePath));

        // Existing dependency in library is reused without creating a duplicate.
        var existingGroup = AddonNode.Create<AddonGroup>(root);
        existingGroup.Name = "Shared";
        var existingDep = Add(root, 9002, existingGroup);
        var withExisting = new WorkshopDependencies(
        [
            new(9001, null, false, WorkshopDependencyLookupStatus.Unverified, "Pending Root"),
            new(9002, null, false, WorkshopDependencyLookupStatus.Unverified, "Existing Dep")
        ], false);
        var reusePlan = new WorkshopDependencyPlan(withExisting, root, null, null);
        int beforeCount = root.GetDescendants().OfType<WorkshopVpkAddon>().Count();
        var reusedMain = reusePlan.Apply("New Group", true);
        Assert.NotNull(reusedMain);
        await WaitForChecks(root);
        Assert.Equal(beforeCount + 1, root.GetDescendants().OfType<WorkshopVpkAddon>().Count());
        Assert.Same(existingGroup, existingDep.Group);
        Assert.Equal([existingDep.Id], reusedMain!.DependentAddonIds);

        // Unverified root with no dependencies can be added via ApplySingle with fallback title.
        var solo = new WorkshopDependencies(
            [new(9003, null, false, WorkshopDependencyLookupStatus.Unverified, "Solo Campaign")], false);
        var soloPlan = new WorkshopDependencyPlan(solo, root, null, null);
        Assert.False(soloPlan.CanApplyMain);
        Assert.True(soloPlan.CanApplySingle);
        var soloNode = soloPlan.ApplySingle();
        Assert.NotNull(soloNode);
        await WaitForChecks(root);
        Assert.Equal(9003UL, soloNode!.PublishedFileId);
        Assert.Equal("Solo Campaign", soloNode.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterleavedDownloadAndVerificationCommitsNeverLoseFields(bool downloadFirst)
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();
        var node = Add(root, 1);
        await node.DownloadMissingAsync(1);
        var metaPath = Path.Join(node.FullFilePath, WorkshopVpkAddon.MetaInfoFileName);
        string v2File = "updated-v2.vpk";
        File.Copy(node.VpkFilePath!, Path.Join(node.FullFilePath, v2File));

        var firstEntered = new ManualResetEventSlim();
        var releaseFirst = new ManualResetEventSlim();
        int hooked = 0;
        WorkshopVpkAddon.BeforeMetaCommitHook = op =>
        {
            string expected = downloadFirst ? "download" : "verify";
            if (op == expected && Interlocked.CompareExchange(ref hooked, 1, 0) == 0)
            {
                firstEntered.Set();
                releaseFirst.Wait(TimeSpan.FromSeconds(5));
            }
        };
        try
        {
            var verifiedItem = Items(1).Items[0] with
            {
                Verified = false,
                VerificationReason = WorkshopDependencyVerificationReason.PageTimeout
            };
            var downloadTask = Task.Run(() => WorkshopVpkAddon.CommitDownloadedMetaInfo(node.FullFilePath, 1, 25UL, v2File));
            Task verifyTask;
            if (downloadFirst)
            {
                Assert.True(firstEntered.Wait(TimeSpan.FromSeconds(5)));
                verifyTask = Task.Run(() => node.RecordDependencyVerification(verifiedItem));
                await Task.Delay(30);
                releaseFirst.Set();
            }
            else
            {
                verifyTask = Task.Run(() => node.RecordDependencyVerification(verifiedItem));
                Assert.True(firstEntered.Wait(TimeSpan.FromSeconds(5)));
                releaseFirst.Set();
            }
            await Task.WhenAll(downloadTask, verifyTask).WaitAsync(TimeSpan.FromSeconds(5));

            // Older download commit must never roll back the newer disk record.
            var rollbackAttempt = WorkshopVpkAddon.CommitDownloadedMetaInfo(node.FullFilePath, 1, 15UL, Path.GetFileName(node.VpkFilePath!));
            Assert.NotNull(rollbackAttempt);
            Assert.Equal(25UL, rollbackAttempt!.TimeUpdated);
            Assert.Equal(v2File, rollbackAttempt.CurrentFile);

            var disk = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaPath))!;
            Assert.Equal(v2File, disk.CurrentFile);
            Assert.Equal(25UL, disk.TimeUpdated);
            Assert.True(disk.DependenciesUnverified);
            Assert.Equal(25UL, disk.DependenciesUnverifiedVersion);
            Assert.Equal(WorkshopDependencyVerificationReason.VersionChanged, disk.DependenciesVerificationReason);
            Assert.Equal(root.ComputeEffectivePushPlanSignature(), root.ComputeEffectivePushPlanSignature());

            await using var restored = CreateRoot(temp.Path, new FakeDownloadService());
            using var hold = restored.BlockAutoCheck();
            restored.LoadSave(root.CreateSave());
            var copy = Assert.Single(restored.GetDescendants().OfType<WorkshopVpkAddon>());
            Assert.True(copy.HasUnverifiedDependencies);
            Assert.Equal(WorkshopDependencyVerificationReason.VersionChanged, copy.DependenciesVerificationReason);
        }
        finally
        {
            releaseFirst.Set();
            WorkshopVpkAddon.BeforeMetaCommitHook = null;
        }
    }

    [Fact]
    public async Task TruncatedAndPendingVerificationStatesPersistDistinctly()
    {
        using var temp = new TempDirectory();
        var service = new WorkshopCheckScannerTests.StubDownloadService(DownloadStatus.Succeeded);
        await using var root = CreateRoot(temp.Path, service);
        using var block = root.BlockAutoCheck();

        // Pending add keeps PendingDetails even after normal details arrive.
        var pending = new WorkshopDependencies([new(501, null, false, WorkshopDependencyLookupStatus.Unverified)], false);
        var pendingNode = new WorkshopDependencyPlan(pending, root, null, null).ApplySingle(WorkshopSingleAddDownloadIntent.AddOnly)!;
        await WaitForChecks(root);
        Assert.True(pendingNode.HasUnverifiedDependencies);
        Assert.Equal(WorkshopDependencyVerificationReason.PendingDetails, pendingNode.DependenciesVerificationReason);
        using var originalHttp = root.HttpClient;
        root.HttpClient = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.LegacyOk));
        await pendingNode.GetPublishedFileDetailsAsync();
        Assert.True(pendingNode.HasUnverifiedDependencies);
        Assert.Equal(WorkshopDependencyVerificationReason.PendingDetails, pendingNode.DependenciesVerificationReason);
        Assert.Null(pendingNode.DependenciesVerifiedVersion);

        // Truncated graph with direct deps verified stores both verified version and Truncated reason.
        using var swappedHttp = root.HttpClient;
        using var v20Http = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK,
            Fixtures.DetailsJson($$"""
                "publishedfileid":"502","result":1,"consumer_app_id":550,"file_url":"https://example.com/502.vpk","title":"Part 502","time_updated":20,"file_size":{{WorkshopCheckScannerTests.DownloadSize}}
                """)));
        root.HttpClient = v20Http;
        var truncatedItem = Items(502).Items[0] with { Verified = true, VerificationReason = WorkshopDependencyVerificationReason.Truncated };
        var truncatedPlan = new WorkshopDependencyPlan(new([truncatedItem], true), root, null, null);
        var truncatedNode = truncatedPlan.ApplySingle(WorkshopSingleAddDownloadIntent.DownloadNow)!;
        await WaitForChecks(root);
        Assert.True(truncatedNode.HasUnverifiedDependencies);
        Assert.Equal(20UL, truncatedNode.DependenciesVerifiedVersion);
        Assert.Equal(20UL, truncatedNode.DependenciesUnverifiedVersion);
        Assert.Equal(WorkshopDependencyVerificationReason.Truncated, truncatedNode.DependenciesVerificationReason);
        var meta = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(
            File.ReadAllText(Path.Join(truncatedNode.FullFilePath, WorkshopVpkAddon.MetaInfoFileName)))!;
        Assert.True(meta.DependenciesUnverified);
        Assert.Equal(20UL, meta.DependenciesVerifiedVersion);
        Assert.Equal(WorkshopDependencyVerificationReason.Truncated, meta.DependenciesVerificationReason);

        await using var restored = CreateRoot(temp.Path, new FakeDownloadService());
        using var hold = restored.BlockAutoCheck();
        restored.LoadSave(root.CreateSave());
        var copy = restored.GetDescendants().OfType<WorkshopVpkAddon>().Single(n => n.PublishedFileId == 502);
        Assert.True(copy.HasUnverifiedDependencies);
        Assert.Equal(20UL, copy.DependenciesVerifiedVersion);
        Assert.Equal(WorkshopDependencyVerificationReason.Truncated, copy.DependenciesVerificationReason);
    }
}

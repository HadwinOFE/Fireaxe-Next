extern alias Gui;

using Newtonsoft.Json;
using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

public class Batch2ReliabilityTests
{
    private static AddonRoot CreateRoot(string dir, string gamePath = "", TaskScheduler? scheduler = null) => new()
    {
        TaskScheduler = scheduler ?? TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()),
        DownloadService = new FakeDownloadService(),
        DirectoryPath = dir,
        GamePath = gamePath,
    };

    private static byte[] BuildMinimalVpkBytes()
    {
        string tmp = Path.Join(Path.GetTempPath(), $"vpk-{Guid.NewGuid():N}.vpk");
        try
        {
            using var pak = new Package();
            pak.AddFile("addoninfo.txt", [1, 2, 3]);
            pak.Write(tmp);
            return File.ReadAllBytes(tmp);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void Deserialize_DisallowedType_ThrowsDeserializationException()
    {
        string malicious1 = """
            {
              "Nodes": [
                {
                  "$type": "System.IO.FileInfo, System.Private.CoreLib",
                  "OriginalPath": "C:\\evil.txt"
                }
              ]
            }
            """;
        Assert.Throws<AddonRootDeserializationException>(() => AddonRoot.Deserialize(malicious1));

        string malicious2 = """
            {
              "Nodes": [
                {
                  "$type": "FireAxe.AddonRoot, FireAxe.Core"
                }
              ]
            }
            """;
        Assert.Throws<AddonRootDeserializationException>(() => AddonRoot.Deserialize(malicious2));
    }

    [Fact]
    public async Task Push_PreservesForeignAddonListEntries_And_AbortsOnCorruptAddonList()
    {
        using var temp = new TempDirectory();
        string gamePath = Path.Join(temp.Path, "game");
        string addonsPath = Path.Join(gamePath, "left4dead2", "addons");
        Directory.CreateDirectory(addonsPath);
        string addonListPath = GamePathUtils.GetAddonListPath(gamePath);
        File.WriteAllText(addonListPath, "\"AddonList\"\n{\n\t\"my_manual_mod.vpk\"\t\"1\"\n}\n");

        var root = CreateRoot(Path.Join(temp.Path, "root"), gamePath);
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "Managed";
            Directory.CreateDirectory(Path.GetDirectoryName(local.FullFilePath)!);
            File.WriteAllBytes(local.FullFilePath, BuildMinimalVpkBytes());
            local.IsEnabled = true;

            var res = root.Push();
            Assert.Equal(1, res.LinkedFileCount);
            Assert.False(res.HasFailures);
            string listText = File.ReadAllText(addonListPath);
            Assert.Contains("my_manual_mod.vpk", listText);
            Assert.Contains("fireaxe_link_1.vpk", listText);

            // Corrupt addonlist.txt: Push must abort, preserve existing links, and quarantine the broken file.
            File.WriteAllText(addonListPath, "\"AddonList\"\n{ broken_unclosed");
            var ex = Assert.Throws<AddonListCorruptedException>(() => root.Push());
            Assert.NotNull(ex.BackupPath);
            Assert.True(File.Exists(ex.BackupPath!));
            Assert.Single(Directory.GetFiles(addonsPath, "fireaxe_link_*.vpk"));
            Assert.Equal("\"AddonList\"\n{ broken_unclosed", File.ReadAllText(addonListPath));
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task WorkshopDependencyOptionsStartUnchecked()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        var result = new WorkshopDependencies([new(1, null, true), new(2, null, true)], false);
        var model = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(result, root, null, null, false);
        Assert.True(model.HasDependencies);
        Assert.False(model.GroupNew);
        Assert.False(model.Link);
        model.GroupNew = model.Link = true;
        Assert.True(model.GroupNew && model.Link);
    }

    [Fact]
    public async Task WorkshopDependencyViewModelDistinguishesUnverifiedFromUnavailable()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        var bothUnverified = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone (Remastered)"),
            new(2618683747, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone [Content Pack]")
        ], false);
        var unverifiedVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(bothUnverified, root, null, null, false);
        Assert.True(unverifiedVm.CanApply);
        Assert.True(unverifiedVm.CanSingle);
        Assert.True(unverifiedVm.Rows[1].CanSelect);
        Assert.Equal("The Undead Zone (Remastered)", unverifiedVm.Rows[0].Title);
        Assert.Equal("The Undead Zone [Content Pack]", unverifiedVm.Rows[1].Title);
        Assert.Equal(Gui::FireAxe.Resources.Texts.RequiredUnverifiedHint, unverifiedVm.Message);
        Assert.Contains(Gui::FireAxe.Resources.Texts.RequiredDetailsUnverified, unverifiedVm.Rows[0].Status);
        Assert.DoesNotContain(Gui::FireAxe.Resources.Texts.RequiredUnavailable, unverifiedVm.Rows[0].Status);
        Assert.Contains("2", unverifiedVm.Summary);

        var soloUnverified = new WorkshopDependencies(
            [new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "Solo Mod")], false);
        var soloVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(soloUnverified, root, null, null, false);
        Assert.False(soloVm.CanApply);
        Assert.True(soloVm.CanSingle);

        var unavailableResult = new WorkshopDependencies(
        [
            new(999, null, false, WorkshopDependencyLookupStatus.Unavailable),
            new(2618683747, null, false, WorkshopDependencyLookupStatus.Unverified, "Pack")
        ], false);
        var unavailableVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(unavailableResult, root, null, null, false);
        Assert.False(unavailableVm.CanApply);
        Assert.False(unavailableVm.CanSingle);
        Assert.False(unavailableVm.Rows[1].CanSelect);
        Assert.Contains(Gui::FireAxe.Resources.Texts.RequiredUnavailable, unavailableVm.Rows[0].Status);
    }

    [Fact]
    public async Task WorkshopDependencyBannerAndQuickActionsWork()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        root.UseThirdPartyWorkshopApi = false;

        // 1. All pending (Unverified): banner visible, button says "Confirm and add", third-party CTA shown.
        var pending = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone (Remastered)"),
            new(2618683747, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone [Content Pack]")
        ], false);
        var pendingVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(pending, root, null, null, false);
        Assert.True(pendingVm.ShowUnverifiedBanner);
        Assert.True(pendingVm.CanEnableThirdParty);
        Assert.False(pendingVm.HasDownloadableSelection);
        Assert.Equal(Gui::FireAxe.Resources.Texts.RequiredApplyPending, pendingVm.ApplyButtonText);
        Assert.False(pendingVm.HasRetryError);
        Assert.Equal(Gui::FireAxe.Resources.Texts.RequiredUnknownSizeTooltip, pendingVm.Rows[0].SizeTooltip);
        Assert.Equal(string.Format(Gui::FireAxe.Resources.Texts.RequiredSummaryPendingOnly, 2, 2), pendingVm.Summary);
        Assert.DoesNotContain("?", pendingVm.Summary);
        Assert.DoesNotContain("0", pendingVm.Summary);
        Assert.DoesNotContain("第三方工坊信息源", Gui::FireAxe.Resources.Texts.RequiredUnverifiedBannerBody);
        Assert.DoesNotContain("待补全节点", Gui::FireAxe.Resources.Texts.RequiredUnverifiedBannerBody);

        // 2. Mixed with downloadable item: button says "Add and download missing files".
        var availableDetails = new PublishedFileDetails
        {
            Title = "Content Pack", FileUrl = "https://example.invalid/pack.vpk", HasGameId = true, TimeUpdated = 20, FileSize = 1024
        };
        var mixed = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone (Remastered)"),
            new(2618683747, availableDetails, true, WorkshopDependencyLookupStatus.Succeeded)
        ], false);
        var mixedVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(mixed, root, null, null, false);
        Assert.True(mixedVm.ShowUnverifiedBanner);
        Assert.True(mixedVm.HasDownloadableSelection);
        Assert.Equal(Gui::FireAxe.Resources.Texts.RequiredApply, mixedVm.ApplyButtonText);
        Assert.DoesNotContain("?", mixedVm.Summary);

        // 3. Fully verified: banner hidden.
        var verified = new WorkshopDependencies(
        [
            new(1, availableDetails, true, WorkshopDependencyLookupStatus.Succeeded),
            new(2, availableDetails, true, WorkshopDependencyLookupStatus.Succeeded)
        ], false);
        var verifiedVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(verified, root, null, null, false);
        Assert.False(verifiedVm.ShowUnverifiedBanner);
        Assert.Null(verifiedVm.Rows[0].SizeTooltip);
        Assert.Equal(Gui::FireAxe.Resources.Texts.RequiredApply, verifiedVm.ApplyButtonText);

        // 4. Declining third-party confirmation changes nothing and does not retry.
        bool settingEnabled = false;
        bool retried = false;
        bool accepted = await pendingVm.TryEnableThirdPartyAndRetryAsync(
            () => Task.FromResult(false),
            () => settingEnabled = true,
            () => { retried = true; return Task.CompletedTask; });
        Assert.False(accepted);
        Assert.False(settingEnabled);
        Assert.False(root.UseThirdPartyWorkshopApi);
        Assert.True(pendingVm.CanEnableThirdParty);
        Assert.False(retried);

        // 5. Agreeing enables setting & root flag, hides CTA, and triggers retry.
        accepted = await pendingVm.TryEnableThirdPartyAndRetryAsync(
            () => Task.FromResult(true),
            () => settingEnabled = true,
            () => { retried = true; return Task.CompletedTask; });
        Assert.True(accepted);
        Assert.True(settingEnabled);
        Assert.True(root.UseThirdPartyWorkshopApi);
        Assert.False(pendingVm.CanEnableThirdParty);
        Assert.True(retried);

        // 6. Retry failure (HTTP 429) keeps banner visible and surfaces explicit reason.
        var rateLimited = new WorkshopDependencies(
        [
            new(2419345608, null, false, WorkshopDependencyLookupStatus.Unverified, "The Undead Zone (Remastered)",
                NetworkError.Service, System.Net.HttpStatusCode.TooManyRequests)
        ], false);
        var retryVm = new Gui::FireAxe.ViewModels.WorkshopDependencyViewModel(rateLimited, root, null, null, false, isRetry: true);
        Assert.True(retryVm.ShowUnverifiedBanner);
        Assert.True(retryVm.HasRetryError);
        Assert.Contains("429", retryVm.RetryErrorMessage);
    }

    [Theory]
    [InlineData("FFD8FF", ".jpg")]
    [InlineData("89504E47", ".png")]
    [InlineData("474946383761", ".gif")]
    [InlineData("474946383961", ".gif")]
    [InlineData("524946460100000057454250", ".webp")]
    [InlineData("424D", ".bmp")]
    [InlineData("5249464601000000574542", null)]
    [InlineData("474946383861", null)]
    [InlineData("89504E47", ".png", true)]
    public async Task ConversionSniffsPreviewWithoutSourceAndPreservesExistingImage(
        string hex, string? extension, bool existing = false)
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        using var block = root.BlockAutoCheck();
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root);
        workshop.Name = "W";
        workshop.PublishedFileId = 42;
        Directory.CreateDirectory(workshop.FullFilePath);
        File.WriteAllBytes(Path.Join(workshop.FullFilePath, "mod.vpk"), BuildMinimalVpkBytes());
        File.WriteAllText(Path.Join(workshop.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
            """{"PublishedFileId":42,"CurrentFile":"mod.vpk","TimeUpdated":100}""");
        Directory.CreateDirectory(root.CacheDirectoryPath);
        byte[] preview = Convert.FromHexString(hex);
        File.WriteAllBytes(workshop.GetImageCacheFilePath(), preview);
        if (extension == ".webp")
        {
            typeof(WorkshopVpkAddon).GetProperty(nameof(workshop.PreviewSource))!
                .SetValue(workshop, "https://example.invalid/new.webp");
            File.WriteAllText(workshop.GetImageCacheFilePath() + ".source", "stale");
            Assert.False(PreviewFiles.Matches(workshop.GetImageCacheFilePath(), workshop.PreviewSource));
        }
        if (existing) File.WriteAllText(Path.Join(temp.Path, "W.png"), "original");

        var result = await workshop.ConvertToLocalAsync();
        Assert.True(result.IsSucceeded);
        var linked = result.Addon!.ActualImageFilePath;
        if (extension == null) Assert.Null(linked);
        else
        {
            Assert.NotNull(linked);
            Assert.Equal(Path.Join(temp.Path, "W" + extension), linked);
            if (existing) Assert.Equal("original", File.ReadAllText(linked));
            else Assert.Equal(preview, File.ReadAllBytes(linked));
        }
    }

    [Fact]
    public async Task ConvertToLocalAsync_RollbackOnFailure_RestoresVpk()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        WorkshopVpkAddon workshop;
        using (root.BlockAutoCheck())
        {
            workshop = AddonNode.Create<WorkshopVpkAddon>(root);
            workshop.Name = "W";
            workshop.PublishedFileId = 42;
            Directory.CreateDirectory(workshop.FullFilePath);
            string vpkPath = Path.Join(workshop.FullFilePath, "mod.vpk");
            File.WriteAllBytes(vpkPath, BuildMinimalVpkBytes());
            File.WriteAllText(
                Path.Join(workshop.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
                JsonConvert.SerializeObject(new WorkshopVpkMetaInfo
                {
                    PublishedFileId = 42,
                    TimeUpdated = 100,
                    CurrentFile = "mod.vpk",
                }, WorkshopVpkAddon.s_metaInfoJsonSettings));

            Directory.CreateDirectory(root.CacheDirectoryPath);
            File.WriteAllBytes(workshop.GetImageCacheFilePath(), "GIF89a"u8.ToArray());

            // Simulate a mid-flight failure: invalidate root right when destruction begins.
            root.DescendantNodeDestructionStarted += _ => { root.DisposeAsync().AsTask().GetAwaiter().GetResult(); };

            var result = await workshop.ConvertToLocalAsync();
            Assert.Equal(WorkshopVpkAddon.ConvertToLocalStatus.Failed, result.Status);
            Assert.True(File.Exists(vpkPath));
            Assert.False(File.Exists(Path.Join(temp.Path, "W.vpk")));
            Assert.False(File.Exists(Path.Join(temp.Path, "W.gif")));
        }
    }

    [Fact]
    public async Task DestroyWithFileAsync_LockedFile_PropagatesException()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "Locked";
            Directory.CreateDirectory(Path.GetDirectoryName(local.FullFilePath)!);
            File.WriteAllBytes(local.FullFilePath, [1, 2, 3]);

            using var lockStream = new FileStream(local.FullFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            await Assert.ThrowsAnyAsync<IOException>(() => local.DestroyPermanentlyAsync());
        }
        await root.DisposeAsync();
    }

    private sealed class CustomBytesDownloadItem : IDownloadItem
    {
        public CustomBytesDownloadItem(string url, string filePath, byte[] bytes)
        {
            Url = url;
            FilePath = filePath;
            File.WriteAllBytes(filePath, bytes);
        }

        public string Url { get; }
        public string FilePath { get; }
        public long DownloadedBytes => 0;
        public long TotalBytes => 0;
        public double BytesPerSecondSpeed => 0;
        public DownloadStatus Status => DownloadStatus.Succeeded;
        public Exception Exception => new InvalidOperationException();
        public void Pause() { }
        public void Resume() { }
        public void Cancel() { }
        public void Wait() { }
        public Task WaitAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class CustomBytesDownloadService(byte[] bytes) : IDownloadService
    {
        public IDownloadItem Download(string url, string filePath) => new CustomBytesDownloadItem(url, filePath, bytes);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task WorkshopDownload_IntegrityCheck_RejectsBadVpkAndPreservesOldMeta()
    {
        using var temp = new TempDirectory();
        string dir = Path.Join(temp.Path, "Mod.workshop");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Join(dir, "image-cache"), [9]);
        string oldVpk = Path.Join(dir, "old.vpk");
        File.WriteAllBytes(oldVpk, BuildMinimalVpkBytes());
        string metaPath = Path.Join(dir, WorkshopVpkAddon.MetaInfoFileName);
        File.WriteAllText(metaPath, JsonConvert.SerializeObject(new WorkshopVpkMetaInfo
        {
            PublishedFileId = 42,
            TimeUpdated = 100,
            CurrentFile = "old.vpk",
        }, WorkshopVpkAddon.s_metaInfoJsonSettings));

        var snapshot = new WorkshopCheckSnapshot(
            PublishedFileId: 42,
            DirPath: dir,
            MetaInfoPath: metaPath,
            ImageCacheFilePath: Path.Join(dir, "image-cache"),
            CachedDetails: null,
            IsAutoUpdateActually: true,
            IsAutoDownloadOnCheck: true,
            ForceDownload: true,
            RequestAutoSetName: false,
            RequestApplyTagsFromWorkshop: false);

        var detailsJson = JsonConvert.DeserializeObject<PublishedFileDetails>(
            "{\"title\":\"Mod\",\"file_url\":\"https://example.invalid/new.vpk\",\"preview_url\":\"https://example.invalid/p.jpg\",\"time_updated\":200,\"file_size\":\"99999\"}")!;
        Assert.Equal(99999UL, detailsJson.FileSize);

        var hooks = new WorkshopCheckScanHooks
        {
            FetchDetailsAsync = () => Task.FromResult(new GetPublishedFileDetailsResult(detailsJson, GetPublishedFileDetailsResultStatus.Succeeded)),
        };

        // 1. Corrupt non-VPK bytes -> rejected and meta unchanged.
        var badOutcome = await WorkshopCheckScanner.ScanAsync(
            snapshot,
            new HttpClient(new StubHttpMessageHandler()),
            new CustomBytesDownloadService([1, 2, 3, 4]),
            hooks,
            CancellationToken.None);
        Assert.NotNull(badOutcome);
        Assert.Equal(WorkshopDownloadProblemAction.Failed, badOutcome.DownloadProblemAction);
        var metaAfterBad = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaPath), WorkshopVpkAddon.s_metaInfoJsonSettings)!;
        Assert.Equal("old.vpk", metaAfterBad.CurrentFile);

        // 2. Valid VPK but wrong FileSize -> rejected and meta unchanged.
        byte[] validVpk = BuildMinimalVpkBytes();
        var sizeMismatchOutcome = await WorkshopCheckScanner.ScanAsync(
            snapshot,
            new HttpClient(new StubHttpMessageHandler()),
            new CustomBytesDownloadService(validVpk),
            hooks,
            CancellationToken.None);
        Assert.NotNull(sizeMismatchOutcome);
        Assert.Equal(WorkshopDownloadProblemAction.Failed, sizeMismatchOutcome.DownloadProblemAction);
        metaAfterBad = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaPath), WorkshopVpkAddon.s_metaInfoJsonSettings)!;
        Assert.Equal("old.vpk", metaAfterBad.CurrentFile);

        // 3. Matching FileSize + valid VPK -> succeeds and updates meta.
        var goodDetails = JsonConvert.DeserializeObject<PublishedFileDetails>(
            $"{{\"title\":\"Mod\",\"file_url\":\"https://example.invalid/new.vpk\",\"preview_url\":\"https://example.invalid/p.jpg\",\"time_updated\":200,\"file_size\":{validVpk.Length}}}")!;
        var goodOutcome = await WorkshopCheckScanner.ScanAsync(
            snapshot,
            new HttpClient(new StubHttpMessageHandler()),
            new CustomBytesDownloadService(validVpk),
            new WorkshopCheckScanHooks
            {
                FetchDetailsAsync = () => Task.FromResult(new GetPublishedFileDetailsResult(goodDetails, GetPublishedFileDetailsResultStatus.Succeeded)),
            },
            CancellationToken.None);
        Assert.NotNull(goodOutcome);
        Assert.Equal(WorkshopDownloadProblemAction.Clear, goodOutcome.DownloadProblemAction);
        var metaAfterGood = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaPath), WorkshopVpkAddon.s_metaInfoJsonSettings)!;
        Assert.Equal(200UL, metaAfterGood.TimeUpdated);
        Assert.NotEqual("old.vpk", metaAfterGood.CurrentFile);
    }

    [Theory]
    [InlineData("ZIP", new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0x00, 0x00 })]
    [InlineData("ZIP", new byte[] { 0x50, 0x4B, 0x05, 0x06, 0x00, 0x00, 0x00, 0x00 })]
    [InlineData("7Z", new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04 })]
    [InlineData("RAR", new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 })]
    public async Task WorkshopDownload_IntegrityCheck_IdentifiesNonVpkArchiveFormatsAndPreservesOldMeta(string expectedFormat, byte[] payload)
    {
        using var temp = new TempDirectory();
        string dir = Path.Join(temp.Path, "ArchiveMod.workshop");
        Directory.CreateDirectory(dir);
        string oldVpk = Path.Join(dir, "old.vpk");
        File.WriteAllBytes(oldVpk, BuildMinimalVpkBytes());
        string metaPath = Path.Join(dir, WorkshopVpkAddon.MetaInfoFileName);
        File.WriteAllText(metaPath, JsonConvert.SerializeObject(new WorkshopVpkMetaInfo
        {
            PublishedFileId = 3785109042,
            TimeUpdated = 100,
            CurrentFile = "old.vpk",
        }, WorkshopVpkAddon.s_metaInfoJsonSettings));

        var snapshot = new WorkshopCheckSnapshot(
            PublishedFileId: 3785109042,
            DirPath: dir,
            MetaInfoPath: metaPath,
            ImageCacheFilePath: Path.Join(dir, "image-cache"),
            CachedDetails: null,
            IsAutoUpdateActually: true,
            IsAutoDownloadOnCheck: true,
            ForceDownload: true,
            RequestAutoSetName: false,
            RequestApplyTagsFromWorkshop: false);

        var details = JsonConvert.DeserializeObject<PublishedFileDetails>(
            $"{{\"title\":\"ArchiveMod\",\"file_url\":\"https://cdn.steamusercontent.com/ugc/1/2/\",\"preview_url\":\"https://example.invalid/p.jpg\",\"time_updated\":200,\"file_size\":{payload.Length}}}")!;

        var outcome = await WorkshopCheckScanner.ScanAsync(
            snapshot,
            new HttpClient(new StubHttpMessageHandler()),
            new CustomBytesDownloadService(payload),
            new WorkshopCheckScanHooks
            {
                FetchDetailsAsync = () => Task.FromResult(new GetPublishedFileDetailsResult(details, GetPublishedFileDetailsResultStatus.Succeeded)),
            },
            CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal(WorkshopDownloadProblemAction.Failed, outcome.DownloadProblemAction);
        var archiveEx = Assert.IsType<WorkshopNonVpkArchiveException>(outcome.FailedDownloadException);
        Assert.Equal(expectedFormat, archiveEx.ArchiveFormat);
        Assert.NotNull(outcome.FailedDownloadFilePath);
        Assert.True(File.Exists(outcome.FailedDownloadFilePath));
        Assert.True(File.Exists(Path.Join(dir, WorkshopVpkAddon.NonVpkArchiveFileName)));
        Assert.Equal(payload, File.ReadAllBytes(outcome.FailedDownloadFilePath));
        var metaAfter = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaPath), WorkshopVpkAddon.s_metaInfoJsonSettings)!;
        Assert.Equal("old.vpk", metaAfter.CurrentFile);

        // A subsequent check for the same version reuses the retained archive marker and does not re-download.
        int downloadCalls = 0;
        var secondOutcome = await WorkshopCheckScanner.ScanAsync(
            snapshot with { ForceDownload = false },
            new HttpClient(new StubHttpMessageHandler()),
            new CountingDownloadService(payload, () => downloadCalls++),
            new WorkshopCheckScanHooks
            {
                FetchDetailsAsync = () => Task.FromResult(new GetPublishedFileDetailsResult(details, GetPublishedFileDetailsResultStatus.Succeeded)),
            },
            CancellationToken.None);
        Assert.NotNull(secondOutcome);
        Assert.Equal(0, downloadCalls);
        Assert.Equal(WorkshopDownloadProblemAction.Failed, secondOutcome.DownloadProblemAction);
        var secondArchiveEx = Assert.IsType<WorkshopNonVpkArchiveException>(secondOutcome.FailedDownloadException);
        Assert.Equal(expectedFormat, secondArchiveEx.ArchiveFormat);
        Assert.Equal(outcome.FailedDownloadFilePath, secondOutcome.FailedDownloadFilePath);
    }

    private sealed class CountingDownloadService(byte[] payload, Action onDownload) : IDownloadService
    {
        private readonly CustomBytesDownloadService _inner = new(payload);
        public IDownloadItem Download(string url, string filePath)
        {
            onDownload();
            return _inner.Download(url, filePath);
        }
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }

    [Fact]
    public void WorkshopDownload_IntegrityCheck_PlainCorruptBytesRemainGenericInvalidDataException()
    {
        using var temp = new TempDirectory();
        string filePath = Path.Join(temp.Path, "corrupt.vpk");
        byte[] payload = [0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02, 0x03, 0x04];
        File.WriteAllBytes(filePath, payload);

        var error = WorkshopCheckScanner.ValidateDownloadedVpkFile(filePath, (ulong)payload.Length);
        Assert.IsType<InvalidDataException>(error);
        Assert.IsNotType<WorkshopNonVpkArchiveException>(error);
    }

    [Fact]
    public async Task AddonDownloadFailedProblem_BlocksAutoRedownload_MatchesExpectedExceptions()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        var node = AddonNode.Create<WorkshopVpkAddon>(root);

        AddonDownloadFailedProblem Create(Exception? ex) => new(node)
        {
            Url = "https://cdn.steamusercontent.com/test",
            FilePath = Path.Join(temp.Path, "test.vpk"),
            Exception = ex,
        };

        Assert.True(Create(new WorkshopNonVpkArchiveException("ZIP", "zip")).BlocksAutoRedownload);
        Assert.True(Create(new NetworkFailure(NetworkError.ProxyAuthentication)).BlocksAutoRedownload);
        Assert.True(Create(new NetworkFailure(NetworkError.Tls)).BlocksAutoRedownload);
        Assert.True(Create(new NetworkFailure(NetworkError.Configuration)).BlocksAutoRedownload);
        Assert.True(Create(new NetworkFailure(NetworkError.Resume)).BlocksAutoRedownload);

        Assert.False(Create(null).BlocksAutoRedownload);
        Assert.False(Create(new InvalidDataException("corrupt")).BlocksAutoRedownload);
        Assert.False(Create(new NetworkFailure(NetworkError.Timeout)).BlocksAutoRedownload);
        Assert.False(Create(new NetworkFailure(NetworkError.Network)).BlocksAutoRedownload);
    }

    private sealed class FailingDownloadItem(string url, string filePath, Exception error) : IDownloadItem
    {
        public string Url => url;
        public string FilePath => filePath;
        public long DownloadedBytes => 0;
        public long TotalBytes => 0;
        public double BytesPerSecondSpeed => 0;
        public DownloadStatus Status => DownloadStatus.Failed;
        public Exception Exception => error;
        public void Pause() { }
        public void Resume() { }
        public void Cancel() { }
        public void Wait() { }
        public Task WaitAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class FailingDownloadService(Exception error) : IDownloadService
    {
        public IDownloadItem Download(string url, string filePath) => new FailingDownloadItem(url, filePath, error);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task WorkshopSaveRawArchive_CopiesLocalRetainedFile_UsesArchiveExtension_AndFallsBackToSteamUrl()
    {
        using var temp = new TempDirectory();
        byte[] zipBytes = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0xAB, 0xCD];
        int downloadCalls = 0;
        await using var root = CreateRoot(temp.Path);
        root.DownloadService = new CountingDownloadService(zipBytes, () => downloadCalls++);
        WorkshopVpkAddon node;
        using (root.BlockAutoCheck())
        {
            node = AddonNode.Create<WorkshopVpkAddon>(root);
            node.PublishedFileId = 3785109042;
        }
        Directory.CreateDirectory(node.FullFilePath);
        string retainedPath = Path.Join(node.FullFilePath, "L4D2Evolved-time_updated-1798282231.vpk");
        File.WriteAllBytes(retainedPath, zipBytes);

        node.SetProblem(new AddonDownloadFailedProblem(node)
        {
            Url = "https://cdn.steamusercontent.com/ugc/11798054166366614968/TEST/",
            FilePath = retainedPath,
            Exception = new WorkshopNonVpkArchiveException("ZIP", "zip"),
        });

        Assert.True(node.CanSaveRawArchive());
        Assert.True(node.IsNonVpkArchiveOnly);
        Assert.Equal(".zip", WorkshopVpkAddon.GetArchiveExtension("ZIP"));
        Assert.Equal(".7z", WorkshopVpkAddon.GetArchiveExtension("7Z"));
        Assert.Equal(".rar", WorkshopVpkAddon.GetArchiveExtension("RAR"));
        Assert.Equal("L4D2Evolved-time_updated-1798282231.zip", node.GetRawArchiveSaveFileName());

        string saveDir = Path.Join(temp.Path, "saved");
        string targetPath = Path.Join(saveDir, "L4D2Evolved-time_updated-1798282231.zip");

        // 1. Copies the retained local archive directly without hitting the download service.
        var first = await node.SaveRawArchiveAsync(targetPath);
        Assert.Equal(DownloadStatus.Succeeded, first.Status);
        Assert.Equal(0, downloadCalls);
        Assert.Equal(zipBytes, File.ReadAllBytes(targetPath));
        Assert.Null(node.VpkFilePath);
        Assert.NotNull(node.GetNonVpkArchiveProblem());
        Assert.Empty(Directory.GetFiles(saveDir, "*.tmp"));

        // 2. Overwrites an existing target path atomically via local copy.
        File.WriteAllBytes(targetPath, [1, 2, 3]);
        var overwrite = await node.SaveRawArchiveAsync(targetPath);
        Assert.Equal(DownloadStatus.Succeeded, overwrite.Status);
        Assert.Equal(0, downloadCalls);
        Assert.Equal(zipBytes, File.ReadAllBytes(targetPath));
        Assert.Empty(Directory.GetFiles(saveDir, "*.tmp"));

        // 3. When the retained file is deleted, falls back to the Steam CDN download.
        File.Delete(retainedPath);
        var fallback = await node.SaveRawArchiveAsync(targetPath);
        Assert.Equal(DownloadStatus.Succeeded, fallback.Status);
        Assert.Equal(1, downloadCalls);
        Assert.Equal(zipBytes, File.ReadAllBytes(targetPath));

        // 4. A failed fallback transfer preserves the existing target file and leaves no temp file.
        root.DownloadService = new FailingDownloadService(new NetworkFailure(NetworkError.Network));
        var failed = await node.SaveRawArchiveAsync(targetPath);
        Assert.Equal(DownloadStatus.Failed, failed.Status);
        Assert.Equal(zipBytes, File.ReadAllBytes(targetPath));
        Assert.Empty(Directory.GetFiles(saveDir, "*.tmp"));

        // 5. Rejects non-Steam URLs when local file is missing.
        node.SetProblem(new AddonDownloadFailedProblem(node)
        {
            Url = "https://example.invalid/not-steam.vpk",
            FilePath = Path.Join(node.FullFilePath, "missing.vpk"),
            Exception = new WorkshopNonVpkArchiveException("ZIP", "zip"),
        });
        var blocked = await node.SaveRawArchiveAsync(targetPath);
        Assert.Equal(DownloadStatus.Failed, blocked.Status);
        Assert.IsType<NetworkFailure>(blocked.Exception);
    }

    [Fact]
    public async Task BackUpIfNeed_Interval_SameContent_MaxRetained_And_FutureFiles()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "A";

            var t0 = new DateTime(2026, 12, 11, 8, 0, 0);
            Assert.True(root.BackUpIfNeed(maxRetainedFileCount: 2, backupIntervalMinutes: 30, overrideCurrentDateTime: t0));
            // Within interval -> skipped.
            Assert.False(root.BackUpIfNeed(2, 30, t0.AddMinutes(10)));
            // Same content after interval -> skipped.
            Assert.False(root.BackUpIfNeed(2, 30, t0.AddMinutes(40)));

            // Place a future-dated backup file; it should be ignored, not block or be deleted.
            string futureFile = Path.Join(root.BackupDirectoryPath, AddonRoot.BuildBackupFileName(t0.AddDays(5)));
            File.WriteAllText(futureFile, "future");

            local.Priority = 1;
            Assert.True(root.BackUpIfNeed(2, 30, t0.AddMinutes(40)));
            local.Priority = 2;
            Assert.True(root.BackUpIfNeed(2, 30, t0.AddMinutes(80)));

            var backups = Directory.GetFiles(root.BackupDirectoryPath, "backup_*.addonroot")
                .Select(Path.GetFileName)
                .OrderBy(n => n)
                .ToArray();
            Assert.Contains(Path.GetFileName(futureFile), backups);
            // Only the newest 2 past backups + 1 future backup remain (total 3).
            Assert.Equal(3, backups.Length);
        }
        await root.DisposeAsync();
    }
}

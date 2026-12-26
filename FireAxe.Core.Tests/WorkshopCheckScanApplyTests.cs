using System.Net;
using Newtonsoft.Json;
using Xunit;

namespace FireAxe.Core.Tests;

public class WorkshopCheckDecisionTests
{
    private static WorkshopVpkMetaInfo Meta(ulong id = 42, ulong timeUpdated = 100) => new()
    {
        PublishedFileId = id,
        TimeUpdated = timeUpdated,
        CurrentFile = "mod.vpk",
    };

    private static WorkshopCheckDecision Decide(
        WorkshopVpkMetaInfo? meta,
        bool currentFileExists = true,
        bool isAutoUpdate = false,
        bool forceDownload = false,
        bool isAutoDownloadOnCheck = false,
        ulong detailsTimeUpdated = 100) =>
        WorkshopCheckScanner.Decide(meta, 42, detailsTimeUpdated, currentFileExists, isAutoUpdate, forceDownload, isAutoDownloadOnCheck);

    [Fact]
    public void NoMeta_NeedsDownload_FileMissing_CheckOnlyByDefault()
    {
        var decision = Decide(null, currentFileExists: false);
        Assert.True(decision.NeedDownload);
        Assert.True(decision.FileMissing);
        Assert.False(decision.UpdateAvailable);
        Assert.True(decision.ShouldDownload);
        Assert.True(decision.IsCheckOnly);
    }

    [Fact]
    public void NoMeta_AutoDownloadOnCheck_Downloads()
    {
        var decision = Decide(null, currentFileExists: false, isAutoDownloadOnCheck: true);
        Assert.True(decision.ShouldDownload);
        Assert.False(decision.IsCheckOnly);
    }

    [Fact]
    public void UpToDate_NoDownload()
    {
        var decision = Decide(Meta());
        Assert.False(decision.NeedDownload);
        Assert.False(decision.UpdateAvailable);
        Assert.False(decision.FileMissing);
        Assert.False(decision.ShouldDownload);
        Assert.False(decision.IsCheckOnly);
    }

    [Fact]
    public void UpdateAvailable_NoAutoUpdate_CheckOnlyUpdateLabel()
    {
        var decision = Decide(Meta(), detailsTimeUpdated: 200);
        Assert.True(decision.UpdateAvailable);
        Assert.False(decision.NeedDownload);
        Assert.False(decision.FileMissing);
        Assert.False(decision.ShouldDownload);
        Assert.True(decision.IsCheckOnly);
    }

    [Fact]
    public void UpdateAvailable_AutoUpdate_NeedsDownload_StillCheckOnly()
    {
        var decision = Decide(Meta(), isAutoUpdate: true, detailsTimeUpdated: 200);
        Assert.True(decision.UpdateAvailable);
        Assert.True(decision.NeedDownload);
        Assert.False(decision.FileMissing);
        Assert.True(decision.ShouldDownload);
        Assert.True(decision.IsCheckOnly);
    }

    [Fact]
    public void UpdateAvailable_AutoDownloadOnCheck_WithoutAutoUpdate_NoDownload()
    {
        // Auto-download-on-check alone does not download an update-only
        // item; needDownload requires auto-update. The item is still
        // marked check-only so the update summary prompt can offer it
        // (#52; previously the mark was silently cleared).
        var decision = Decide(Meta(), isAutoDownloadOnCheck: true, detailsTimeUpdated: 200);
        Assert.True(decision.UpdateAvailable);
        Assert.False(decision.ShouldDownload);
        Assert.True(decision.IsCheckOnly);
    }

    [Fact]
    public void MissingCurrentFile_NeedsDownload_FileMissing()
    {
        var decision = Decide(Meta(), currentFileExists: false);
        Assert.True(decision.NeedDownload);
        Assert.True(decision.FileMissing);
        Assert.True(decision.IsCheckOnly);
    }

    [Fact]
    public void MetaIdMismatch_NeedsDownload_FileMissing()
    {
        var decision = Decide(Meta(id: 7));
        Assert.True(decision.NeedDownload);
        Assert.True(decision.FileMissing);
    }

    [Fact]
    public void Collection_NeverDownloads()
    {
        var decision = WorkshopCheckScanner.Decide(null, 42, 100, false, true, true, true, isCollection: true);
        Assert.False(decision.NeedDownload);
        Assert.False(decision.UpdateAvailable);
        Assert.False(decision.FileMissing);
        Assert.False(decision.ShouldDownload);
        Assert.False(decision.IsCheckOnly);
    }

    [Fact]
    public void ForceDownload_AlwaysDownloads_NeverCheckOnly()
    {
        var decision = Decide(Meta(), forceDownload: true);
        Assert.False(decision.NeedDownload);
        Assert.True(decision.ShouldDownload);
        Assert.False(decision.IsCheckOnly);
    }
}

public class WorkshopCheckScannerTests
{
    internal static readonly long DownloadSize = MeasureDownload();

    private static long MeasureDownload()
    {
        using var temp = new TempDirectory();
        string path = Path.Join(temp.Path, "fixture.vpk");
        using var item = new StubDownloadItem("https://example.invalid/a.vpk", path, DownloadStatus.Succeeded);
        return new FileInfo(path).Length;
    }

    private sealed class StubDownloadItem : IDownloadItem
    {
        private readonly Task _completion;
        public StubDownloadItem(string url, string filePath, DownloadStatus status, Task? completion = null)
        {
            _completion = completion ?? Task.CompletedTask;
            Url = url;
            FilePath = filePath;
            Status = status;
            if (status == DownloadStatus.Succeeded)
            {
                using var pak = new SteamDatabase.ValvePak.Package();
                pak.AddFile("addoninfo.txt", [1, 2, 3]);
                pak.Write(filePath);
            }
        }

        public string Url { get; }
        public string FilePath { get; }
        public long DownloadedBytes => 0;
        public long TotalBytes => 0;
        public double BytesPerSecondSpeed => 0;
        public DownloadStatus Status { get; }
        public Exception Exception => new InvalidOperationException("stub failure");
        public void Pause() { }
        public void Resume() { }
        public void Cancel() { }
        public void Wait() { }
        public Task WaitAsync() => _completion;
        public void Dispose() { }
    }

    internal sealed class StubDownloadService(DownloadStatus status, Task? completion = null) : IDownloadService
    {
        public TaskCompletionSource<string> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DownloadCount { get; private set; }

        public IDownloadItem Download(string url, string filePath)
        {
            DownloadCount++;
            var item = new StubDownloadItem(url, filePath, status, completion);
            Started.TrySetResult(filePath);
            return item;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static PublishedFileDetails Details(ulong timeUpdated = 100) => new()
    {
        Title = "Mod",
        FileUrl = "https://example.invalid/mod.vpk",
        PreviewUrl = "https://example.invalid/preview.jpg",
        TimeUpdated = timeUpdated,
        FileSize = (ulong)DownloadSize,
    };

    private static WorkshopCheckSnapshot Snapshot(
        string dir,
        bool forceDownload = false,
        bool isAutoDownloadOnCheck = false) => new(
        PublishedFileId: 42,
        DirPath: dir,
        MetaInfoPath: Path.Join(dir, WorkshopVpkAddon.MetaInfoFileName),
        ImageCacheFilePath: Path.Join(dir, "image-cache"),
        CachedDetails: null,
        IsAutoUpdateActually: false,
        IsAutoDownloadOnCheck: isAutoDownloadOnCheck,
        ForceDownload: forceDownload,
        RequestAutoSetName: false,
        RequestApplyTagsFromWorkshop: false);

    private static WorkshopCheckScanHooks Hooks(GetPublishedFileDetailsResult result) => new()
    {
        FetchDetailsAsync = () => Task.FromResult(result),
    };

    [Fact]
    public async Task RestrictedDetailsBlockForcedDownloadAndPreserveLocalFile()
    {
        using var temp = new TempDirectory();
        using var http = NoHttp();
        var path = Path.Join(temp.Path, "mod.vpk");
        File.WriteAllText(path, "existing");
        var service = new StubDownloadService(DownloadStatus.Failed);
        var outcome = await WorkshopCheckScanner.ScanAsync(
            Snapshot(temp.Path, forceDownload: true) with { CachedDetails = Details() }, http, service,
            Hooks(new(null, GetPublishedFileDetailsResultStatus.Failed,
                failureKind: WorkshopMetadataFailureKind.AccessRestricted)), default);
        Assert.NotNull(outcome);
        Assert.Null(outcome.EffectiveDetails);
        Assert.Null(outcome.Decision);
        Assert.False(outcome.InvalidPublishedFileId);
        Assert.Equal(WorkshopMetadataFailureKind.AccessRestricted, outcome.DetailsFailureKind);
        Assert.Equal(0, service.DownloadCount);
        Assert.Equal("existing", File.ReadAllText(path));
    }

    private static HttpClient NoHttp() => new(new StubHttpMessageHandler());

    private sealed class DelayedCleanupTransport : IVpkTransport
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct) => Task.FromResult<long?>(1);
        public Task<int> ReadSampleAsync(IProxyLease lease, Uri url, int maxBytes, CancellationToken ct)
            => throw new NotSupportedException();

        public async Task TransferAsync(IProxyLease lease, Uri url, string path, long? length,
            IProgress<TransferProgress> progress, ITransferControl control, CancellationToken ct)
        {
            using var file = File.Create(ResumeRecord.Partial(path));
            Started.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally
            {
                Cancelled.SetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task Scan_CancelWaitsForDownloadHandleAndTemporaryFileCleanup()
    {
        using var temp = new TempDirectory();
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Direct, null), "Tests/1");
        var transport = new DelayedCleanupTransport();
        await using var service = new DownloadService(new(), routes, transport);
        using var cancel = new CancellationTokenSource();
        using var http = NoHttp();
        var scan = WorkshopCheckScanner.ScanAsync(Snapshot(temp.Path, forceDownload: true), http, service,
            Hooks(new GetPublishedFileDetailsResult(Details(), GetPublishedFileDetailsResultStatus.Succeeded)), cancel.Token);
        try
        {
            await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancel.Cancel();
            await transport.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(scan.IsCompleted);
            Assert.Single(Directory.GetFiles(temp.Path));
        }
        finally { transport.Release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);
        Assert.Empty(service.ActiveDownloadItems);
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public async Task Scan_CheckOnlyMissingFile_ReportsRequiredWithoutDownloading()
    {
        using var temp = new TempDirectory();
        string dir = Path.Join(temp.Path, "Mod.workshop");
        var downloadService = new StubDownloadService(DownloadStatus.Succeeded);
        Directory.CreateDirectory(dir);
        var handler = new StubHttpMessageHandler().Map("preview.jpg", System.Net.HttpStatusCode.OK, "unused");

        var outcome = await WorkshopCheckScanner.ScanAsync(
            Snapshot(dir),
            new HttpClient(handler),
            downloadService,
            Hooks(new GetPublishedFileDetailsResult(Details(), GetPublishedFileDetailsResultStatus.Succeeded)),
            CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal(WorkshopDownloadProblemAction.CheckOnly, outcome.DownloadProblemAction);
        Assert.True(outcome.Decision!.FileMissing);
        Assert.Equal(0, handler.Hits("preview.jpg"));
        Assert.Equal(0, downloadService.DownloadCount);
        Assert.Null(outcome.MetaInfo);
        Assert.NotNull(outcome.FreshDetails);
    }

    [Fact]
    public async Task Scan_ForceDownload_WritesMetaAndClearsProblems()
    {
        using var temp = new TempDirectory();
        string dir = Path.Join(temp.Path, "Mod.workshop");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Join(dir, "image-cache"), [9]);
        var downloadService = new StubDownloadService(DownloadStatus.Succeeded);

        var outcome = await WorkshopCheckScanner.ScanAsync(
            Snapshot(dir, forceDownload: true),
            NoHttp(),
            downloadService,
            Hooks(new GetPublishedFileDetailsResult(Details(), GetPublishedFileDetailsResultStatus.Succeeded)),
            CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.Equal(WorkshopDownloadProblemAction.Clear, outcome.DownloadProblemAction);
        Assert.Equal(1, downloadService.DownloadCount);
        Assert.NotNull(outcome.MetaInfo);
        Assert.Equal(42UL, outcome.MetaInfo.PublishedFileId);
        Assert.True(File.Exists(Path.Join(dir, outcome.MetaInfo.CurrentFile)));
        var metaOnDisk = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(
            File.ReadAllText(Path.Join(dir, WorkshopVpkAddon.MetaInfoFileName)),
            WorkshopVpkAddon.s_metaInfoJsonSettings);
        Assert.Equal(outcome.MetaInfo.CurrentFile, metaOnDisk!.CurrentFile);
    }

    [Theory]
    [InlineData("Dark Wood (Extended) Part 1/5", "Dark Wood (Extended) Part 1-5")]
    [InlineData("Part 2/10", "Part 2-10")]
    [InlineData(@"maps/../A\B:C?*", "maps-..-ABC")]
    public async Task WorkshopTitleNamesDownloadAndSuggestionWithoutOverwritingManualName(string title, string expected)
    {
        using var temp = new TempDirectory();
        string response = Fixtures.DetailsJson($$"""
            "publishedfileid":"575658578","result":1,"consumer_app_id":550,"title":{{JsonConvert.SerializeObject(title)}},
            "file_url":"https://example.invalid/mod.vpk","time_updated":1724057952,"file_size":{{DownloadSize}}
            """);
        using var http = new HttpClient(new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK, response));
        await using var root = new AddonRoot
        {
            DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.Default,
            HttpClient = http, DownloadService = new StubDownloadService(DownloadStatus.Succeeded)
        };
        using var block = root.BlockAutoCheck();
        var addon = AddonNode.Create<WorkshopVpkAddon>(root);
        addon.Name = "Pending";
        addon.RequestAutoSetName = true;
        addon.PublishedFileId = 575658578;
        await addon.CheckDownloadAsync(forceDownload: true);

        var details = await addon.GetPublishedFileDetailsAllowCacheAsync();
        var suggested = await addon.TryGetSuggestedNameAsync(WorkshopVpkAddon.ForceUseWorkshopTitle);
        var meta = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(
            File.ReadAllText(Path.Join(addon.FullFilePath, WorkshopVpkAddon.MetaInfoFileName)))!;
        var file = Assert.Single(Directory.EnumerateFiles(addon.FullFilePath, "*.vpk"));
        Assert.Same(details, addon.PublishedFileDetailsCache);
        Assert.Equal(title, details?.Title);
        Assert.Equal(file, addon.VpkFilePath);
        Assert.Equal(Path.GetFileName(file), meta.CurrentFile);
        Assert.True(FileSystemUtils.IsPathUnderDirectory(file, addon.FullFilePath));
        Assert.Multiple(
            () => Assert.Equal(expected, addon.Name),
            () => Assert.Equal(expected, suggested),
            () => Assert.Equal($"{expected}-time_updated-1724057952.vpk", meta.CurrentFile));

        addon.Name = "My campaign";
        await addon.CheckDownloadAsync();
        Assert.Equal("My campaign", addon.Name);
        Assert.Equal(Path.Join(addon.FullFilePath, meta.CurrentFile), addon.VpkFilePath);
        using var vpk = File.OpenRead(addon.VpkFilePath!);
        Assert.Equal(DownloadSize, vpk.Length);
    }

    [Fact]
    public async Task Scan_InvalidId_CarriesMetaAndInvalidFlag()
    {
        using var temp = new TempDirectory();
        string dir = Path.Join(temp.Path, "Mod.workshop");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Join(dir, "mod.vpk"), [1]);
        var meta = new WorkshopVpkMetaInfo { PublishedFileId = 42, TimeUpdated = 100, CurrentFile = "mod.vpk" };
        File.WriteAllText(
            Path.Join(dir, WorkshopVpkAddon.MetaInfoFileName),
            JsonConvert.SerializeObject(meta, WorkshopVpkAddon.s_metaInfoJsonSettings));
        var downloadService = new StubDownloadService(DownloadStatus.Succeeded);

        var outcome = await WorkshopCheckScanner.ScanAsync(
            Snapshot(dir),
            NoHttp(),
            downloadService,
            Hooks(new GetPublishedFileDetailsResult(null, GetPublishedFileDetailsResultStatus.InvalidPublishedFileId)),
            CancellationToken.None);

        Assert.NotNull(outcome);
        Assert.True(outcome.InvalidPublishedFileId);
        Assert.Null(outcome.EffectiveDetails);
        Assert.Null(outcome.FreshDetails);
        Assert.Equal(WorkshopDownloadProblemAction.None, outcome.DownloadProblemAction);
        Assert.Equal("mod.vpk", outcome.MetaInfo!.CurrentFile);
        Assert.Equal(0, downloadService.DownloadCount);
    }
}

public class WorkshopCheckFileSizeTests
{
    [Fact]
    public async Task FirstCheck_AppliesFileSizeFromMetaCurrentFile()
    {
        // Regression: CurrentVpkFileName is only backfilled in the workshop
        // check's apply phase, after OnPostCheck snapshotted a null
        // FileSizePath, so FileSize stayed null for the whole session.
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
            var workshop = AddonNode.Create<WorkshopVpkAddon>(root);
            workshop.Name = "Mod";
            workshop.PublishedFileId = 42;
            Directory.CreateDirectory(workshop.FullFilePath);
            await File.WriteAllBytesAsync(Path.Join(workshop.FullFilePath, "mod.vpk"), new byte[123]);
            var meta = new WorkshopVpkMetaInfo { PublishedFileId = 42, TimeUpdated = 100, CurrentFile = "mod.vpk" };
            await File.WriteAllTextAsync(
                Path.Join(workshop.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
                JsonConvert.SerializeObject(meta, WorkshopVpkAddon.s_metaInfoJsonSettings));

            Assert.Null(workshop.FileSize);
            workshop.Check();
            Assert.NotNull(workshop.CheckTask);
            await workshop.CheckTask;

            Assert.Equal(123, workshop.FileSize);
        }
        await root.DisposeAsync();
    }
}

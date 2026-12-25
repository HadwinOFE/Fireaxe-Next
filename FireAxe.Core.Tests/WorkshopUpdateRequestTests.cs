using System.Net;
using Newtonsoft.Json;
using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

public class WorkshopUpdateRequestTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private sealed class Settings : IAddonRootParentSettings
    {
        public bool IsAutoUpdateWorkshopItem => true;
        public bool IsAutoDownloadOnCheck => true;
        public string SteamApiKey => "";
        public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings => VpkAddonConflictCheckSettings.Default;
    }

    // Hold the first transfer after the node publishes it. Any unexpected
    // second transfer finishes immediately so the test can report the count.
    private sealed class Downloads : IDownloadService
    {
        private int _count;
        public int Count => _count;
        public TaskCompletionSource<Item> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDownloadItem Download(string url, string filePath)
        {
            var item = new Item(url, filePath, Started);
            if (Interlocked.Increment(ref _count) > 1) item.Finish(DownloadStatus.Succeeded);
            return item;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Item(string url, string path, TaskCompletionSource<Item> started) : IDownloadItem
    {
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Url => url;
        public string FilePath => path;
        public long DownloadedBytes => 0;
        public long TotalBytes => 0;
        public double BytesPerSecondSpeed => 0;
        public DownloadStatus Status { get; private set; } = DownloadStatus.Preparing;
        public Exception Exception => new IOException("Simulated failure");
        public void Pause() => Status = DownloadStatus.Paused;
        public void Resume() => Status = DownloadStatus.Running;
        public void Cancel() => Finish(DownloadStatus.Cancelled);
        public void Wait() => throw new NotSupportedException();
        public Task WaitAsync()
        {
            started.TrySetResult(this);
            return _finished.Task;
        }
        public void Dispose() { }

        public void Finish(DownloadStatus status)
        {
            if (_finished.Task.IsCompleted) return;
            if (status == DownloadStatus.Succeeded)
            {
                using var pak = new Package();
                pak.AddFile("addoninfo.txt", [1, 2, 3]);
                pak.Write(path);
            }
            Status = status;
            _finished.TrySetResult();
        }
    }

    private sealed class Library : IAsyncDisposable
    {
        private readonly TempDirectory _temp = new();
        public Downloads Service { get; } = new();
        public AddonRoot Root { get; }
        public WorkshopVpkAddon Node { get; }
        public Library()
        {
            var http = new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, HttpStatusCode.OK,
                Fixtures.DetailsJson($$"""
                    "result":1,"consumer_app_id":550,"title":"Component","file_url":"https://example.invalid/a.vpk","time_updated":20,"file_size":{{WorkshopCheckScannerTests.DownloadSize}}
                    """));
            Root = new AddonRoot
            {
                TaskScheduler = TaskScheduler.Default,
                DirectoryPath = _temp.Path,
                HttpClient = new HttpClient(http),
                DownloadService = Service
            };
            using var block = Root.BlockAutoCheck();
            Node = AddonNode.Create<WorkshopVpkAddon>(Root);
            Node.Name = "Component";
            Node.PublishedFileId = 1;
        }

        public void Install(ulong version)
        {
            Directory.CreateDirectory(Node.FullFilePath);
            File.WriteAllText(Path.Join(Node.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
                JsonConvert.SerializeObject(new WorkshopVpkMetaInfo
                {
                    PublishedFileId = 1, CurrentFile = "installed.vpk", TimeUpdated = version
                }));
            using var pak = new Package();
            pak.AddFile("addoninfo.txt", [1, 2, 3]);
            pak.Write(Path.Join(Node.FullFilePath, "installed.vpk"));
        }

        public async ValueTask DisposeAsync()
        {
            Node.DownloadItem?.Cancel();
            var client = Root.HttpClient;
            await Root.DisposeAsync();
            client.Dispose();
            _temp.Dispose();
        }
    }

    [Fact]
    public async Task IgnoringOnlyHidesTheMatchingProblemAndKeepsManualDownload()
    {
        await using var library = new Library();
        library.Install(10);
        var node = library.Node;
        await node.CheckDownloadAsync();
        Assert.Equal(20UL, node.AvailableUpdateTimeUpdated);
        var count = library.Root.ProblemCount;
        node.IgnoredUpdateTimeUpdated = 20;
        Assert.Null(WorkshopUpdatePromptPlanner.GetUpdateAvailableProblem(node));
        Assert.Equal(count - 1, library.Root.ProblemCount);
        Assert.Equal(20UL, node.AvailableUpdateTimeUpdated);
        Assert.True(node.CanRequestUpdate());
        Assert.False(WorkshopUpdatePromptPlanner.IsPromptCandidate(node));
        Assert.Equal(IgnoredWorkshopUpdateStatus.IgnoredVersionPending,
            WorkshopUpdatePromptPlanner.ClassifyIgnoredUpdate(node));
        node.IgnoredUpdateTimeUpdated = null;
        Assert.Equal(count, library.Root.ProblemCount);
        Assert.True(WorkshopUpdatePromptPlanner.IsPromptCandidate(node));
        node.IgnoredUpdateTimeUpdated = 19;
        Assert.NotNull(WorkshopUpdatePromptPlanner.GetUpdateAvailableProblem(node));
        Assert.Equal(IgnoredWorkshopUpdateStatus.NewerVersionAvailable,
            WorkshopUpdatePromptPlanner.ClassifyIgnoredUpdate(node));
    }

    [Fact]
    public async Task QueueTransferAndPauseShareOneRequestAndOneFile()
    {
        await using var library = new Library();
        var node = library.Node;
        await node.CheckDownloadAsync();
        Assert.True(node.CanRequestUpdate());
        var request = node.UpdateIfNeededAsync();
        Assert.False(node.CanRequestUpdate());
        var item = await library.Service.Started.Task.WaitAsync(Timeout);
        Assert.Same(item, node.DownloadItem);
        Assert.Equal(DownloadStatus.Preparing, item.Status);
        Assert.Same(request, node.UpdateIfNeededAsync());
        item.Resume();
        Assert.False(node.CanRequestUpdate());
        Assert.Same(request, node.UpdateIfNeededAsync());
        item.Pause();
        Assert.Same(request, node.UpdateIfNeededAsync());
        Assert.Same(request, node.DownloadMissingAsync(1));
        item.Resume();
        item.Finish(DownloadStatus.Succeeded);
        await request.WaitAsync(Timeout);
        await node.UpdateIfNeededAsync().WaitAsync(Timeout);
        Assert.False(node.CanRequestUpdate());
        Assert.Equal(1, library.Service.Count);
        Assert.Single(Directory.GetFiles(node.FullFilePath, "*.vpk"));
    }

    [Theory]
    [InlineData(DownloadStatus.Cancelled)]
    [InlineData(DownloadStatus.Failed)]
    public async Task JoiningDependencyDownloadDoesNotRetryUntilNewClick(DownloadStatus status)
    {
        await using var library = new Library();
        var node = library.Node;
        var pending = node.DownloadMissingAsync(1);
        var item = await library.Service.Started.Task.WaitAsync(Timeout);
        Assert.Same(pending, node.UpdateIfNeededAsync());
        Assert.Same(pending, node.DownloadMissingAsync(1));
        item.Finish(status);
        await pending.WaitAsync(Timeout);
        Assert.Equal(1, library.Service.Count);
        Assert.True(node.CanRequestUpdate());
        Assert.Null(node.DownloadItem);
        Assert.Equal(status == DownloadStatus.Failed, node.Problems.OfType<AddonDownloadFailedProblem>().Any());
        await node.UpdateIfNeededAsync().WaitAsync(Timeout);
        Assert.Equal(2, library.Service.Count);
        Assert.True(File.Exists(node.VpkFilePath));
        Assert.False(node.CanRequestUpdate());
        Assert.DoesNotContain(node.Problems, problem => problem is AddonDownloadFailedProblem);
    }

    [Fact]
    public async Task AutoDownloadOnCheckDoesNotRepeatAfterManualRequest()
    {
        await using var library = new Library();
        library.Root.ParentSettings = new Settings();
        var active = library.Node.CheckDownloadAsync();
        var item = await library.Service.Started.Task.WaitAsync(Timeout);
        Assert.Same(active, library.Node.UpdateIfNeededAsync());
        item.Finish(DownloadStatus.Succeeded);
        await active.WaitAsync(Timeout);
        Assert.Equal(1, library.Service.Count);
        Assert.Single(Directory.GetFiles(library.Node.FullFilePath, "*.vpk"));
    }

    [Fact]
    public async Task ChangingIdDuringLookupDoesNotDownloadThePreviousItem()
    {
        await using var library = new Library();
        using var block = library.Root.BlockAutoCheck();
        using var previous = library.Root.HttpClient;
        var delayed = new DelayedDetails();
        library.Root.HttpClient = new HttpClient(delayed);
        var request = library.Node.UpdateIfNeededAsync();
        await delayed.Started.Task.WaitAsync(Timeout);
        library.Node.PublishedFileId = 2;
        delayed.Finish.TrySetResult();
        await request.WaitAsync(Timeout);
        Assert.Equal(0, library.Service.Count);
        Assert.Null(library.Node.DownloadItem);

        var next = library.Node.UpdateIfNeededAsync();
        var item = await library.Service.Started.Task.WaitAsync(Timeout);
        item.Finish(DownloadStatus.Succeeded);
        await next.WaitAsync(Timeout);
        Assert.Equal(1, library.Service.Count);
        Assert.True(File.Exists(library.Node.VpkFilePath));
    }

    [Fact]
    public async Task OlderRemoteTimestampDoesNotTriggerDownload()
    {
        await using var library = new Library();
        library.Install(30);
        await library.Node.UpdateIfNeededAsync().WaitAsync(Timeout);
        Assert.Equal(0, library.Service.Count);
        Assert.False(library.Node.CanRequestUpdate());
    }

    [Fact]
    public async Task DeletedLocalFileIsRestoredEvenAtSameVersion()
    {
        await using var library = new Library();
        library.Install(20);
        File.Delete(Path.Join(library.Node.FullFilePath, "installed.vpk"));
        var request = library.Node.UpdateIfNeededAsync();
        var item = await library.Service.Started.Task.WaitAsync(Timeout);
        item.Finish(DownloadStatus.Succeeded);
        await request.WaitAsync(Timeout);
        Assert.Equal(1, library.Service.Count);
        Assert.True(File.Exists(library.Node.VpkFilePath));
    }

    [Fact]
    public async Task CurrentVersionIsSkippedButExplicitRepairStillWorks()
    {
        await using var library = new Library();
        library.Install(20);
        var node = library.Node;
        await node.UpdateIfNeededAsync().WaitAsync(Timeout);
        Assert.Equal(0, library.Service.Count);
        var repair = node.CheckDownloadAsync(forceDownload: true);
        var item = await library.Service.Started.Task.WaitAsync(Timeout);
        item.Finish(DownloadStatus.Succeeded);
        await repair.WaitAsync(Timeout);
        Assert.Equal(1, library.Service.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualRequestDuringReadOnlyCheckDownloadsAvailableUpdateOnce(bool missingOnly)
    {
        await using var library = new Library();
        library.Install(10);
        var node = library.Node;
        node.IsAutoUpdate = false;
        using var previous = library.Root.HttpClient;
        var delayed = new DelayedDetails();
        library.Root.HttpClient = new HttpClient(delayed);
        var check = missingOnly ? node.DownloadMissingAsync(1) : node.CheckDownloadAsync();
        await delayed.Started.Task.WaitAsync(Timeout);
        Assert.Same(check, node.UpdateIfNeededAsync());
        Assert.Same(check, node.UpdateIfNeededAsync());
        delayed.Finish.TrySetResult();
        var item = await library.Service.Started.Task.WaitAsync(Timeout);
        item.Finish(DownloadStatus.Succeeded);
        await check.WaitAsync(Timeout);
        Assert.Equal(1, library.Service.Count);
        Assert.False(node.CanRequestUpdate());
        Assert.Equal(item.FilePath, node.VpkFilePath);
    }

    private sealed class DelayedDetails : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Started.TrySetResult();
            await Finish.Task.WaitAsync(Timeout, token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Fixtures.DetailsJson($$"""
                    "result":1,"consumer_app_id":550,"title":"Component","file_url":"https://example.invalid/a.vpk","time_updated":20,"file_size":{{WorkshopCheckScannerTests.DownloadSize}}
                    """))
            };
        }
    }
}

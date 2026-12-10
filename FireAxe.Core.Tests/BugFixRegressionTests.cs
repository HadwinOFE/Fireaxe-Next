using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class BugFixRegressionTests
{
    private sealed class SingleThreadTaskScheduler : TaskScheduler, IDisposable
    {
        private readonly BlockingCollection<Task> _queue = new();
        private readonly Thread _thread;

        public SingleThreadTaskScheduler()
        {
            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "TestSingleThreadScheduler",
            };
            _thread.Start();
        }

        public int ThreadId => _thread.ManagedThreadId;

        protected override IEnumerable<Task> GetScheduledTasks() => _queue;

        protected override void QueueTask(Task task) => _queue.Add(task);

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued)
            => Environment.CurrentManagedThreadId == _thread.ManagedThreadId && TryExecuteTask(task);

        private void RunLoop()
        {
            foreach (var task in _queue.GetConsumingEnumerable())
            {
                TryExecuteTask(task);
            }
        }

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
            _queue.Dispose();
        }
    }

    private sealed class SlowStubHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Intentionally ignore cancellationToken so DestroyAsync waits on
            // the background fetch and resumes on a thread-pool thread.
            await Task.Delay(80).ConfigureAwait(false);
            string url = request.RequestUri?.ToString() ?? "";
            if (url.Contains(Fixtures.LegacyFragment, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Fixtures.LegacyOk, Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class HeadStubHandler : HttpMessageHandler
    {
        private readonly long _contentLength;

        public HeadStubHandler(long contentLength) => _contentLength = contentLength;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([]),
            };
            response.Content.Headers.ContentLength = _contentLength;
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task ConvertToLocalAsync_AfterWaitingBackgroundTask_CreatesLocalAddonOnRootTaskScheduler()
    {
        using var temp = new TempDirectory();
        using var scheduler = new SingleThreadTaskScheduler();
        var root = new AddonRoot
        {
            TaskScheduler = scheduler,
            HttpClient = new HttpClient(new SlowStubHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };

        Guid originalId = Guid.Empty;
        int? createdOnThreadId = null;

        WorkshopVpkAddon.ConvertToLocalResult result = await Task.Factory.StartNew(
            async () =>
            {
                WorkshopVpkAddon workshop;
                using (root.BlockAutoCheck())
                {
                    workshop = AddonNode.Create<WorkshopVpkAddon>(root);
                    workshop.Name = "MyWorkshopMod";
                    workshop.PublishedFileId = 424242;
                    originalId = workshop.Id;

                    Directory.CreateDirectory(workshop.FullFilePath);
                    string vpkName = "mod.vpk";
                    using (var pak = new Package())
                    {
                        pak.AddFile("readme.txt", "hello"u8.ToArray());
                        pak.Write(Path.Join(workshop.FullFilePath, vpkName));
                    }
                    File.WriteAllText(
                        Path.Join(workshop.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
                        JsonConvert.SerializeObject(new WorkshopVpkMetaInfo
                        {
                            PublishedFileId = 424242,
                            TimeUpdated = 12345,
                            CurrentFile = vpkName,
                        }));
                }

                // Start a background fetch that stays in-flight across DestroyAsync().
                _ = workshop.GetPublishedFileDetailsAsync();

                root.DescendantNodeCreated += node =>
                {
                    if (node is LocalVpkAddon)
                    {
                        createdOnThreadId = Environment.CurrentManagedThreadId;
                    }
                };

                return await workshop.ConvertToLocalAsync().ConfigureAwait(false);
            },
            CancellationToken.None,
            TaskCreationOptions.DenyChildAttach,
            scheduler).Unwrap();

        Assert.True(result.IsSucceeded);
        Assert.NotNull(result.Addon);
        Assert.Equal(originalId, result.Addon.Id);
        Assert.Equal(424242UL, result.Addon.FormerPublishedFileId);
        Assert.Equal(scheduler.ThreadId, createdOnThreadId);

        await root.DisposeAsync();
    }

    [Fact]
    public async Task DownloadService_GetContentLengthAsync_UsesConfiguredProxy()
    {
        var proxy = new WebProxy("http://127.0.0.1:7890");
        var settings = new DownloadServiceSettings { Proxy = proxy };
        IWebProxy? observedProxy = null;

        await using var service = new DownloadService(settings, s =>
        {
            observedProxy = s.Proxy;
            return new HeadStubHandler(25 * 1024 * 1024);
        });

        long length = await service.GetContentLengthAsync("https://example.com/mod.vpk");

        Assert.Same(proxy, observedProxy);
        Assert.Equal(25L * 1024 * 1024, length);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RegexSearch_RespectsIgnoreCaseOption(bool ignoreCase, bool expectMatch)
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
            var node = AddonNode.Create<LocalVpkAddon>(root);
            node.Name = "Ak47_Mod";
        }

        var matched = new List<AddonNode>();
        var options = new AddonNodeSearchOptions
        {
            IsRegex = true,
            IgnoreCase = ignoreCase,
        };
        await AddonNodeSearchUtils.SearchAsync(root.Nodes, "^ak47", options, matched.Add, CancellationToken.None);

        if (expectMatch)
        {
            Assert.Single(matched);
        }
        else
        {
            Assert.Empty(matched);
        }

        await root.DisposeAsync();
    }
}

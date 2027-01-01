extern alias Gui;
using Gui::FireAxe.ViewModels;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class PreviewTests
{
    private static readonly Uri Url = new("https://images.steamusercontent.com/Cover?x=A");

    [Fact]
    public async Task OriginalSurvivesCleanupIdChangeRemoteFailureAndCancellation()
    {
        using var temp = new TempDirectory();
        await using var root = new AddonRoot
        {
            DirectoryPath = temp.Path, TaskScheduler = TaskScheduler.Default,
            DownloadService = new FakeDownloadService(), HttpClient = new HttpClient(new StubHttpMessageHandler())
        };
        using var block = root.BlockAutoCheck();
        var node = AddonNode.Create<WorkshopVpkAddon>(root);
        node.PublishedFileId = 1;
        Directory.CreateDirectory(root.CacheDirectoryPath);
        var file = node.GetImageCacheFilePath();
        File.WriteAllText(file, "old");
        PreviewFiles.RememberSource(file, Url.AbsoluteUri);
        node.ClearCaches();
        node.PublishedFileId = 2;
        Assert.NotEqual(file, node.GetImageCacheFilePath());
        node.PublishedFileId = 1;
        Assert.Equal(PreviewFiles.Hash(Url.AbsoluteUri), File.ReadAllText(file + ".source"));
        Assert.False(PreviewFiles.Matches(file, Url.AbsoluteUri + "new"));
        foreach (var failure in new Exception[] { new HttpRequestException(), new InvalidDataException(), new TaskCanceledException() })
        {
            Assert.Equal("old", await PreviewFiles.WithOriginalFallbackAsync(file,
                () => Task.FromException<string>(failure), path => File.ReadAllTextAsync(path), default));
        }
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PreviewFiles.WithOriginalFallbackAsync<string>(
            file, () => { cancel.Cancel(); return Task.FromCanceled<string>(cancel.Token); },
            path => File.ReadAllTextAsync(path), cancel.Token));
        Assert.True(File.Exists(file));
    }

    private sealed class Routes(Func<CancellationToken, Task<HttpContent>> respond)
        : HttpMessageHandler, IProxyGenerationProvider
    {
        public long Generation = -100;
        public int Calls;
        public int Leases;
        public Func<int, Uri?>? Redirect;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            int call = Interlocked.Increment(ref Calls);
            if (Redirect?.Invoke(call) is { } location)
                return new(System.Net.HttpStatusCode.Redirect) { Headers = { Location = location } };
            return new() { Content = await respond(token) };
        }

        public IProxyLease Acquire() => new Lease(this, new(Generation));

        private sealed class Lease : IProxyLease, INoRedirectLease
        {
            private readonly Routes _owner;
            public ProxyGenerationId GenerationId { get; }
            public HttpClient Http { get; }
            public HttpMessageInvoker NoRedirect { get; }
            public ProxyRoute Route => new(ProxyMode.Direct, null);

            public Lease(Routes owner, ProxyGenerationId id)
            {
                _owner = owner;
                GenerationId = id;
                Http = new(owner, false);
                NoRedirect = new(owner, false);
                Interlocked.Increment(ref owner.Leases);
            }

            public IProxyLease Retain() => new Lease(_owner, GenerationId);
            public void Dispose()
            {
                Http.Dispose();
                NoRedirect.Dispose();
                Interlocked.Decrement(ref _owner.Leases);
            }
        }
    }

    [Theory]
    [InlineData(4096, 160)]
    [InlineData(1024, 96)]
    public async Task LargeFile_DecodesLocalAndStreamedAtDisplaySize(int width, int edge)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDirectory();
        string source = Path.Join(dir.Path, "local.bmp");
        int size = width * width * 3;
        using (var writer = new BinaryWriter(File.Create(source)))
        {
            writer.Write("BM"u8);
            foreach (int field in new[] { size + 54, 0, 54, 40, width, width, 24 << 16 | 1, 0, size, 0, 0, 0, 0 })
                writer.Write(field);
            writer.BaseStream.SetLength(size + 54);
        }
        Assert.Equal(edge, WindowsThumbnail.Decode(source, edge).Width);
        using var routes = new Routes(_ => Task.FromResult<HttpContent>(new StreamContent(File.OpenRead(source))));
        string original = Path.Join(dir.Path, "workshop_image_1");
        var image = await PreviewDownload.UseAsync(routes, Url, dir.Path, async (file, token) =>
        {
            var thumb = WindowsThumbnail.Decode(file, edge);
            await PreviewFiles.SaveOriginalAsync(file, original, Url.AbsoluteUri, edge, token);
            return thumb;
        }, default);
        Assert.Equal(edge * edge * 4, image.Pixels.Length);
        Assert.Equal(size + 54, new FileInfo(original).Length);
        Assert.True(PreviewFiles.Matches(original, Url.AbsoluteUri));
        Assert.False(PreviewFiles.Matches(original, Url.AbsoluteUri.ToLowerInvariant()));
        Assert.False(PreviewFiles.Matches(original, ""));
        var fallback = await PreviewFiles.WithOriginalFallbackAsync(original,
            () => throw new HttpRequestException(), path => Task.FromResult(WindowsThumbnail.Decode(path, edge)), default);
        Assert.Equal(image.Pixels, fallback.Pixels);
        Assert.True(PreviewFiles.Matches(original, Url.AbsoluteUri));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public async Task LegacyCacheAndCustomReplacement_InvalidateOnSourceChange()
    {
        using var dir = new TempDirectory();
        var original = Path.Join(dir.Path, "workshop_image_42");
        var replacement = Path.Join(dir.Path, "custom.png");
        File.WriteAllBytes(original, [1, 2, 3]);
        Assert.True(PreviewFiles.Matches(original, Url.AbsoluteUri));
        PreviewFiles.RememberSource(original, Url.AbsoluteUri);
        var changed = new Uri(Url, "second.png").AbsoluteUri;
        Assert.False(PreviewFiles.Matches(original, changed));
        File.WriteAllBytes(replacement, [4, 5, 6]);
        File.SetLastWriteTimeUtc(replacement, DateTime.UtcNow.AddDays(-1));
        var oldKey = PreviewFiles.Key(replacement, 160);
        File.WriteAllBytes(replacement, [7, 8, 9]);
        Assert.NotEqual(oldKey, PreviewFiles.Key(replacement, 160));
        await PreviewFiles.SaveOriginalAsync(replacement, original, changed, 160, default);
        Assert.True(PreviewFiles.Matches(original, changed));
        Assert.Equal(File.ReadAllBytes(replacement), File.ReadAllBytes(original));
        Assert.DoesNotContain(changed, File.ReadAllText(original + ".source"));
    }

    [Fact]
    public async Task SameGenerationSharesOnlyExactUrls_OneCancellationKeepsOthersAlive()
    {
        using var dir = new TempDirectory();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var routes = new Routes(async token =>
        {
            await release.Task.WaitAsync(token);
            return new StringContent("ok");
        });
        Task<string> Read(Uri uri, CancellationToken ct = default) =>
            PreviewDownload.UseAsync(routes, uri, dir.Path, File.ReadAllTextAsync, ct);
        using var stop = new CancellationTokenSource();
        var first = Read(Url, stop.Token);
        var shared = Read(Url);
        var differentCase = Read(new Uri(Url.AbsoluteUri.ToLowerInvariant()));
        routes.Generation--;
        var next = Read(Url);
        Assert.Equal(3, routes.Calls);
        Assert.Equal(3, routes.Leases);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.SetResult();
        Assert.All(await Task.WhenAll(shared, differentCase, next), text => Assert.Equal("ok", text));
        Assert.Equal(0, routes.Leases);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task LastCancellationAndFailuresCleanUpAndRetry()
    {
        using var dir = new TempDirectory();
        int attempt = 0;
        using var routes = new Routes(async token =>
        {
            switch (++attempt)
            {
                case 1: await Task.Delay(Timeout.Infinite, token); break;
                case 2: throw new HttpRequestException();
            }
            return new StringContent("test");
        });
        Task<string> Read(CancellationToken ct = default) =>
            PreviewDownload.UseAsync(routes, Url, dir.Path, File.ReadAllTextAsync, ct);
        using var stop = new CancellationTokenSource();
        var cancelled = Read(stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        await Assert.ThrowsAsync<HttpRequestException>(() => Read());
        if (OperatingSystem.IsWindows())
            await Assert.ThrowsAsync<InvalidDataException>(() => PreviewDownload.UseAsync(routes, Url, dir.Path,
                (path, _) => Task.FromResult(WindowsThumbnail.Decode(path, 96)), default));
        await Assert.ThrowsAsync<IOException>(() => PreviewDownload.UseAsync<string>(routes, Url, dir.Path,
            (_, _) => throw new IOException("disk full", unchecked((int)0x80070070)), default));
        Assert.Equal("test", await Read());
        Assert.Empty(Directory.GetFiles(dir.Path));
        Assert.Equal(0, routes.Leases);
    }

    [Fact]
    public async Task RapidGroupChange_DiscardsLateImage()
    {
        var first = new TaskCompletionSource<MemoryStream?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int group = 1;
        MemoryStream? shown = null;
        var pending = PreviewPresentation.PublishAsync(first.Task, () => group == 1, image => shown = image, default);
        group = 2;
        using var current = new MemoryStream();
        await PreviewPresentation.PublishAsync(Task.FromResult<MemoryStream?>(current),
            () => group == 2, image => shown = image, default);
        var stale = new MemoryStream();
        first.SetResult(stale);
        await pending;
        Assert.Same(current, shown);
        Assert.False(stale.CanRead);
    }

    private sealed class PausedStream : MemoryStream
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (!Started.Task.IsCompleted && Position == 0)
            {
                Position = 128;
                return 128;
            }
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
    }

    [Fact]
    public async Task CancelDuringBody_ClosesStreamRemovesPartialAndAllowsImmediateRetry()
    {
        using var dir = new TempDirectory();
        var paused = new PausedStream();
        int attempt = 0;
        using var routes = new Routes(_ => Task.FromResult<HttpContent>(
            ++attempt == 1 ? new StreamContent(paused) : new StringContent("new")));
        using var stop = new CancellationTokenSource();
        var first = PreviewDownload.UseAsync(routes, Url, dir.Path, File.ReadAllTextAsync, stop.Token);
        await paused.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(Directory.GetFiles(dir.Path, "*.tmp"));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(paused.CanRead);
        Assert.Equal("new", await PreviewDownload.UseAsync(routes, Url, dir.Path, File.ReadAllTextAsync, default));
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void CapacityEvictsOldest_ReloadAndChangeKey()
    {
        using var dir = new TempDirectory();
        string a = Path.Join(dir.Path, "a.png"), b = Path.Join(dir.Path, "b.png");
        void Store(string path) => PreviewFiles.StoreThumbnail(path, stream => stream.Write([1, 2]), 3);
        Store(a);
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddDays(-1));
        var key = PreviewFiles.Key(a, 96);
        Assert.Equal(key, PreviewFiles.Key(a, 96));
        Assert.Equal("0102", PreviewFiles.LoadThumbnail(a, stream => Convert.ToHexString(new BinaryReader(stream).ReadBytes(2))));
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddDays(-1));
        Store(b);
        Assert.Null(PreviewFiles.LoadThumbnail(a, _ => "hit"));
        Store(a);
        Assert.NotEqual(key, PreviewFiles.Key(a, 96));
        Assert.Throws<IOException>(() => PreviewFiles.StoreThumbnail(b, _ => throw new IOException()));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Theory]
    [InlineData("https://other.invalid/cover", 1)]
    [InlineData("https://127.0.0.1/cover", 1)]
    [InlineData("https://user@images.steamusercontent.com/cover", 1)]
    [InlineData("http://images.steamusercontent.com/cover", 1)]
    [InlineData("/loop", 6)]
    public async Task RejectsUnsafeRedirectOrSixthHop(string destination, int calls)
    {
        using var dir = new TempDirectory();
        using var routes = new Routes(_ => throw new InvalidOperationException())
        {
            Redirect = _ => new Uri(destination, UriKind.RelativeOrAbsolute)
        };
        var error = await Assert.ThrowsAsync<NetworkFailure>(() =>
            PreviewDownload.UseAsync(routes, Url, dir.Path, File.ReadAllTextAsync, default));
        Assert.Equal(NetworkError.InvalidContent, error.Reason);
        Assert.Equal(calls, routes.Calls);
        Assert.Equal(0, routes.Leases);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task FiveRelativeHopsWorkAndCustomPolicyCannotAllowDowngradeAfterUpgrade()
    {
        using var dir = new TempDirectory();
        using var routes = new Routes(_ => Task.FromResult<HttpContent>(new StringContent("ok")))
        {
            Redirect = n => n <= 5 ? new Uri($"/{n}", UriKind.Relative) : null
        };
        Assert.Equal("ok", await PreviewDownload.UseAsync(routes, Url, dir.Path, File.ReadAllTextAsync, default));
        Assert.Equal(6, routes.Calls);
        routes.Redirect = n => n == 7 ? Url : new Uri("http://other.invalid/");
        var error = await Assert.ThrowsAsync<NetworkFailure>(() =>
            PreviewDownload.UseAsync(routes, new Uri("http://first.invalid/"), dir.Path, File.ReadAllTextAsync,
                default, uriPolicy: _ => true));
        Assert.Equal(NetworkError.InvalidContent, error.Reason);
        Assert.Equal(8, routes.Calls);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedHeaderOrStreamCleansPartialAndNeverCallsConsumer(bool header)
    {
        using var dir = new TempDirectory();
        using var routes = new Routes(_ =>
        {
            var content = new StreamContent(new MemoryStream(new byte[65537]));
            content.Headers.ContentLength = header ? 128L * 1024 * 1024 + 1 : 1;
            return Task.FromResult<HttpContent>(content);
        });
        var error = await Assert.ThrowsAsync<NetworkFailure>(() => PreviewDownload.UseAsync<string>(routes,
            Url, dir.Path, (_, _) => throw new InvalidOperationException(), default,
            maxBytes: header ? PreviewDownload.MaxBytes : 65536));
        Assert.Equal(NetworkError.InvalidContent, error.Reason);
        Assert.Equal(0, routes.Leases);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task LoopbackRequiresExplicitTestPolicyAndUsesNoRedirectPool()
    {
        using var dir = new TempDirectory();
        await using var server = new NetworkTransportTests.Server { GetRedirect = "http://10.0.0.1/local" };
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Direct, null), "Tests/1");
        var invalid = await Assert.ThrowsAsync<NetworkFailure>(() =>
            PreviewDownload.UseAsync(routes, server.Endpoint, dir.Path, File.ReadAllTextAsync, default));
        Assert.Equal(NetworkError.InvalidContent, invalid.Reason);
        Assert.Empty(server.Requests);
        invalid = await Assert.ThrowsAsync<NetworkFailure>(() =>
            PreviewDownload.UseAsync(routes, server.Endpoint, dir.Path, File.ReadAllTextAsync,
                default, uriPolicy: uri => uri == server.Endpoint));
        Assert.Equal(NetworkError.InvalidContent, invalid.Reason);
        Assert.Single(server.Requests);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void PruneOnlyOrphansPreservesActiveOriginalsAndUnrelatedNames()
    {
        using var dir = new TempDirectory();
        var active = new HashSet<ulong> { 1, ulong.MaxValue };
        Assert.Equal(0, PreviewFiles.PruneOrphanOriginals(Path.Join(dir.Path, "absent"), active));
        string[] keep = ["1", "1.source", "0001", "18446744073709551615", "18446744073709551616",
            "+2", " 2", "2.tmp", "2.source.tmp", "2.png", "2.source.source", "a", ""];
        string PathFor(string ending) => Path.Join(dir.Path, "workshop_image_" + ending);
        foreach (string name in keep.Concat(["2", "2.source", "3.source", "4"]))
            File.WriteAllText(PathFor(name), "original");
        Assert.Equal(2, PreviewFiles.PruneOrphanOriginals(dir.Path, active));
        Assert.Equal(keep.Select(PathFor).Order(), Directory.GetFiles(dir.Path).Order());
        Assert.Equal(0, PreviewFiles.PruneOrphanOriginals(dir.Path, active));
    }
}

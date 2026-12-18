using FireAxe.ViewModels;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class PreviewTests
{
    private static readonly Uri Url = new("https://example.invalid/Cover?x=A");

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

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            return new() { Content = await respond(token) };
        }

        public IProxyLease Acquire() => new Lease(this, new(Generation));

        private sealed class Lease : IProxyLease
        {
            private readonly Routes _owner;
            public ProxyGenerationId GenerationId { get; }
            public HttpClient Http { get; }
            public ProxyRoute Route => new(ProxyMode.Direct, null);

            public Lease(Routes owner, ProxyGenerationId id)
            {
                _owner = owner;
                GenerationId = id;
                Http = new(owner, false);
                Interlocked.Increment(ref owner.Leases);
            }

            public IProxyLease Retain() => new Lease(_owner, GenerationId);
            public void Dispose()
            {
                Http.Dispose();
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
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken token)
        {
            await destination.WriteAsync(new byte[128], token);
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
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
}

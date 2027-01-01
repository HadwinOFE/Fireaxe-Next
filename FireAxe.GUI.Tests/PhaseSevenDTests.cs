using System.Net;
using System.Reflection;
using AwAUI.Graphics;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using SkiaSharp;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PhaseSevenDTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.Coral);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 95);
        return encoded.ToArray();
    }

    private sealed class ArchiveAddon : LocalVpkAddon
    {
        internal int Opens;
        internal readonly TaskCompletionSource Opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<byte[]?> Read = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<byte[]?> DoGetImageAsync(CancellationToken token)
        {
            Interlocked.Increment(ref Opens);
            Opened.TrySetResult();
            return Read.Task.WaitAsync(Timeout, token);
        }
    }

    [Fact]
    public async Task UnmountDuringDwellSkipsArchiveAndRemountSucceeds()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService(archiveDwellMs: 250);
        var node = AddonNode.Create<ArchiveAddon>(session.Library);
        node.Name = "Archive";
        File.WriteAllBytes(node.FullFilePath, [1]);
        node.Read.SetResult(Picture());
        using (var view = new HeadlessView(AddonCover.For(cache, node, false, 100)))
            Assert.False(cache.PendingWork().IsCompleted);
        await cache.PendingWork().WaitAsync(Timeout);
        Assert.Equal(0, node.Opens);
        Assert.False(cache.TryAcquire(node.FullFilePath, 160, out _, true));
        using var remount = new HeadlessView(AddonCover.For(cache, node, false, 100));
        remount.Until(() => remount.Elements.OfType<ImageElement>().Any(i => i.Content?.Bitmap?.Width == 16));
        Assert.Equal(1, node.Opens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedArchiveAndDecodeSurviveOnlyWhileSubscribed(bool cancelBoth)
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService(archiveDwellMs: 0);
        var node = AddonNode.Create<ArchiveAddon>(session.Library);
        node.Name = "Shared";
        var file = node.FullFilePath;
        File.WriteAllBytes(file, [1]);
        using var a = new CancellationTokenSource();
        using var b = new CancellationTokenSource();
        var first = cache.LoadAsync(file, 160, a.Token, node);
        var second = cache.LoadAsync(file, 160, b.Token, node);
        var large = cache.LoadAsync(file, 500, b.Token, node);
        await node.Opened.Task.WaitAsync(Timeout);
        a.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(second.IsCompleted);
        if (cancelBoth)
        {
            b.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => large);
        }
        node.Read.SetResult(Picture());
        if (!cancelBoth) await Task.WhenAll(second, large).WaitAsync(Timeout);
        await cache.PendingWork().WaitAsync(Timeout);
        foreach (int edge in new[] { 160, 500 })
        {
            if (cancelBoth)
            {
                Assert.False(cache.TryAcquire(file, edge, out _, true));
                await cache.LoadAsync(file, edge, default, node);
            }
            Assert.True(cache.TryAcquire(file, edge, out var entry, true));
            Assert.NotNull(entry);
            entry.Release();
        }
        Assert.Equal(1, node.Opens);
    }

    [Fact]
    public async Task CancelQueuedLocalDecodeAndDrainFailingArchiveWithoutPoisoningRetry()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService(archiveDwellMs: 0);
        var archives = new List<ArchiveAddon>();
        for (int i = 0; i < 2; i++)
        {
            var node = AddonNode.Create<ArchiveAddon>(session.Library);
            node.Name = $"Blocked {i}";
            File.WriteAllBytes(node.FullFilePath, [1]);
            archives.Add(node);
        }
        var loads = archives.Select(n => cache.LoadAsync(n.FullFilePath, 160, default, n)).ToArray();
        await Task.WhenAll(archives.Select(n => n.Opened.Task)).WaitAsync(Timeout);
        var file = Path.Join(session.Library.CacheDirectoryPath, "queued.png");
        File.WriteAllBytes(file, Picture());
        using var consumer = new CancellationTokenSource();
        var queued = cache.LoadAsync(file, 160, consumer.Token);
        var drain = cache.PendingWork();
        consumer.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        archives[0].Read.SetException(new IOException("Synthetic archive error"));
        archives[1].Read.SetResult(Picture());
        await Task.WhenAll(loads.Append(drain)).WaitAsync(Timeout);
        Assert.False(cache.TryAcquire(file, 160, out _));
        await cache.LoadAsync(file, 160, default);
        Assert.True(cache.TryAcquire(file, 160, out var entry));
        Assert.NotNull(entry);
        entry.Release();
    }

    // Pause body delivery after PreviewDownload has created the actual temporary file.
    private sealed class PreviewHandler : HttpMessageHandler
    {
        internal int Requests, Aborted;
        internal readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private sealed class Body(PreviewHandler owner) : MemoryStream(Picture())
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            {
                owner.Reading.TrySetResult();
                try { await owner.Resume.Task.WaitAsync(Timeout, token); }
                catch (OperationCanceledException) { Interlocked.Increment(ref owner.Aborted); throw; }
                return await base.ReadAsync(buffer, token);
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Body(this)) });
        }

        internal void Install(ProxyGenerationProvider routes)
        {
            using var lease = routes.Acquire();
            var preview = (HttpMessageInvoker)lease.GetType().GetProperty("NoRedirect")!.GetValue(lease)!;
            var outer = (DelegatingHandler)typeof(HttpMessageInvoker)
                .GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(preview)!;
            outer.InnerHandler!.Dispose();
            outer.InnerHandler = this;
        }
    }

    private static WorkshopVpkAddon Workshop(AddonRoot root, int id)
    {
        var node = AddonNode.Create<WorkshopVpkAddon>(root);
        node.Name = $"Workshop {id}";
        node.PublishedFileId = (ulong)id;
        typeof(WorkshopVpkAddon).GetProperty(nameof(node.PreviewSource))!
            .SetValue(node, $"https://images.steamusercontent.com/{id}");
        return node;
    }

    [Fact]
    public async Task ScrollPastBeforeDwellMakesNoRequestsOrWrites()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Custom, new Uri("http://127.0.0.1:1")), "CoverTests/1");
        session.Library.ProxyGenerations = routes;
        var http = new PreviewHandler();
        http.Install(routes);
        http.Resume.SetResult();
        using var cache = new ThumbnailCacheService();
        var nodes = Enumerable.Range(101, 60).Select(id => Workshop(session.Library, id)).ToArray();
        foreach (var node in nodes)
        {
            using var consumer = new CancellationTokenSource();
            cache.CheckWorkshop(cache.Resolve(node, false), 160, false, consumer.Token);
            consumer.Cancel();
        }
        await cache.PendingWork().WaitAsync(Timeout);
        Assert.Equal(0, http.Requests);
        var directory = session.Library.CacheDirectoryPath;
        Assert.Empty(Directory.GetFiles(directory, "workshop_image_*"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        cache.CheckWorkshop(cache.Resolve(nodes[0], false), 160, false);
        await cache.PendingWork().WaitAsync(Timeout);
        Assert.Equal(1, http.Requests);
        Assert.True(File.Exists(nodes[0].GetImageCacheFilePath()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LastUnmountAbortsBodyAndRemountBypassesBackoff(bool cancelBoth)
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var routes = new ProxyGenerationProvider(new(ProxyMode.Custom, new Uri("http://127.0.0.1:1")), "CoverTests/1");
        session.Library.ProxyGenerations = routes;
        var http = new PreviewHandler();
        http.Install(routes);
        using var cache = new ThumbnailCacheService(remoteDwellMs: 0);
        using var inspector = new CancellationTokenSource();
        var node = Workshop(session.Library, 101);
        var file = node.GetImageCacheFilePath();
        var directory = session.Library.CacheDirectoryPath;
        using (var view = new HeadlessView(AddonCover.For(cache, node, false, 100)))
        {
            view.WaitForMutation(http.Reading.Task);
            Assert.Single(Directory.GetFiles(directory, "*.tmp"));
            cache.CheckWorkshop(cache.Resolve(node, false), 500, false, inspector.Token);
        }
        Assert.False(cache.PendingWork().IsCompleted);
        if (cancelBoth)
        {
            inspector.Cancel();
            Assert.True(SpinWait.SpinUntil(() => cache.PendingWork().IsCompleted, Timeout));
            Assert.Equal(1, http.Aborted);
            Assert.False(File.Exists(file));
            Assert.False(File.Exists(file + ".source"));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        http.Resume.SetResult();
        using var remount = new HeadlessView(AddonCover.For(cache, node, false, 100));
        remount.Until(() => remount.Elements.OfType<ImageElement>().Any(i => i.Content?.Bitmap?.Width == 16));
        remount.WaitForMutation(cache.PendingWork());
        Assert.Equal(cancelBoth ? 2 : 1, http.Requests);
        Assert.Equal(Picture(), File.ReadAllBytes(file));
        Assert.True(PreviewFiles.Matches(file, node.PreviewSource));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public async Task LruPromotesHitsAndEvictionPreservesMountedBitmap()
    {
        Assert.Equal(32L * 1024 * 1024, Assert.Single(typeof(ThumbnailCacheService)
            .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)).GetParameters()[0].DefaultValue);
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService(2 * 16 * 16 * 4);
        var nodes = Enumerable.Range(101, 4).Select(id => Workshop(session.Library, id)).ToArray();
        var files = nodes.Select(n => n.GetImageCacheFilePath()).ToArray();
        foreach (var path in files) File.WriteAllBytes(path, Picture());
        await cache.LoadAsync(files[0], 160, default);
        await cache.LoadAsync(files[1], 160, default);
        using var view = new HeadlessView(AddonCover.For(cache, nodes[0], true, 100));
        var bitmap = Assert.Single(view.Elements.OfType<ImageElement>()).Content!.Bitmap!;
        view.WaitForMutation(cache.LoadAsync(files[2], 160, default));
        Assert.False(cache.TryAcquire(files[1], 160, out _));
        view.WaitForMutation(cache.LoadAsync(files[3], 160, default));
        Assert.False(cache.TryAcquire(files[0], 160, out _));
        Assert.False(bitmap.IsDisposed);
    }

    [Fact]
    public void SoftwareBoundsRasterBytesAndHardwareKeepsDefaults()
    {
        var defaults = new RenderCacheOptions();
        var gpu = Program.CreateRenderCacheOptions(AppRendererMode.Hardware);
        Assert.Equal(defaults.MaxRasterImageCacheBytes, gpu.MaxRasterImageCacheBytes);
        Assert.Equal(defaults.MaxGpuImageCacheBytes, gpu.MaxGpuImageCacheBytes);
        Assert.Equal(24L * 1024 * 1024, Program.CreateRenderCacheOptions(AppRendererMode.Software).MaxRasterImageCacheBytes);
    }
}

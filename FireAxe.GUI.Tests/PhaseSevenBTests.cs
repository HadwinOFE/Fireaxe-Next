using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using AwAUI;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Views;
using FireAxe.ViewModels;
using SkiaSharp;
using System.IO.Hashing;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed partial class PhaseSevenBTests
{
    private static byte[] Picture(int width, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(width, 3);
        bitmap.Erase(SKColors.Coral);
        using var encoded = bitmap.Encode(format, 95);
        return encoded.ToArray();
    }

    private static WorkshopVpkAddon Workshop(AddonRoot root, ulong id = 101)
    {
        var node = AddonNode.Create<WorkshopVpkAddon>(root);
        node.Name = $"Workshop {id}";
        node.PublishedFileId = id;
        return node;
    }

    private static RefAddonNode Reference(AddonNode target)
    {
        var node = AddonNode.Create<RefAddonNode>(target.Root);
        node.Name = "Link";
        node.SourceAddonId = target.Id;
        return node;
    }

    private static ImageElement[] Images(HeadlessView view) =>
        view.Elements.OfType<ImageElement>().Where(i => i.HasClass("fa-cover-image")).ToArray();

    private static bool Showing(HeadlessView view, int width, int count = 1)
    {
        var images = Images(view);
        return images.Length == count && images.All(i => i.Content?.Bitmap?.Width == width);
    }

    private sealed partial class LocateFixture(ThumbnailCacheService cache, AddonNode node)
        : ToolWindowContent(new AppState())
    {
        protected override Node Build() => LocateButton(node, cache, _ => { }, true);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void ExtensionlessOriginalInTileGridInspectorLocateAndCustomize(SKEncodedImageFormat format)
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var router = new PhaseThreeRouter();
        var node = Workshop(session.Library);
        var file = node.GetImageCacheFilePath();
        File.WriteAllBytes(file, Picture(17, format));
        Assert.False(Path.HasExtension(file));
        if (OperatingSystem.IsWindows())
        {
            try { Assert.Equal(17, WindowsThumbnail.Decode(file, 160).Width); }
            catch (InvalidDataException) when (format == SKEncodedImageFormat.Webp) { /* Optional WIC extension */ }
        }
        Assert.Equal(17, ThumbnailCacheService.DecodeWithoutWic(file, 160)?.Width);
        var state = new AppState { English = AppLocalization.IsEnglish, Animations = false };
        using var shell = new MainAppShell(session, state, router, (_, _) => { }, unattended: true);
        var cache = shell.Thumbs;
        Assert.Equal(file, cache.ResolveCoverPath(node, true));
        using (var locate = new HeadlessView(new LocateFixture(cache, node)))
        {
            locate.Until(() => Showing(locate, 17));
            Assert.Contains(locate.Elements, e => e.HasClass("fa-tool-locate"));
        }
        using (var customize = new HeadlessView(new AddonNodeCustomizeImageWindow(
                   new(session, state, cache, _ => { }, router), node)))
            Assert.True(Showing(customize, 17));

        using var view = new HeadlessView(shell);
        view.Until(() => Showing(view, 17) && view.Elements.Any(e => e.HasClass("fa-tile-cover-wrap")));
        shell.Viewport.Select(0, false, false);
        view.Until(() => Showing(view, 17, 2) && view.Elements.Any(e => e.HasClass("fa-cover-lg")));
        state.ViewKind = AddonNodeListItemViewKind.Grid;
        state.NotifyChanged();
        view.Until(() => Showing(view, 17, 2) && view.Elements.Any(e => e.HasClass("fa-row-icon")));
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-cover-empty"));
    }

    private static byte[] AnimatedWebp => Convert.FromBase64String(
        "UklGRoQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GKAAAAAAAAAAAAAEAAAEAAFAAAAJWUDhMDwAAAC8BQAAABxD9j/4HIqL/AQBBTk1GKAAAAAAAAAAAAAEAAAEAAFAAAAJWUDhMDwAAAC8BQAAABxDR//4HIqL/AQA=");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExtensionlessOriginalAnimatesOnlyInInspector(bool webp)
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        var node = Workshop(session.Library);
        File.WriteAllBytes(node.GetImageCacheFilePath(), webp ? AnimatedWebp : CoverTests.Gif());
        var state = new AppState { English = AppLocalization.IsEnglish, Animations = false };
        using var router = new PhaseThreeRouter();
        using var shell = new MainAppShell(session, state, router, (_, _) => { }, unattended: true);
        using var view = new HeadlessView(shell);
        view.Until(() => Images(view).Length == 1);
        shell.Viewport.Select(0, false, false);
        view.Window.SendActivated(true);
        view.Until(() => Images(view).Length == 2);
        ImageElement Find(string cls) => view.Elements.Single(e => e.HasClass(cls)).Children.OfType<ImageElement>().Single();
        var tile = Find("fa-tile-cover-wrap").Source;
        var first = Find("fa-cover-lg").Source;
        view.Until(() => Find("fa-cover-lg").Source != first);
        var second = Find("fa-cover-lg").Source;
        view.Until(() => Find("fa-cover-lg").Source != second);
        Assert.Same(tile, Find("fa-tile-cover-wrap").Source);
    }

    [Fact]
    public void MountedReferenceRebindsTargetAndHonorsLinkedThenCustomThenOriginal()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService();
        var first = Workshop(session.Library);
        var next = Workshop(session.Library, 102);
        var link = Reference(first);
        File.WriteAllBytes(first.GetImageCacheFilePath(), Picture(11));
        File.WriteAllBytes(next.GetImageCacheFilePath(), Picture(12));
        File.WriteAllBytes(Path.Join(session.Library.DirectoryPath, "custom.png"), Picture(13));
        var sibling = Path.Join(session.Library.DirectoryPath, link.Name + ".jpg");
        var component = AddonCover.For(cache, link, true, 100);
        using (var view = new HeadlessView(component))
        {
            view.Until(() => Showing(view, 11));
            link.SourceAddonId = next.Id;
            Assert.Equal(next.GetImageCacheFilePath(), cache.ResolveCoverPath(link, true));
            view.Until(() => Showing(view, 12));
            next.CustomImagePath = "custom.png";
            view.Until(() => Showing(view, 13));
            next.CustomImagePath = null;
            view.Until(() => Showing(view, 12));
            next.PublishedFileId = 101;
            view.Until(() => Showing(view, 11));
            File.WriteAllBytes(sibling, Picture(14, SKEncodedImageFormat.Jpeg));
            link.CustomImagePath = "custom.png";
            view.Until(() => Showing(view, 14));
            Assert.Equal(sibling, cache.ResolveCoverPath(link, true));
            File.WriteAllBytes(sibling, Picture(15));
            cache.Clear();
            view.Until(() => Showing(view, 15));
        }
        Assert.DoesNotContain(Observers(link), d => d.Target == component);
        Assert.DoesNotContain(Observers(next), d => d.Target == component);
        Assert.DoesNotContain(Observers(first), d => d.Target == component);
    }

    private static Delegate[] Observers(AddonNode node) =>
        (typeof(AddonNode).GetField(nameof(AddonNode.ImageChanged), BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(node) as Action)?.GetInvocationList() ?? [];

    [Fact]
    public void ConvertedLocalAndRefFollowFormerIdAndAnimatedOriginal()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService();
        var node = AddonNode.Create<LocalVpkAddon>(session.Library);
        node.Name = "Converted";
        node.FormerPublishedFileId = 45;
        var original = Path.Join(session.Library.CacheDirectoryPath, "workshop_image_45");
        File.WriteAllBytes(original, Picture(15));
        File.WriteAllBytes(Path.Join(session.Library.CacheDirectoryPath, "workshop_image_46"), AnimatedWebp);
        Assert.Equal(original, cache.ResolveCoverPath(node, false));
        var inspector = AddonCover.For(cache, Reference(node), true, 250, animated: true);
        using var view = new HeadlessView(inspector);
        view.Window.SendActivated(true);
        view.Until(() => Showing(view, 15));
        node.FormerPublishedFileId = 46;
        view.Until(() => inspector.FramesPresented >= 2);
        node.FormerPublishedFileId = null;
        view.Until(() => view.Elements.Any(e => e.HasClass("fa-cover-empty")));
    }

    [Fact]
    public void FolderBadgeTracksTargetCustomCoverWithoutUsingSyntheticFallback()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService();
        cache.EnsureSandboxCovers(profile.Paths.CacheDirectory);
        var group = AddonNode.Create<AddonGroup>(session.Library);
        group.Name = "Folder";
        var link = Reference(group);
        Assert.Null(cache.ResolveCoverPath(group, true));
        Assert.Null(cache.ResolveCoverPath(link, true));
        using var view = new HeadlessView(AddonCover.For(cache, link, true, 100, tile: true));
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-tile-source-badge"));
        File.WriteAllBytes(Path.Join(session.Library.DirectoryPath, "folder-cover.png"), Picture(13));
        group.CustomImagePath = "folder-cover.png";
        view.Until(() => Showing(view, 13) && view.Elements.Any(e => e.HasClass("fa-tile-source-badge")));
        group.CustomImagePath = null;
        view.Until(() => Images(view).Length == 0);
        Assert.DoesNotContain(view.Elements, e => e.HasClass("fa-tile-source-badge"));
    }

    private sealed class CountingAddon : LocalVpkAddon
    {
        internal int Opens;
        protected override Task<byte[]?> DoGetImageAsync(CancellationToken token)
        {
            Interlocked.Increment(ref Opens);
            return base.DoGetImageAsync(token);
        }
    }

    private static void WriteVpk(string path, int width)
    {
        // VPK v1, one root file in the embedded archive (0x7fff).
        var bytes = width == 0 ? "test"u8.ToArray() : Picture(width, SKEncodedImageFormat.Jpeg);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(0x55aa1234u);
        writer.Write(1);
        writer.Write(0);
        writer.Write(width == 0 ? "txt\0 \0addoninfo\0"u8 : "jpg\0 \0addonimage\0"u8);
        writer.Write(Crc32.HashToUInt32(bytes));
        writer.Write((ushort)0);
        writer.Write((ushort)0x7fff);
        writer.Write(0);
        writer.Write(bytes.Length);
        writer.Write(ushort.MaxValue);
        writer.Write(new byte[3]);
        int length = (int)writer.BaseStream.Position - 12;
        writer.Write(bytes);
        writer.Seek(8, SeekOrigin.Begin);
        writer.Write(length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmbeddedVpkSharesReadsCachesEmptyAndRefreshesOnReplacement(bool empty)
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService();
        cache.EnsureSandboxCovers(profile.Paths.CacheDirectory);
        var node = AddonNode.Create<CountingAddon>(session.Library);
        node.Name = "Archive";
        var file = node.FullFilePath;
        WriteVpk(file, empty ? 0 : 18);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => cache.LoadAsync(file, i % 2 == 0 ? 160 : 500, default, node)));
        Assert.Equal(1, node.Opens);
        if (empty) await cache.LoadAsync(file, 500, default, node);
        using (var view = new HeadlessView(AddonCover.For(cache, Reference(node), true, 100)))
        {
            if (empty) Assert.Contains(view.Elements, e => e.HasClass("fa-cover-empty"));
            else Assert.True(Showing(view, 18));
        }
        Assert.Equal(1, node.Opens);
        WriteVpk(file, 19);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
        cache.RefreshPaths();
        using (var view = new HeadlessView(AddonCover.For(cache, node, false, 100)))
            view.Until(() => Showing(view, 19));
        Assert.Equal(2, node.Opens);
        cache.Dispose();
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
    }

    [Fact]
    public void SkiaRejectsTruncatedOversizedAndExcessivePixelCounts()
    {
        using var profile = new TestProfile();
        string path = Path.Join(profile.Paths.CacheDirectory, "workshop_image_29");
        File.WriteAllBytes(path, Picture(20)[..30]);
        Assert.Null(ThumbnailCacheService.DecodeWithoutWic(path, 160));
        File.WriteAllBytes(path, CoverTests.Gif(4000, 4000));
        Assert.Null(ThumbnailCacheService.DecodeWithoutWic(path, 160));
        using (var file = File.Create(path)) file.SetLength(32 * 1024 * 1024 + 1);
        Assert.Null(ThumbnailCacheService.DecodeWithoutWic(path, 160));
    }

    // Core permits HTTPS Steam hosts only. Leave that policy in force and
    // route only this test provider's transports to fixtures before first use.
    private sealed class Loopback : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serve;
        internal readonly ProxyGenerationProvider Routes;
        internal string Url = "https://images.steamusercontent.com/one";
        internal bool NoDetails;
        internal byte[]? Payload = Picture(21);
        internal int Requests, Details;

        internal Loopback()
        {
            _listener.Start();
            var endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
            Routes = new(new(ProxyMode.Custom, endpoint), "CoverTests/1");
            using var lease = Routes.Acquire();
            var preview = (HttpMessageInvoker)lease.GetType().GetProperty("NoRedirect")!.GetValue(lease)!;
            Install(lease.Http, new Metadata(this));
            Install(preview, new RedirectToFixture(endpoint));
            _serve = ServeAsync(_stop.Token);
        }

        // GUI.Tests has no access to Core's internal INoRedirectLease.
        // Read the existing handlers and configure their public InnerHandler.
        private static void Install(HttpMessageInvoker invoker, HttpMessageHandler fixture)
        {
            var outer = (DelegatingHandler)typeof(HttpMessageInvoker)
                .GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(invoker)!;
            outer.InnerHandler!.Dispose();
            outer.InnerHandler = fixture;
        }

        private sealed class Metadata(Loopback owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                // Core probes the workshop page after a result-9 API response.
                if (request.RequestUri?.Host == "steamcommunity.com")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                Interlocked.Increment(ref owner.Details);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(owner.NoDetails
                        ? """{"response":{"publishedfiledetails":[{"publishedfileid":101,"result":9}]}}"""
                        : $$$"""{"response":{"publishedfiledetails":[{"publishedfileid":101,"result":1,"consumer_appid":550,"file_type":0,"title":"Cover","time_updated":20,"file_size":50,"file_url":"https://cdn.steamusercontent.com/item.vpk","preview_url":"{{{owner.Url}}}"}]}}""")
                });
            }
        }

        private sealed class RedirectToFixture(Uri endpoint) : DelegatingHandler(
            new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                request.RequestUri = endpoint;
                return base.SendAsync(request, token);
            }
        }

        private async Task ServeAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
                Interlocked.Increment(ref Requests);
                var payload = Payload;
                string status = payload == null ? "503 Offline" : "200 OK";
                var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: {payload?.Length ?? 0}\r\n\r\n");
                await stream.WriteAsync(headers, ct);
                if (payload != null) await stream.WriteAsync(payload, ct);
            }
        }

        public void Dispose()
        {
            Routes.Dispose();
            _stop.Cancel();
            _listener.Stop();
            try { _serve.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            _stop.Dispose();
        }
    }

    [Fact]
    public void FirstKnownUrlRecoversMountedReferenceAfterUnavailableDetails()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var http = new Loopback { NoDetails = true };
        session.Library.ProxyGenerations = http.Routes;
        using var cache = new ThumbnailCacheService();
        var node = Workshop(session.Library);
        using var view = new HeadlessView(AddonCover.For(cache, Reference(node), false, 100));
        view.WaitForMutation(cache.PendingWork());
        Assert.Equal(1, http.Details);
        Assert.Null(node.PreviewSource);
        Assert.Equal(0, http.Requests);
        http.NoDetails = false;
        view.WaitForMutation(node.GetPublishedFileDetailsAsync());
        view.Until(() => Showing(view, 21));
        Assert.Equal(1, http.Requests);
    }

    [Fact]
    public void MissingOriginalDownloadsOnceAcrossSizesAndRefThenRevalidatesInPlace()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var http = new Loopback();
        session.Library.ProxyGenerations = http.Routes;
        using var cache = new ThumbnailCacheService();
        var node = Workshop(session.Library);
        var path = node.GetImageCacheFilePath();
        var inspector = AddonCover.For(cache, node, false, 250, animated: true);
        using var view = new HeadlessView(new Div { Children =
            { AddonCover.For(cache, node, false, 100), inspector, AddonCover.For(cache, Reference(node), false, 38) } });
        view.Window.SendActivated(true);
        view.Until(() => Showing(view, 21, 3));
        Assert.Equal(1, http.Details);
        Assert.Equal(1, http.Requests);
        Assert.Equal(http.Payload, File.ReadAllBytes(path));
        Assert.Equal(PreviewFiles.Hash(http.Url), File.ReadAllText(path + ".source"));
        http.Url += "-animated";
        http.Payload = AnimatedWebp;
        view.WaitForMutation(node.GetPublishedFileDetailsAsync());
        view.Until(() => Showing(view, 2, 3) && inspector.FramesPresented >= 2);
        Assert.True(PreviewFiles.Matches(path, http.Url));
        Assert.Equal(2, http.Requests);
        Assert.Empty(Directory.GetFiles(session.Library.CacheDirectoryPath, "*.tmp"));
        cache.Dispose();
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StaleOriginalSurvivesOfflineOrBadPayloadAndBacksOff(bool corrupt)
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var http = new Loopback { Payload = corrupt ? [1, 2, 3] : null };
        session.Library.ProxyGenerations = http.Routes;
        using var cache = new ThumbnailCacheService();
        var node = Workshop(session.Library);
        await node.GetPublishedFileDetailsAsync();
        Assert.Equal(http.Url, node.PreviewSource);
        var path = node.GetImageCacheFilePath();
        var bytes = Picture(22);
        File.WriteAllBytes(path, bytes);
        PreviewFiles.RememberSource(path, "old");
        await cache.LoadAsync(path, 160, default);
        for (int i = 0; i < 2; i++)
        {
            using var view = new HeadlessView(AddonCover.For(cache, node, false, 100));
            Assert.True(Showing(view, 22));
            view.WaitForMutation(cache.PendingWork());
            Assert.True(Showing(view, 22));
            Assert.Equal(1, http.Requests);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.True(PreviewFiles.Matches(path, "old"));
        }
        cache.RefreshPaths();
        http.Payload = Picture(23);
        using var retry = new HeadlessView(AddonCover.For(cache, node, false, 100));
        retry.Until(() => Showing(retry, 23));
        Assert.Equal(2, http.Requests);
        Assert.True(PreviewFiles.Matches(path, http.Url));
    }

    [Fact]
    public async Task LegacyOriginalRemembersSourceAndCorruptOriginalIsRepaired()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var http = new Loopback();
        session.Library.ProxyGenerations = http.Routes;
        using var cache = new ThumbnailCacheService();
        var node = Workshop(session.Library);
        await node.GetPublishedFileDetailsAsync();
        var file = node.GetImageCacheFilePath();
        File.WriteAllBytes(file, Picture(20));
        using var view = new HeadlessView(AddonCover.For(cache, node, false, 100));
        view.Until(() => Showing(view, 20) && File.Exists(file + ".source"));
        view.WaitForMutation(cache.PendingWork());
        Assert.True(PreviewFiles.Matches(file, http.Url));
        Assert.Equal(0, http.Requests);
        File.WriteAllBytes(file, [0, 1, 2]);
        cache.Clear();
        view.Until(() => Showing(view, 21));
        Assert.Equal(1, http.Requests);
        Assert.Equal(http.Payload, File.ReadAllBytes(file));
    }

    [Fact]
    public void NoRequestsInSandboxOrWithoutRoutesAndSamplesKeepOriginalDistribution()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var http = new Loopback();
        using var cache = new ThumbnailCacheService();
        cache.EnsureSandboxCovers(profile.Paths.CacheDirectory);
        var node = Workshop(session.Library);
        using (var view = new HeadlessView(AddonCover.For(cache, node, false, 100)))
        {
            view.WaitForMutation(cache.PendingWork());
            Assert.Empty(Images(view));
        }
        session.Library.ProxyGenerations = http.Routes;
        var root = new Div();
        for (ulong id = 101; id < 120; id++)
        {
            var item = id == 101 ? node : Workshop(session.Library, id);
            int hash = item.Id.GetHashCode() & int.MaxValue;
            Assert.Equal(hash % 5 >= 3 ? null : cache.SampleCovers[hash % cache.SampleCovers.Length],
                cache.ResolveCoverPath(item, true));
            root.Children.Add(AddonCover.For(cache, item, true, 100));
        }
        using var sandbox = new HeadlessView(root);
        sandbox.WaitForMutation(cache.PendingWork());
        Assert.Equal(0, http.Details);
        Assert.Equal(0, http.Requests);
        Assert.False(File.Exists(node.GetImageCacheFilePath()));
    }

    [Fact]
    public void ScrollThousandConvertedItemsReusesWarmOriginalOnFirstFrame()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 1000);
        using var router = new PhaseThreeRouter();
        var first = (LocalVpkAddon)((AddonGroup)session.Library.Nodes[0]).Children[0];
        var file = Path.Join(session.Library.CacheDirectoryPath, $"workshop_image_{first.FormerPublishedFileId}");
        File.WriteAllBytes(file, Picture(27));
        var state = new AppState { English = AppLocalization.IsEnglish, Animations = false };
        using var shell = new MainAppShell(session, state, router, (_, _) => { }, flatten: true, unattended: true);
        using var view = new HeadlessView(shell);
        foreach (var kind in new[] { AddonNodeListItemViewKind.MediumTile, AddonNodeListItemViewKind.Grid })
        {
            state.ViewKind = kind;
            state.NotifyChanged();
            view.Until(() => Images(view).Any(i => i.Content?.Bitmap?.Width == 27));
            var source = Images(view).Single(i => i.Content?.Bitmap?.Width == 27).Source;
            Assert.Equal(1000, shell.ResultCount);
            for (int i = 1; i <= 10; i++)
            {
                shell.Viewport.Scroller.JumpTo(0, i * 10 * shell.Viewport.Metrics.Height);
                view.Frame();
                Assert.InRange(shell.RealizedRows, 1, 48);
            }
            Assert.DoesNotContain(Images(view), i => i.Source == source);
            shell.Viewport.Scroller.JumpTo(0, 0);
            // The virtualizer publishes its new band after layout. Inspect the
            // very first frame containing the row, without waiting for a bitmap.
            bool Realized() => view.Elements.Any(e => e.HasClass("fa-item-shell") && e.AriaLabel == first.Name);
            for (int i = 0; i < 3 && !Realized(); ++i) view.Frame();
            Assert.True(Realized());
            Assert.Contains(Images(view), i => i.Source == source);
        }
    }

    [Fact]
    public void LateMountPicksUpOriginalInstalledByAnotherView()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var http = new Loopback();
        session.Library.ProxyGenerations = http.Routes;
        using var cache = new ThumbnailCacheService();
        var node = Workshop(session.Library);
        var pending = AddonCover.For(cache, Reference(node), false, 38);
        using (var first = new HeadlessView(AddonCover.For(cache, node, false, 100)))
            first.Until(() => Showing(first, 21));
        using var second = new HeadlessView(pending);
        second.Until(() => Showing(second, 21));
        Assert.Equal(1, http.Requests);
    }

    [Fact]
    public async Task CachedWorkshopHitSurvivesEvictionAndRemountWithoutPlaceholder()
    {
        using var profile = new TestProfile();
        using var session = LibrarySession.OpenSandbox(profile.Paths, 0);
        using var hold = session.Library.BlockAutoCheck();
        using var cache = new ThumbnailCacheService(16 * 3 * 4);
        var node = Workshop(session.Library);
        var file = node.GetImageCacheFilePath();
        File.WriteAllBytes(file, Picture(16));
        var other = Workshop(session.Library, 102).GetImageCacheFilePath();
        File.WriteAllBytes(other, Picture(16));
        await cache.LoadAsync(file, 160, default);
        Assert.True(cache.TryAcquire(file, 160, out var entry));
        Assert.NotNull(entry);
        entry.Release();
        for (int i = 0; i < 3; ++i)
        {
            using var view = new HeadlessView(AddonCover.For(cache, node, true, 100));
            Assert.Same(entry.Source, Assert.Single(Images(view)).Source);
            if (i == 2) view.WaitForMutation(cache.LoadAsync(other, 160, default));
            Assert.False(entry.Bitmap.IsDisposed);
        }
        Assert.True(entry.Bitmap.IsDisposed);
        cache.Dispose();
        using var exclusive = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
    }
}

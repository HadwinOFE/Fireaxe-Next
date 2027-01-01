using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class CoverTests
{
    [Fact]
    public void OnlyInspectorAdvancesGifAndItPausesOnBlurAndMinimizeEvenWithUiMotionOff()
    {
        using var profile = new TestProfile();
        using var cache = new ThumbnailCacheService();
        var path = Path.Join(profile.Paths.CacheDirectory, "preview.gif");
        File.WriteAllBytes(path, Gif());
        var tile = new AddonCover(cache, path, 100, false);
        var inspector = new AddonCover(cache, path, 250, false, animated: true);
        using var view = new HeadlessView(new Div { Class = "fa-root dark no-motion", Children = { tile, inspector } });
        view.Window.SendActivated(true);
        view.Until(() => inspector.FramesPresented >= 2);
        Assert.Equal(0, tile.FramesPresented);
        view.Window.SendActivated(false);
        int paused = inspector.FramesPresented;
        view.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(paused, inspector.FramesPresented);
        view.Window.SendStateChanged(WindowState.Minimized);
        view.Window.SendActivated(true);
        view.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(paused, inspector.FramesPresented);
        view.Window.SendStateChanged(WindowState.Normal);
        view.Until(() => inspector.FramesPresented > paused);
        Assert.Equal(0, tile.FramesPresented);
    }

    [Fact]
    public async Task ThumbnailRetainsOriginalSharesTheCachedBytesAndHonorsCancellation()
    {
        using var profile = new TestProfile();
        using var cache = new ThumbnailCacheService();
        cache.EnsureSandboxCovers(profile.Paths.CacheDirectory);
        var path = cache.SampleCovers[0];
        var original = File.ReadAllBytes(path);
        var first = await cache.LoadScaledPngAsync(path, 160, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Same(first, await cache.LoadScaledPngAsync(path, 160, CancellationToken.None));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.NotEqual(ThumbnailCacheService.Key(path, 160), ThumbnailCacheService.Key(path, 500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.LoadScaledPngAsync(path, 160, new CancellationToken(true)));
        cache.Clear();
        Assert.NotSame(first, await cache.LoadScaledPngAsync(path, 160, CancellationToken.None));
    }

    // Same four-frame disposal fixture as FireAxe.Core.Tests/AnimatedImageDecoderTests.
    internal static byte[] Gif(int width = 3, int height = 1, int count = 4)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("GIF89a"u8);
        writer.Write((ushort)width);
        writer.Write((ushort)height);
        stream.Write([0x81, 0, 0, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);
        // One-pixel rectangles. LZW codes are clear, palette index, end.
        void Frame(byte x, int color, int disposal, byte delay)
        {
            stream.Write([0x21, 0xf9, 4, (byte)(disposal * 4 + 1), delay, 0, 0, 0,
                0x2c, x, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, (byte)(0x44 + color * 8), 1, 0]);
        }
        Frame(0, 1, 2, 0);
        if (count > 1) Frame(1, 2, 1, 1);
        if (count > 2) Frame(2, 3, 3, 5);
        if (count > 3) Frame(0, 3, 1, 7);
        writer.Write((byte)0x3b);
        return stream.ToArray();
    }
}

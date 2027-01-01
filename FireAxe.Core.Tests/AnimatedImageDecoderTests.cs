extern alias Gui;
using Gui::FireAxe.ViewModels;
using SkiaSharp;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class AnimatedImageDecoderTests : IDisposable
{
    private readonly string _path = Path.Combine(AppContext.BaseDirectory, $"{Guid.NewGuid()}.gif");
    public void Dispose() => File.Delete(_path);

    [Theory]
    [InlineData(3840, 2160, true)]
    [InlineData(3400, 2500, true)]
    [InlineData(3400, 2501, false)]
    [InlineData(4097, 10, false)]
    public void AnimationPixelBudget(int width, int height, bool expected)
        => Assert.Equal(expected, AnimatedImageDecoder.FitsPixelBudget(width, height));

    private static byte[] Gif(int width = 3, int height = 1, int count = 4)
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

    [Fact]
    public void CompositesAndLoopsWithoutHoldingFile()
    {
        File.WriteAllBytes(_path, Gif());
        Assert.True(AnimatedImageDecoder.IsPotentialAnimatedFormat(_path));
        using (var decoder = AnimatedImageDecoder.TryOpen(_path)!)
        {
            Assert.NotNull(decoder);
            File.WriteAllBytes(_path, [0]);
            File.Delete(_path);
            Assert.Equal(3, decoder.Frame.Width);
            void Check(int delay, params SKColor[] pixels)
            {
                Assert.True(decoder.TryAdvance(out int actual));
                Assert.Equal(delay, actual);
                Assert.Equal(pixels, decoder.Frame.Pixels);
            }
            var clear = new SKColor(0);
            for (int i = 0; i < 2; i++)
            {
                Check(100, SKColors.Red, clear, clear);
                Check(100, clear, SKColors.Lime, clear);
                Check(50, clear, SKColors.Lime, SKColors.Blue);
                Check(70, SKColors.Blue, SKColors.Lime, clear);
            }
        }
        File.WriteAllBytes(_path, Gif());
        File.Delete(_path);
    }

    [Fact]
    public void RejectsStaticInvalidAndOversizedSources()
    {
        Assert.True(AnimatedImageDecoder.IsPotentialAnimatedFormat("GIF87a"u8));
        Assert.False(AnimatedImageDecoder.IsPotentialAnimatedFormat(new byte[] { 0xff, 0xd8, 0xff }));
        Assert.False(AnimatedImageDecoder.IsPotentialAnimatedFormat(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
        foreach (var bytes in new[] { Gif(count: 1), Gif(4097), Gif(3, 4097), "GIF89a"u8.ToArray() })
        {
            File.WriteAllBytes(_path, bytes);
            Assert.Null(AnimatedImageDecoder.TryOpen(_path));
        }
        File.WriteAllBytes(_path, Gif());
        using (var file = File.OpenWrite(_path))
            file.SetLength(32 * 1024 * 1024 + 1);
        Assert.Null(AnimatedImageDecoder.TryOpen(_path));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(10, 100)]
    [InlineData(11, 20)]
    [InlineData(75, 75)]
    [InlineData(10001, 10000)]
    public void ClampsDelay(int raw, int expected) =>
        Assert.Equal(expected, AnimatedImageDecoder.NormalizeDelay(raw));

    [Fact]
    public void ScalesProportionally()
    {
        File.WriteAllBytes(_path, Gif(1000, 600));
        using var decoder = AnimatedImageDecoder.TryOpen(_path)!;
        Assert.NotNull(decoder);
        Assert.True(decoder.TryAdvance(out _));
        Assert.Equal((500, 300), (decoder.Frame.Width, decoder.Frame.Height));
        Assert.Equal(SKColorType.Bgra8888, decoder.Frame.ColorType);
        Assert.Equal(SKAlphaType.Premul, decoder.Frame.AlphaType);
    }

    [Fact]
    public void PlaysAnimatedWebPOnly()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(0);
        writer.Write("WEBPVP8X"u8);
        writer.Write(10);
        stream.Write([2, 0, 0, 0, 1, 0, 0, 1, 0, 0]);
        writer.Write("ANIM"u8);
        writer.Write(6);
        stream.Write(new byte[6]);
        using var bitmap = new SKBitmap(2, 2, SKColorType.Bgra8888, SKAlphaType.Opaque);
        foreach (var color in new[] { SKColors.Red, SKColors.Blue })
        {
            bitmap.Erase(color);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Webp, 100);
            File.WriteAllBytes(_path, encoded.ToArray());
            Assert.Null(AnimatedImageDecoder.TryOpen(_path));
            var chunk = encoded.AsSpan()[12..];
            writer.Write("ANMF"u8);
            writer.Write(16 + chunk.Length);
            stream.Write([0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 80, 0, 0, 2]);
            writer.Write(chunk);
        }
        stream.Position = 4;
        writer.Write((int)stream.Length - 8);
        File.WriteAllBytes(_path, stream.ToArray());
        using var decoder = AnimatedImageDecoder.TryOpen(_path)!;
        Assert.NotNull(decoder);
        Assert.True(decoder.TryAdvance(out int delay));
        Assert.Equal(80, delay);
        Assert.True(decoder.Frame.GetPixel(0, 0).Red > 240);
        Assert.True(decoder.TryAdvance(out _));
        Assert.True(decoder.Frame.GetPixel(0, 0).Blue > 240);
    }
}

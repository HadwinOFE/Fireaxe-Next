using System;
using System.IO;
using SkiaSharp;

namespace FireAxe.ViewModels;

internal sealed class AnimatedImageDecoder : IDisposable
{
    private const int MaxBytes = 32 * 1024 * 1024;
    private readonly SKCodec _codec;
    private readonly SKBitmap _canvas;
    private readonly SKBitmap? _scaled;
    private SKBitmap? _snapshot;
    private int _prior = -1;
    private int _next;
    private bool _restorePending;

    public SKBitmap Frame => _scaled ?? _canvas;

    private AnimatedImageDecoder(SKCodec codec, int maxEdge)
    {
        _codec = codec;
        var info = codec.Info;
        _canvas = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        double scale = (double)maxEdge / Math.Max(info.Width, info.Height);
        if (scale < 1)
            _scaled = new SKBitmap(Math.Max(1, (int)Math.Round(info.Width * scale)),
                Math.Max(1, (int)Math.Round(info.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Premul);
    }

    public static bool IsPotentialAnimatedFormat(ReadOnlySpan<byte> header) =>
        header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8) ||
        (header.StartsWith("RIFF"u8) && header.Length >= 12 && header[8..12].SequenceEqual("WEBP"u8));

    public static bool IsPotentialAnimatedFormat(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        int count = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (stream.CanSeek)
            stream.Seek(-count, SeekOrigin.Current);
        return IsPotentialAnimatedFormat(header[..count]);
    }

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static bool IsPotentialAnimatedFormat(string path)
    {
        using var stream = OpenShared(path);
        return IsPotentialAnimatedFormat(stream);
    }

    internal static bool FitsPixelBudget(int width, int height)
        => width is > 0 and <= 4096 && height is > 0 and <= 4096 && (long)width * height <= 8_500_000;

    public static AnimatedImageDecoder? TryOpen(string path, int maxEdge = 500)
    {
        SKCodec? codec = null;
        try
        {
            SKData data;
            using (var stream = OpenShared(path))
            {
                long length = stream.Length;
                if (maxEdge <= 0 || length is <= 0 or > MaxBytes || !IsPotentialAnimatedFormat(stream))
                    return null;
                data = SKData.Create(stream, (int)length);
            }
            using (data)
            {
                if (data is null) return null;
                codec = SKCodec.Create(data);
            }
            if (codec is null || !FitsPixelBudget(codec.Info.Width, codec.Info.Height) || codec.FrameCount <= 1)
                return null;

            var decoder = new AnimatedImageDecoder(codec, maxEdge);
            codec = null; // Ownership transferred.
            return decoder;
        }
        catch (Exception) { return null; }
        finally { codec?.Dispose(); }
    }

    public static int NormalizeDelay(int rawMs) => rawMs <= 10 ? 100 : Math.Clamp(rawMs, 20, 10_000);

    public bool TryAdvance(out int delayMs)
    {
        delayMs = 0;
        try
        {
            if (!_codec.GetFrameInfo(_next, out var info)) return false;
            if (_restorePending)
            {
                _snapshot!.GetPixelSpan().CopyTo(_canvas.GetPixelSpan());
                _restorePending = false;
            }
            if (_next == 0)
            {
                _canvas.Erase(SKColors.Transparent);
                _prior = -1;
            }

            // SKCodec applies blend/alpha and clears the prior disposal rectangle.
            // Never pass a RestorePrevious frame as PriorFrame. Preserve its input
            // instead, including the index needed to replay background disposal.
            bool restore = info.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious;
            if (restore && _prior >= 0)
            {
                _snapshot ??= new SKBitmap(_canvas.Info);
                _canvas.GetPixelSpan().CopyTo(_snapshot.GetPixelSpan());
            }
            int prior = info.RequiredFrame >= 0 && _prior >= info.RequiredFrame ? _prior : -1;
            var options = new SKCodecOptions(_next, prior);
            if (_codec.GetPixels(_canvas.Info, _canvas.GetPixels(), options) != SKCodecResult.Success)
                return false;
            if (_scaled != null && !_canvas.ScalePixels(_scaled, new SKSamplingOptions(SKFilterMode.Linear)))
                return false;

            // Keep the displayed frame intact until the next advance.
            _restorePending = restore && _prior >= 0;
            if (!restore) _prior = _next;
            delayMs = NormalizeDelay(info.Duration);
            _next = (_next + 1) % _codec.FrameCount;
            return true;
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        _snapshot?.Dispose();
        _scaled?.Dispose();
        _canvas.Dispose();
        _codec.Dispose();
    }
}

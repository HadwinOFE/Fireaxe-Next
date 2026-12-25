using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using FireAxe.Resources;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

internal static class PreviewLoader
{
    private static readonly SemaphoreSlim DecodeGate = new(3);

    internal static string Error(Exception error)
    {
        if (error is InvalidDataException)
        {
            return Texts.ResourceManager.GetString("PreviewInvalid", Texts.Culture) ?? "PreviewInvalid";
        }
        if (error is UnauthorizedAccessException or IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) })
        {
            return Texts.ResourceManager.GetString("PreviewDisk", Texts.Culture) ?? "PreviewDisk";
        }
        if (error is NetworkFailure or System.Net.Http.HttpRequestException or TimeoutException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
        {
            var nf = NetworkFailure.Classify(error);
            return Texts.WorkshopFailure_PreviewCdn.FormatNoThrow(ProxyDraft.Explain(nf.Reason, nf.Status));
        }
        return Texts.ResourceManager.GetString("PreviewNetwork", Texts.Culture) ?? "PreviewNetwork";
    }

    internal static async Task<Bitmap?> LoadAsync(AddonRoot root, AddonNode addon, int edge, CancellationToken token)
    {
        var actual = addon is RefAddonNode reference ? reference.ActualSourceAddon : addon;
        if (addon.ActualImageFilePath is { } path && File.Exists(path))
            return await LocalAsync(root, path, edge, token);

        if (actual is WorkshopVpkAddon workshop)
        {
            var original = workshop.GetImageCacheFilePath();
            var url = workshop.PreviewSource;
            if (await Task.Run(() => PreviewFiles.Matches(original, url), token))
            {
                try
                {
                    var bitmap = await LocalAsync(root, original, edge, token);
                    if (url != null && !File.Exists(original + ".source"))
                    {
                        try { await Task.Run(() => PreviewFiles.RememberSource(original, url)); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    return bitmap;
                }
                catch (InvalidDataException) { /* Replace a corrupt original only after a successful decode. */ }
            }
            return await PreviewFiles.WithOriginalFallbackAsync(original, async () =>
            {
                url ??= (await workshop.GetPublishedFileDetailsAllowCacheAsync(token))?.PreviewUrl;
                if (string.IsNullOrWhiteSpace(url)) throw new System.Net.Http.HttpRequestException();
                return await RemoteAsync(root, url, original, edge, token);
            }, file => LocalAsync(root, file, edge, token), token);
        }

        if (actual is LocalVpkAddon { FormerPublishedFileId: { } formerId })
        {
            string formerCachePath = Path.Join(root.CacheDirectoryPath, $"workshop_image_{formerId}");
            if (File.Exists(formerCachePath))
            {
                try { return await LocalAsync(root, formerCachePath, edge, token); }
                catch (InvalidDataException) { }
                catch (FileNotFoundException) { }
            }
        }

        if (actual is not VpkAddon vpk || vpk.VpkFilePath is not { } vpkPath || !File.Exists(vpkPath))
            return null;
        string key = PreviewFiles.Key(vpkPath, edge);
        var cached = await LoadCachedAsync(root, key, token);
        if (cached != null) return cached;
        var bytes = await addon.GetImageAllowCacheAsync(token);
        if (bytes == null) return null;
        return await Task.Run(async () =>
        {
            string temp = Path.Join(root.CacheDirectoryPath, $"{Guid.NewGuid():N}.tmp");
            try
            {
                Directory.CreateDirectory(root.CacheDirectoryPath);
                await File.WriteAllBytesAsync(temp, bytes, token);
                return await DecodeAsync(root, temp, key, edge, token);
            }
            finally { File.Delete(temp); }
        }, token);
    }

    // Cached thumbnails also decode a bitmap. Release the slot before any download.
    internal static async Task<Bitmap?> LoadCachedAsync(AddonRoot root, string key, CancellationToken token)
    {
        await DecodeGate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => ThumbnailCache.TryLoad(root, key), token).ConfigureAwait(false); }
        finally { DecodeGate.Release(); }
    }

    private static Task<Bitmap> LocalAsync(AddonRoot root, string path, int edge, CancellationToken token)
        => Task.Run(() => DecodeAsync(root, path, PreviewFiles.Key(path, edge), edge, token), token);

    internal static Task<Bitmap> RemoteAsync(AddonRoot root, string url, string? original, int edge, CancellationToken token)
        => Task.Run(async () =>
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || root.ProxyGenerations == null)
                throw new System.Net.Http.HttpRequestException();
            string key = $"url|{PreviewFiles.Hash(uri.AbsoluteUri)}|{edge}";
            if (original == null && await LoadCachedAsync(root, key, token) is { } cached) return cached;
            return await PreviewDownload.UseAsync(root.ProxyGenerations, uri, root.CacheDirectoryPath, async (path, ct) =>
            {
                var bitmap = await DecodeAsync(root, path, original == null ? key : null, edge, ct);
                try
                {
                    if (original != null)
                    {
                        var originalKey = await PreviewFiles.SaveOriginalAsync(path, original, url, edge, ct);
                        ThumbnailCache.Store(root, originalKey, bitmap);
                    }
                    return bitmap;
                }
                catch { bitmap.Dispose(); throw; }
            }, token);
        }, token);

    private static Bitmap DecodeFallback(Stream input, int edge)
    {
        using var stream = new SkiaSharp.SKManagedStream(input, false);
        using var codec = SkiaSharp.SKCodec.Create(stream) ?? throw new InvalidDataException("Invalid image header");
        var info = codec.Info;
        if (info.Width is <= 0 or > 65535 || info.Height is <= 0 or > 65535)
            throw new InvalidDataException("Invalid image dimensions");
        input.Position = 0;
        return info.Height > info.Width ? Bitmap.DecodeToHeight(input, edge) : Bitmap.DecodeToWidth(input, edge);
    }

    private static async Task<Bitmap> DecodeAsync(AddonRoot root, string path, string? key, int edge, CancellationToken token)
    {
        await DecodeGate.WaitAsync(token);
        try
        {
            if (key != null && ThumbnailCache.TryLoad(root, key) is { } cached) return cached;
            Bitmap? bitmap = null;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    var image = WindowsThumbnail.Decode(path, edge);
                    var handle = GCHandle.Alloc(image.Pixels, GCHandleType.Pinned);
                    try
                    {
                        bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(),
                            new PixelSize(image.Width, image.Height), new Vector(96, 96), image.Width * 4);
                    }
                    finally { handle.Free(); }
                }
                catch (InvalidDataException) { /* WIC may lack a codec. */ }
            }
            if (bitmap == null)
            {
                using var input = File.OpenRead(path);
                try { bitmap = DecodeFallback(input, edge); }
                catch (Exception ex) { throw new InvalidDataException("Invalid preview image", ex); }
            }
            if (key != null && !token.IsCancellationRequested) ThumbnailCache.Store(root, key, bitmap);
            return bitmap;
        }
        finally { DecodeGate.Release(); }
    }
}

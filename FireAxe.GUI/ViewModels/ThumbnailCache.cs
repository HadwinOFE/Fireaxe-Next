using Avalonia.Media.Imaging;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace FireAxe.ViewModels;

/// <summary>
/// Disk cache of decoded addon thumbnails under
/// &lt;root&gt;/.addonrootdir/caches/thumbs/. Keys include the source
/// file's mtime and length, so a changed source naturally misses.
/// Avalonia 11.3 Bitmap.Save writes PNG, so thumbnails are PNG files.
/// Every operation degrades to "no cache" on failure.
/// </summary>
internal static class ThumbnailCache
{
    private const long MaxTotalBytes = 200L * 1024 * 1024;
    private static int s_storeCount = 0;

    public static string? ComputeKey(AddonNode addon, string? customImagePath, int decodingWidth)
    {
        try
        {
            if (customImagePath is not null && File.Exists(customImagePath))
            {
                return FileKey("file", customImagePath, decodingWidth);
            }

            var actual = addon is RefAddonNode refAddon ? refAddon.ActualSourceAddon : addon;
            switch (actual)
            {
                case WorkshopVpkAddon workshop when workshop.PublishedFileId is { } publishedFileId:
                {
                    string cachePath = Path.Join(
                        workshop.Root.CacheDirectoryPath, $"workshop_image_{publishedFileId}");
                    // Missing original means it has not been fetched yet;
                    // the key is recomputed after fetching for the store.
                    return File.Exists(cachePath)
                        ? FileKey($"workshop:{publishedFileId}", cachePath, decodingWidth)
                        : null;
                }
                case VpkAddon vpk when vpk.VpkFilePath is { } vpkPath && File.Exists(vpkPath):
                    return FileKey("vpk", vpkPath, decodingWidth);
                default:
                    return null;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during computing the thumbnail cache key.");
            return null;
        }
    }

    public static Bitmap? TryLoad(AddonRoot root, string key)
    {
        try
        {
            string? path = GetThumbPath(root, key);
            if (path is null)
            {
                return null;
            }
            var fileInfo = new FileInfo(path);
            if (!fileInfo.Exists)
            {
                return null;
            }
            using var stream = fileInfo.OpenRead();
            var bitmap = new Bitmap(stream);
            try
            {
                var utcNow = DateTime.UtcNow;
                if (utcNow - fileInfo.LastWriteTimeUtc > TimeSpan.FromHours(1))
                {
                    File.SetLastWriteTimeUtc(path, utcNow);
                }
            }
            catch
            {
                // LRU touch is best-effort.
            }
            return bitmap;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during loading a cached thumbnail.");
            return null;
        }
    }

    public static void Store(AddonRoot root, string key, Bitmap bitmap)
    {
        try
        {
            string? path = GetThumbPath(root, key);
            if (path is null)
            {
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = File.Create(tempPath))
            {
                bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            File.Move(tempPath, path, overwrite: true);

            if (Interlocked.Increment(ref s_storeCount) % 64 == 0)
            {
                Trim(root);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during storing a cached thumbnail.");
        }
    }

    public static void Clear(AddonRoot root)
    {
        try
        {
            string? dir = GetThumbsDirectory(root);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during clearing the thumbnail cache.");
        }
    }

    private static void Trim(AddonRoot root)
    {
        try
        {
            string? dir = GetThumbsDirectory(root);
            if (dir is null || !Directory.Exists(dir))
            {
                return;
            }
            var files = new DirectoryInfo(dir).EnumerateFiles()
                .OrderBy(file => file.LastWriteTimeUtc)
                .ToList();
            long total = files.Sum(file => file.Length);
            foreach (var file in files)
            {
                if (total <= MaxTotalBytes)
                {
                    break;
                }
                total -= file.Length;
                try
                {
                    file.Delete();
                }
                catch
                {
                    // Best-effort eviction.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during trimming the thumbnail cache.");
        }
    }

    private static string FileKey(string kind, string path, int decodingWidth)
    {
        var info = new FileInfo(path);
        return $"{kind}|{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{decodingWidth}";
    }

    private static string? GetThumbsDirectory(AddonRoot root)
    {
        return root.IsDirectoryPathSet
            ? Path.Join(root.CacheDirectoryPath, "thumbs")
            : null;
    }

    private static string? GetThumbPath(AddonRoot root, string key)
    {
        string? dir = GetThumbsDirectory(root);
        if (dir is null)
        {
            return null;
        }
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Join(dir, hash + ".png");
    }
}

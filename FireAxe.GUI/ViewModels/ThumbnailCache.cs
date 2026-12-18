using Avalonia.Media.Imaging;
using Serilog;
using System;
using System.IO;

namespace FireAxe.ViewModels;

/// <summary>
/// Disk cache of decoded addon thumbnails under
/// &lt;root&gt;/.addonrootdir/caches/thumbs/. Keys include the source
/// file's mtime and length, so a changed source naturally misses.
/// Avalonia Bitmap.Save writes PNG, so thumbnails are PNG files.
/// Every operation degrades to "no cache" on failure.
/// </summary>
internal static class ThumbnailCache
{
    public static Bitmap? TryLoad(AddonRoot root, string key)
    {
        try
        {
            string? path = GetThumbPath(root, key);
            if (path is null)
            {
                return null;
            }
            return PreviewFiles.LoadThumbnail(path, stream => new Bitmap(stream));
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
            PreviewFiles.StoreThumbnail(path, stream => bitmap.Save(stream, new PngBitmapEncoderOptions()));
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
        string hash = PreviewFiles.Hash(key);
        return Path.Join(dir, hash + ".png");
    }
}

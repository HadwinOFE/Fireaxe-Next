using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FireAxe;

public static class PreviewFiles
{
    private static readonly object Sync = new();
    private static readonly object ThumbnailSync = new();
    private static string? _lastDirectory;
    private static long _lastTotal;
    private static int _writes;
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string Key(string path, int size)
    {
        var info = new FileInfo(path);
        return $"{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{size}";
    }

    public static async Task<T> WithOriginalFallbackAsync<T>(string original, Func<Task<T>> fetch,
        Func<string, Task<T>> decode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return await fetch();
        }
        catch (Exception) when (!token.IsCancellationRequested && File.Exists(original))
        {
            return await decode(original);
        }
    }

    public static bool Matches(string path, string? url)
    {
        lock (Sync)
            return File.Exists(path) && (url == null || url.Length > 0
                && (!File.Exists(path + ".source") || File.ReadAllText(path + ".source") == Hash(url)));
    }

    public static int PruneOrphanOriginals(string cacheDirectory, IReadOnlySet<ulong> activePublishedFileIds)
    {
        const string prefix = "workshop_image_";
        const string suffix = ".source";
        int removed = 0;
        if (!Directory.Exists(cacheDirectory)) return 0;
        try
        {
            foreach (string path in Directory.EnumerateFiles(cacheDirectory, prefix + "*"))
            {
                string name = Path.GetFileName(path);
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                bool source = name.EndsWith(suffix, StringComparison.Ordinal);
                var digits = name.AsSpan(prefix.Length);
                if (source) digits = digits[..^suffix.Length];
                if (!ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)
                    || activePublishedFileIds.Contains(id)) continue;

                lock (Sync)
                {
                    try
                    {
                        string original = source ? path[..^suffix.Length] : path;
                        if (File.Exists(original))
                        {
                            File.Delete(original);
                            removed++;
                        }
                        File.Delete(original + suffix);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return removed;
    }

    // Legacy originals predate source metadata. Associate the first known URL
    // after decoding so subsequent URL changes can invalidate them too.
    public static void RememberSource(string path, string url)
    {
        lock (Sync)
        {
            if (!File.Exists(path + ".source"))
                File.WriteAllText(path + ".source", Hash(url));
        }
    }

    public static async Task<string> SaveOriginalAsync(string source, string target, string url, int edge, CancellationToken token)
    {
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var input = File.OpenRead(source))
            await using (var output = File.Create(temp))
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(temp + ".source", Hash(url), token).ConfigureAwait(false);
            lock (Sync)
            {
                token.ThrowIfCancellationRequested();
                File.Move(temp, target, true);
                File.Move(temp + ".source", target + ".source", true);
                return Key(target, edge);
            }
        }
        finally
        {
            File.Delete(temp);
            File.Delete(temp + ".source");
        }
    }

    public static T? LoadThumbnail<T>(string path, Func<Stream, T> decode) where T : class
    {
        if (!File.Exists(path)) return null;
        T value;
        using (var stream = File.OpenRead(path)) value = decode(stream);
        try
        {
            var now = DateTime.UtcNow;
            if (now - File.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(1))
                File.SetLastWriteTimeUtc(path, now);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return value;
    }

    public static void StoreThumbnail(string path, Action<Stream> encode, long capacity = 200L * 1024 * 1024)
    {
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temp)) encode(output);
            lock (ThumbnailSync)
            {
                // Track writes between scans. Reconcile external changes periodically
                // and whenever the estimated size would exceed the budget.
                long previous = File.Exists(path) ? new FileInfo(path).Length : 0;
                long delta = new FileInfo(temp).Length - previous;
                File.Move(temp, path, true);
                if (_lastDirectory == dir.FullName && ++_writes < 64 && _lastTotal + delta <= capacity)
                {
                    _lastTotal += delta;
                    return;
                }
                _lastDirectory = null;
                var files = dir.GetFiles("*.png");
                _lastTotal = files.Sum(f => f.Length);
                _lastDirectory = dir.FullName;
                _writes = 0;
                if (_lastTotal <= capacity) return;
                // Leave headroom so a full cache does not require sorting on every write.
                long target = capacity - capacity / 20;
                foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
                {
                    try
                    {
                        long length = file.Length;
                        file.Delete();
                        _lastTotal -= length;
                        if (_lastTotal <= target) break;
                    }
                    catch (IOException) { /* A visible thumbnail may still be open. */ }
                }
            }
        }
        finally { File.Delete(temp); }
    }
}

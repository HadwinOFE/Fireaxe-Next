using Serilog;
using SteamDatabase.ValvePak;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace FireAxe;

/// <summary>
/// Bounded, thread-safe in-memory cache of parsed VPK directory tables
/// keyed by normalized full path and validated against (LastWriteTimeUtc, Length).
/// Shared across VPK validity checks and conflict scans so a VPK is parsed once.
/// </summary>
internal static class VpkArchiveCache
{
    internal const int MaxCachedArchives = 500;
    internal const int MaxCachedEntryPaths = 150_000;
    internal const int MaxEntriesPerArchive = 200_000;

    internal static readonly SemaphoreSlim IoGate = new(Math.Clamp(Environment.ProcessorCount, 4, 8));

    private sealed class CacheEntry
    {
        public required DateTime LastWriteTimeUtc { get; init; }
        public required long Length { get; init; }
        public required string[] Files { get; init; }
        public long LastAccessTicks;
    }

    private static readonly StringComparer s_pathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly object s_cacheLock = new();
    private static readonly Dictionary<string, CacheEntry> s_entries = new(s_pathComparer);
    private static long s_totalEntryPaths;
    private static long s_cacheHitCount;
    private static long s_cacheMissCount;

    internal static long CacheHitCount => Volatile.Read(ref s_cacheHitCount);
    internal static long CacheMissCount => Volatile.Read(ref s_cacheMissCount);

    /// <summary>
    /// Optional observer invoked outside the cache lock with (normalizedFullPath, isCacheHit).
    /// Null in production (zero allocation); used by parallel unit tests to scope hit/miss counts to their own temp directory.
    /// </summary>
    internal static event Action<string, bool>? AccessObserved;

    internal static int CachedArchiveCount
    {
        get
        {
            lock (s_cacheLock)
            {
                return s_entries.Count;
            }
        }
    }

    internal static bool TryGetCachedFiles(string vpkPath, out string[]? files)
    {
        files = null;
        if (string.IsNullOrEmpty(vpkPath))
        {
            return false;
        }

        string key;
        DateTime lastWriteTimeUtc;
        long length;
        try
        {
            key = Path.GetFullPath(vpkPath);
            var fileInfo = new FileInfo(key);
            if (!fileInfo.Exists)
            {
                Remove(key);
                return false;
            }
            lastWriteTimeUtc = fileInfo.LastWriteTimeUtc;
            length = fileInfo.Length;
        }
        catch
        {
            return false;
        }

        bool hit = false;
        lock (s_cacheLock)
        {
            if (s_entries.TryGetValue(key, out var cached)
                && cached.LastWriteTimeUtc == lastWriteTimeUtc
                && cached.Length == length)
            {
                Interlocked.Exchange(ref cached.LastAccessTicks, Environment.TickCount64);
                Interlocked.Increment(ref s_cacheHitCount);
                files = cached.Files;
                hit = true;
            }
        }
        if (hit)
        {
            AccessObserved?.Invoke(key, true);
            return true;
        }
        return false;
    }

    internal static (bool Exists, bool IsValid, string[]? Files) InspectOrRead(string vpkPath)
    {
        if (string.IsNullOrEmpty(vpkPath))
        {
            return (false, false, null);
        }

        string key;
        DateTime lastWriteTimeUtc;
        long length;
        try
        {
            key = Path.GetFullPath(vpkPath);
            var fileInfo = new FileInfo(key);
            if (!fileInfo.Exists)
            {
                Remove(key);
                return (false, false, null);
            }
            lastWriteTimeUtc = fileInfo.LastWriteTimeUtc;
            length = fileInfo.Length;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during checking the existence of the file: {FilePath}", vpkPath);
            return (false, false, null);
        }

        string[]? hitFiles = null;
        lock (s_cacheLock)
        {
            if (s_entries.TryGetValue(key, out var cached)
                && cached.LastWriteTimeUtc == lastWriteTimeUtc
                && cached.Length == length)
            {
                Interlocked.Exchange(ref cached.LastAccessTicks, Environment.TickCount64);
                Interlocked.Increment(ref s_cacheHitCount);
                hitFiles = cached.Files;
            }
        }
        if (hitFiles is not null)
        {
            AccessObserved?.Invoke(key, true);
            return (true, true, hitFiles);
        }

        Interlocked.Increment(ref s_cacheMissCount);
        AccessObserved?.Invoke(key, false);

        string[]? files = null;
        try
        {
            using var pak = new Package();
            pak.Read(key);
            if (pak.Entries is not null)
            {
                long count = 0;
                foreach (var group in pak.Entries.Values)
                {
                    count += group.Count;
                    if (count > MaxEntriesPerArchive)
                    {
                        Log.Warning("VPK {VpkPath} exceeds {Limit} entries", key, MaxEntriesPerArchive);
                        Remove(key);
                        return (true, false, null);
                    }
                }
                files = pak.Entries.Values
                    .SelectMany(entries => entries)
                    .Select(entry => entry.GetFullPath())
                    .ToArray();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during reading the VPK file: {VpkPath}", key);
            return (true, false, null);
        }

        if (files is null)
        {
            return (true, false, null);
        }

        var entry = new CacheEntry
        {
            LastWriteTimeUtc = lastWriteTimeUtc,
            Length = length,
            Files = files,
            LastAccessTicks = Environment.TickCount64,
        };

        lock (s_cacheLock)
        {
            if (s_entries.TryGetValue(key, out var old))
            {
                s_totalEntryPaths -= old.Files.Length;
            }
            s_entries[key] = entry;
            s_totalEntryPaths += files.Length;
            TrimIfNeededLocked();
        }

        return (true, true, files);
    }

    internal static void Remove(string? vpkPath)
    {
        if (string.IsNullOrEmpty(vpkPath))
        {
            return;
        }

        string key;
        try
        {
            key = Path.GetFullPath(vpkPath);
        }
        catch
        {
            key = vpkPath;
        }

        lock (s_cacheLock)
        {
            if (s_entries.Remove(key, out var removed))
            {
                s_totalEntryPaths -= removed.Files.Length;
            }
        }
    }

    internal static int RemoveByDirectoryPrefix(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath)) return 0;
        string prefix;
        try { prefix = Path.GetFullPath(directoryPath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return 0; }
        if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        lock (s_cacheLock)
        {
            int count = 0;
            foreach (var key in s_entries.Keys)
            {
                if (!key.StartsWith(prefix, comparison) || !s_entries.Remove(key, out var removed)) continue;
                s_totalEntryPaths = Math.Max(0, s_totalEntryPaths - removed.Files.Length);
                count++;
            }
            if (count > 0) s_entries.TrimExcess();
            return count;
        }
    }

    internal static void Clear()
    {
        lock (s_cacheLock)
        {
            s_entries.Clear();
            s_totalEntryPaths = 0;
        }
    }

    private static void TrimIfNeededLocked()
    {
        if (s_entries.Count <= MaxCachedArchives && s_totalEntryPaths <= MaxCachedEntryPaths)
        {
            return;
        }

        int removeTarget = Math.Max(1, s_entries.Count / 4);
        var ordered = s_entries
            .OrderBy(kvp => Volatile.Read(ref kvp.Value.LastAccessTicks))
            .ToArray();

        int removedCount = 0;
        foreach (var (key, value) in ordered)
        {
            if (removedCount >= removeTarget
                && s_entries.Count <= MaxCachedArchives
                && s_totalEntryPaths <= MaxCachedEntryPaths)
            {
                break;
            }
            if (s_entries.Remove(key))
            {
                s_totalEntryPaths -= value.Files.Length;
                removedCount++;
            }
        }
    }
}

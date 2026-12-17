using Serilog;
using SharpCompress.Archives;

namespace FireAxe;

public sealed class ArchiveVpkExtractionLimits
{
    public const int DefaultMaxInspectedEntries = 10_000;
    public const long DefaultMaxSingleEntryExtractedBytes = 4L * 1024 * 1024 * 1024;
    public const long DefaultMaxTotalExtractedBytes = 16L * 1024 * 1024 * 1024;

    public static ArchiveVpkExtractionLimits Default { get; } = new();

    public ArchiveVpkExtractionLimits(
        int maxInspectedEntries = DefaultMaxInspectedEntries,
        long maxSingleEntryExtractedBytes = DefaultMaxSingleEntryExtractedBytes,
        long maxTotalExtractedBytes = DefaultMaxTotalExtractedBytes)
    {
        if (maxInspectedEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxInspectedEntries));
        }
        if (maxSingleEntryExtractedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSingleEntryExtractedBytes));
        }
        if (maxTotalExtractedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTotalExtractedBytes));
        }

        MaxInspectedEntries = maxInspectedEntries;
        MaxSingleEntryExtractedBytes = maxSingleEntryExtractedBytes;
        MaxTotalExtractedBytes = maxTotalExtractedBytes;
    }

    public int MaxInspectedEntries { get; }

    public long MaxSingleEntryExtractedBytes { get; }

    public long MaxTotalExtractedBytes { get; }
}

public sealed class ArchiveVpkExtractionOutcome
{
    public int ExtractedFileCount { get; internal set; }

    public bool HasVpkEntries { get; internal set; }

    public bool IsTotalBytesLimitExceeded { get; internal set; }

    public List<string> SkippedFileNames { get; } = new();

    public List<string> UnsafeEntryKeys { get; } = new();

    public List<string> FailedEntryNames { get; } = new();
}

public static class ArchiveVpkExtractor
{
    private static readonly char[] s_invalidSegmentChars =
        Path.GetInvalidFileNameChars()
            .Concat([':', '"', '<', '>', '|', '?', '*'])
            .Distinct()
            .ToArray();

    private sealed class PendingArchiveEntry
    {
        public PendingArchiveEntry(IArchiveEntry entry, string entryKey, string[] segments)
        {
            Entry = entry;
            EntryKey = entryKey;
            Segments = segments;
        }

        public IArchiveEntry Entry { get; }

        public string EntryKey { get; }

        public string[] Segments { get; set; }
    }

    public static bool IsSupportedArchiveExtension(string? extension)
        => string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".rar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".7z", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Splits an archive entry key into safe relative path segments.
    /// Rejects root/parent traversal, drive prefixes, ADS colons, and invalid filename characters.
    /// </summary>
    public static string[]? SanitizeArchiveEntryPath(string? entryKey)
    {
        if (string.IsNullOrWhiteSpace(entryKey))
        {
            return null;
        }

        var rawSegments = entryKey.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cleanSegments = new List<string>();
        foreach (string segment in rawSegments)
        {
            if (segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                if (cleanSegments.Count == 0)
                {
                    return null;
                }
                cleanSegments.RemoveAt(cleanSegments.Count - 1);
                continue;
            }
            if (HasUnsafeSegmentCharacters(segment))
            {
                return null;
            }
            cleanSegments.Add(segment);
        }

        return cleanSegments.Count > 0 ? cleanSegments.ToArray() : null;
    }

    private static bool HasUnsafeSegmentCharacters(string segment)
    {
        foreach (char ch in segment)
        {
            if (ch < 32 || Array.IndexOf(s_invalidSegmentChars, ch) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Extracts .vpk entries from an archive into the target directory while enforcing
    /// traversal protection, single-top-folder unwrapping, and extraction quotas.
    /// </summary>
    public static ArchiveVpkExtractionOutcome ExtractVpkFiles(
        string archiveFilePath,
        string targetDirectoryPath,
        Action<int, int>? onProgress = null,
        ArchiveVpkExtractionLimits? limits = null)
        => ExtractVpkFilesCore(archiveFilePath, targetDirectoryPath, onProgress, limits, null);

    internal static ArchiveVpkExtractionOutcome ExtractVpkFilesCore(
        string archiveFilePath,
        string targetDirectoryPath,
        Action<int, int>? onProgress,
        ArchiveVpkExtractionLimits? limits,
        Action<string>? onExtracted)
    {
        ArgumentException.ThrowIfNullOrEmpty(archiveFilePath);
        ArgumentException.ThrowIfNullOrEmpty(targetDirectoryPath);

        var effectiveLimits = limits ?? ArchiveVpkExtractionLimits.Default;
        var outcome = new ArchiveVpkExtractionOutcome();
        bool targetDirectoryExisted = Directory.Exists(targetDirectoryPath);
        string fullTargetDirectoryPath = Path.GetFullPath(targetDirectoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string targetDirectoryPrefix = fullTargetDirectoryPath + Path.DirectorySeparatorChar;
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        using var archive = ArchiveFactory.Open(archiveFilePath);
        var vpkEntries = new List<PendingArchiveEntry>();
        int inspectedEntries = 0;

        foreach (var entry in archive.Entries)
        {
            inspectedEntries++;
            if (inspectedEntries > effectiveLimits.MaxInspectedEntries)
            {
                Log.Warning(
                    "Archive {FilePath} exceeded the maximum inspected entry limit ({Limit}).",
                    archiveFilePath,
                    effectiveLimits.MaxInspectedEntries);
                throw new InvalidDataException(
                    $"Archive exceeded the maximum entry count limit ({effectiveLimits.MaxInspectedEntries}).");
            }

            if (entry.IsDirectory)
            {
                continue;
            }

            string? entryKey = entry.Key;
            if (string.IsNullOrEmpty(entryKey) || !ImportScanner.IsVpk(entryKey))
            {
                continue;
            }

            outcome.HasVpkEntries = true;
            string[]? segments = SanitizeArchiveEntryPath(entryKey);
            if (segments is null)
            {
                outcome.UnsafeEntryKeys.Add(entryKey);
                continue;
            }

            vpkEntries.Add(new PendingArchiveEntry(entry, entryKey, segments));
        }

        if (vpkEntries.Count > 0
            && vpkEntries.All(e => e.Segments.Length >= 2)
            && vpkEntries.All(e => string.Equals(e.Segments[0], vpkEntries[0].Segments[0], StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var pendingEntry in vpkEntries)
            {
                pendingEntry.Segments = pendingEntry.Segments.Skip(1).ToArray();
            }
        }

        long totalExtractedBytes = 0;
        byte[] buffer = new byte[81920];

        for (int entryIndex = 0; entryIndex < vpkEntries.Count; entryIndex++)
        {
            var pendingEntry = vpkEntries[entryIndex];
            onProgress?.Invoke(entryIndex, vpkEntries.Count);

            var entry = pendingEntry.Entry;
            var segments = pendingEntry.Segments;
            string relativePath = Path.Join(segments);
            string targetFilePath = Path.GetFullPath(Path.Join(fullTargetDirectoryPath, relativePath));
            if (!targetFilePath.StartsWith(targetDirectoryPrefix, pathComparison))
            {
                outcome.UnsafeEntryKeys.Add(pendingEntry.EntryKey);
                continue;
            }

            if (File.Exists(targetFilePath))
            {
                outcome.SkippedFileNames.Add(relativePath);
                continue;
            }

            if (outcome.IsTotalBytesLimitExceeded)
            {
                outcome.FailedEntryNames.Add(relativePath);
                continue;
            }

            if (entry.Size > effectiveLimits.MaxSingleEntryExtractedBytes)
            {
                Log.Warning(
                    "Archive entry {EntryKey} declared size ({Size} bytes) exceeds the single-entry limit ({Limit} bytes).",
                    pendingEntry.EntryKey,
                    entry.Size,
                    effectiveLimits.MaxSingleEntryExtractedBytes);
                outcome.FailedEntryNames.Add(relativePath);
                continue;
            }

            string? tempFilePath = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetFilePath)!);
                tempFilePath = targetFilePath + ".extracting";
                long entryBytes = 0;
                using (var entryStream = entry.OpenEntryStream())
                using (var fileStream = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    int bytesRead;
                    while ((bytesRead = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        entryBytes += bytesRead;
                        if (entryBytes > effectiveLimits.MaxSingleEntryExtractedBytes)
                        {
                            throw new InvalidDataException(
                                $"Archive entry '{pendingEntry.EntryKey}' exceeded the single-entry extracted size limit ({effectiveLimits.MaxSingleEntryExtractedBytes} bytes).");
                        }
                        if (totalExtractedBytes + entryBytes > effectiveLimits.MaxTotalExtractedBytes)
                        {
                            outcome.IsTotalBytesLimitExceeded = true;
                            throw new InvalidDataException(
                                $"Archive exceeded the total extracted size limit ({effectiveLimits.MaxTotalExtractedBytes} bytes).");
                        }
                        fileStream.Write(buffer, 0, bytesRead);
                    }
                }

                File.Move(tempFilePath, targetFilePath);
                totalExtractedBytes += entryBytes;
                outcome.ExtractedFileCount++;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during extracting the archive entry: {EntryKey}", pendingEntry.EntryKey);
                if (tempFilePath != null) TryDeleteTempFile(tempFilePath);
                outcome.FailedEntryNames.Add(relativePath);
                continue;
            }
            onExtracted?.Invoke(targetFilePath);
        }

        if (vpkEntries.Count > 0)
        {
            onProgress?.Invoke(vpkEntries.Count, vpkEntries.Count);
        }

        if (!targetDirectoryExisted
            && outcome.ExtractedFileCount == 0
            && Directory.Exists(targetDirectoryPath)
            && !Directory.EnumerateFiles(targetDirectoryPath, "*", SearchOption.AllDirectories).Any())
        {
            try
            {
                Directory.Delete(targetDirectoryPath, recursive: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to remove the empty directory left by archive extraction: {DirectoryPath}", targetDirectoryPath);
            }
        }

        return outcome;
    }

    private static void TryDeleteTempFile(string tempFilePath)
    {
        try
        {
            if (File.Exists(tempFilePath))
            {
                File.Delete(tempFilePath);
            }
        }
        catch
        {
            // Best effort only; a leftover ".extracting" file is never picked up by the import.
        }
    }
}

using Serilog;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using System.IO.Hashing;
using System.Text;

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
    public bool Cancelled { get; internal set; }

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
        ArchiveVpkExtractionLimits? limits = null,
        CancellationToken cancellationToken = default)
        => ExtractVpkFilesCore(archiveFilePath, targetDirectoryPath, onProgress, limits, null, null, cancellationToken)
            .GetAwaiter().GetResult();

    internal static async Task<ArchiveVpkExtractionOutcome> ExtractVpkFilesCore(
        string archiveFilePath,
        string targetDirectoryPath,
        Action<int, int>? onProgress,
        ArchiveVpkExtractionLimits? limits,
        Action<string>? onExtracted,
        Func<ZipNamePrompt, Task<ZipNameSelection?>>? chooseName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(archiveFilePath);
        ArgumentException.ThrowIfNullOrEmpty(targetDirectoryPath);

        var effectiveLimits = limits ?? ArchiveVpkExtractionLimits.Default;
        var outcome = new ArchiveVpkExtractionOutcome();
        cancellationToken.ThrowIfCancellationRequested();
        string fullTargetDirectoryPath = Path.GetFullPath(targetDirectoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string targetDirectoryPrefix = fullTargetDirectoryPath + Path.DirectorySeparatorChar;
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        bool zip = string.Equals(Path.GetExtension(archiveFilePath), ".zip", StringComparison.OrdinalIgnoreCase);
        using var source = zip ? File.OpenRead(archiveFilePath) : null;
        var names = source == null ? null :
            ZipEntryName.ReadDirectory(source, effectiveLimits.MaxInspectedEntries, cancellationToken);
        // Latin-1 is a one-to-one identity check only. No output path comes from this key.
        using IArchive archive = source == null ? ArchiveFactory.Open(archiveFilePath) :
            SharpCompress.Archives.Zip.ZipArchive.Open(source, new ReaderOptions
            {
                ArchiveEncoding = new ArchiveEncoding { Forced = Encoding.Latin1 }
            });
        if (archive.Type == ArchiveType.Zip && names == null)
            throw new InvalidDataException("ZIP content requires a ZIP extension.");
        int? preferred = null;
        var vpkEntries = new List<PendingArchiveEntry>();
        int inspectedEntries = 0;

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            inspectedEntries++;
            if (inspectedEntries > effectiveLimits.MaxInspectedEntries)
            {
                Log.Warning(
                    "Archive exceeded the maximum inspected entry limit ({Limit}).",
                    effectiveLimits.MaxInspectedEntries);
                throw new InvalidDataException(
                    $"Archive exceeded the maximum entry count limit ({effectiveLimits.MaxInspectedEntries}).");
            }

            string? entryKey = entry.Key;
            if (names != null)
            {
                if (inspectedEntries > names.Count) throw new InvalidDataException("Unexpected ZIP entry.");
                var name = names[inspectedEntries - 1];
                if (entryKey != Encoding.Latin1.GetString(name.Bytes) || entry.Crc != name.Crc)
                    throw new InvalidDataException("ZIP directory entry mismatch.");
                if (entry.IsDirectory || !ImportScanner.IsVpk(name.Efs ? entryKey : name.Unicode ?? entryKey)) continue;
                outcome.HasVpkEntries = true;
                List<ZipNameOption> options;
                try { options = name.Options(); }
                catch (DecoderFallbackException)
                {
                    Log.Warning("Invalid UTF-8 in EFS ZIP entry {Index}.", inspectedEntries);
                    outcome.FailedEntryNames.Add($"ZIP #{inspectedEntries} (UTF-8)");
                    continue;
                }
                var choice = ZipEntryName.Suggest(options);
                if (options.Count > 1 && chooseName != null)
                {
                    var selected = options.Find(o => o.CodePage == preferred);
                    if (selected == null)
                    {
                        if (choice != null) { options.Remove(choice); options.Insert(0, choice); }
                        var selection = await chooseName(new(Path.GetFileName(archiveFilePath), options.AsReadOnly()))
                            .ConfigureAwait(false);
                        if (selection == null)
                        {
                            outcome.Cancelled = true;
                            return outcome;
                        }
                        selected = options.Single(o => o.CodePage == selection.CodePage);
                        if (selection.ApplyToRemaining) preferred = selected.CodePage;
                    }
                    choice = selected;
                }
                if (choice == null)
                {
                    outcome.FailedEntryNames.Add($"ZIP #{inspectedEntries} (encoding)");
                    continue;
                }
                entryKey = choice.Path;
            }
            if (entry.IsDirectory)
            {
                continue;
            }

            if (string.IsNullOrEmpty(entryKey) || !ImportScanner.IsVpk(entryKey))
            {
                continue;
            }

            outcome.HasVpkEntries = true;
            string[]? segments = SanitizeArchiveEntryPath(entryKey);
            if (segments is null || segments.Length > FileSystemUtils.MaxScanDepth
                || entryKey[0] is '/' or '\\' || entryKey.Split(['/', '\\']).Contains("..")
                || segments.Any(IsUnsafeWindowsName) || entry.LinkTarget != null
                || AddonNode.SanitizeName(Path.GetFileNameWithoutExtension(segments[^1])) != Path.GetFileNameWithoutExtension(segments[^1]))
            {
                outcome.UnsafeEntryKeys.Add(entryKey);
                continue;
            }

            vpkEntries.Add(new PendingArchiveEntry(entry, entryKey, segments));
        }

        if (names != null && inspectedEntries != names.Count) throw new InvalidDataException("Incomplete ZIP directory.");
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
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int entryIndex = 0; entryIndex < vpkEntries.Count; entryIndex++)
        {
            var pendingEntry = vpkEntries[entryIndex];
            onProgress?.Invoke(entryIndex, vpkEntries.Count);
            cancellationToken.ThrowIfCancellationRequested();

            var entry = pendingEntry.Entry;
            var segments = pendingEntry.Segments;
            string relativePath = Path.Join(segments);
            string targetFilePath = Path.GetFullPath(Path.Join(fullTargetDirectoryPath, relativePath));
            if (!targetFilePath.StartsWith(targetDirectoryPrefix, pathComparison) || !HasSafeAncestors(targetFilePath))
            {
                outcome.UnsafeEntryKeys.Add(pendingEntry.EntryKey);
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
                    "Archive entry {Index} declared size ({Size} bytes) exceeds the single-entry limit ({Limit} bytes).",
                    entryIndex,
                    entry.Size,
                    effectiveLimits.MaxSingleEntryExtractedBytes);
                outcome.FailedEntryNames.Add(relativePath);
                continue;
            }

            string? tempFilePath = null;
            string directory = Path.GetDirectoryName(targetFilePath)!;
            string? firstMissing = null;
            try
            {
                // NTFS preserves different Unicode compositions. Check existing siblings
                // once per directory, plus every destination claimed by this archive.
                if (!indexedDirectories.Contains(directory) && Directory.Exists(directory))
                {
                    foreach (string sibling in Directory.EnumerateFileSystemEntries(directory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        destinations.Add(sibling.Normalize());
                    }
                }
                indexedDirectories.Add(directory);
                if (!destinations.Add(targetFilePath.Normalize()) || File.Exists(targetFilePath))
                {
                    outcome.SkippedFileNames.Add(relativePath);
                    continue;
                }
                for (string? current = directory; current != null && !Directory.Exists(current);
                    current = Path.GetDirectoryName(current))
                {
                    firstMissing = current;
                    if (current.Equals(fullTargetDirectoryPath, pathComparison)) break;
                }
                Directory.CreateDirectory(directory);
                if (!HasSafeAncestors(targetFilePath)) throw new IOException("Unsafe archive destination.");
                string staging = Path.Join(directory, Path.GetRandomFileName() + ".extracting");
                long entryBytes = 0;
                var crc = zip ? new Crc32() : null;
                using (var entryStream = entry.OpenEntryStream())
                using (var fileStream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    tempFilePath = staging;
                    int bytesRead;
                    while ((bytesRead = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        entryBytes += bytesRead;
                        if (entryBytes > effectiveLimits.MaxSingleEntryExtractedBytes)
                        {
                            throw new InvalidDataException(
                                $"Archive entry '{pendingEntry.EntryKey}' exceeded the single-entry extracted size limit ({effectiveLimits.MaxSingleEntryExtractedBytes} bytes).");
                        }
                        if (bytesRead > effectiveLimits.MaxTotalExtractedBytes - totalExtractedBytes)
                        {
                            outcome.IsTotalBytesLimitExceeded = true;
                            throw new InvalidDataException(
                                $"Archive exceeded the total extracted size limit ({effectiveLimits.MaxTotalExtractedBytes} bytes).");
                        }
                        totalExtractedBytes += bytesRead;
                        crc?.Append(buffer.AsSpan(0, bytesRead));
                        fileStream.Write(buffer, 0, bytesRead);
                    }
                }

                if (crc != null && (entryBytes != entry.Size || crc.GetCurrentHashAsUInt32() != entry.Crc))
                    throw new InvalidDataException("ZIP payload size or CRC mismatch.");
                cancellationToken.ThrowIfCancellationRequested();
                if (!HasSafeAncestors(targetFilePath)) throw new IOException("Unsafe archive destination.");
                File.Move(staging, targetFilePath);
                tempFilePath = null;
                firstMissing = null;
                outcome.ExtractedFileCount++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("Archive entry {Index} failed ({Reason}).", entryIndex, ex.GetType().Name);
                outcome.FailedEntryNames.Add(relativePath);
                continue;
            }
            finally
            {
                if (tempFilePath != null && HasSafeAncestors(tempFilePath)) TryDeleteTempFile(tempFilePath);
                if (firstMissing != null) RemoveEmptyDirectories(directory, firstMissing);
            }
            onExtracted?.Invoke(targetFilePath);
        }

        if (vpkEntries.Count > 0)
        {
            onProgress?.Invoke(vpkEntries.Count, vpkEntries.Count);
        }

        return outcome;
    }

    private static bool IsUnsafeWindowsName(string segment)
    {
        string stem = segment.Split('.')[0].TrimEnd(' ');
        return segment.Length > 255 || FileSystemUtils.SanitizeFileName(segment) != segment
            || (stem.Length > 0 && FileSystemUtils.SanitizeFileName(stem) == "")
            || stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase)
            || (stem.Length == 4 && "¹²³".Contains(stem[3])
                && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                    || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool HasSafeAncestors(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return false;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        return true;
    }

    private static void RemoveEmptyDirectories(string directory, string firstMissing)
    {
        // Never recursively remove a folder, even if this operation created it.
        for (string? current = directory; current != null; current = Path.GetDirectoryName(current))
        {
            if (!HasSafeAncestors(current)) return;
            try { Directory.Delete(current, recursive: false); }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            if (current == firstMissing) return;
        }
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

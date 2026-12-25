using System.Security.Cryptography;

namespace FireAxe;

public sealed record VpkDuplicateTarget(Guid AddonId, string Name, string NodePath, string? FilePath,
    bool IsEnabledInHierarchy, bool IsWorkshop);

public enum VpkDuplicatePhase { Sizing, Hashing }

public sealed record VpkDuplicateScanProgress(VpkDuplicatePhase Phase, int ProcessedFiles, int TotalCandidateFiles,
    long BytesHashed, long TotalCandidateBytes, string CurrentFileName);

public sealed record VpkDuplicateFile(string Path, VpkDuplicateTarget[] Addons);
public sealed record VpkDuplicateGroup(long FileSize, string Sha256, VpkDuplicateFile[] Items)
{
    public long ReclaimableBytes => FileSize * (Items.Length - 1);
}

public sealed record VpkDuplicateReport(VpkDuplicateGroup[] Groups, int TotalScannedAddons, int SizeCandidateFiles,
    VpkDuplicateTarget[] SkippedFiles, bool WasCancelled)
{
    public int DuplicateGroupCount => Groups.Length;
    public int DuplicateFileCount => Groups.Sum(g => g.Items.Length);
    public long ReclaimableBytes => Groups.Sum(g => g.ReclaimableBytes);
}

public static class VpkDuplicateFinder
{
    private sealed record Source(string Path, long Size, DateTime Modified)
    {
        public List<VpkDuplicateTarget> Addons { get; } = [];
    }

    public static VpkDuplicateTarget[] Snapshot(AddonRoot root) =>
        root.Nodes.SelectMany(n => n.GetSelfAndDescendantsByDfsPreorder()).OfType<VpkAddon>()
            .Where(a => a.IsValid && !a.IsPendingDeletion)
            .Select(a => new VpkDuplicateTarget(a.Id, a.Name, a.NodePath, a.VpkFilePath,
                a.IsEnabledInHierarchy, a is WorkshopVpkAddon)).ToArray();

    public static Task<VpkDuplicateReport> ScanAsync(AddonRoot root,
        IProgress<VpkDuplicateScanProgress>? progress = null, CancellationToken token = default) =>
        ScanAsync(Snapshot(root), progress, token);

    internal static Task<VpkDuplicateReport> ScanAsync(VpkDuplicateTarget[] targets,
        IProgress<VpkDuplicateScanProgress>? progress = null, CancellationToken token = default)
    {
        var snapshot = targets.ToArray();
        // Even a pre-cancelled run returns a report.
        return Task.Run(() => Scan(snapshot, progress, token));
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static VpkDuplicateReport Scan(VpkDuplicateTarget[] targets,
        IProgress<VpkDuplicateScanProgress>? progress, CancellationToken token)
    {
        var sources = new Dictionary<string, Source>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var skipped = new List<VpkDuplicateTarget>();
        var matches = new Dictionary<(long Size, string Hash), List<VpkDuplicateFile>>();
        int scanned = 0, processed = 0, count = 0;
        long bytes = 0, total = 0;
        try
        {
            foreach (var target in targets)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!string.Equals(Path.GetExtension(target.FilePath), ".vpk", StringComparison.OrdinalIgnoreCase))
                        throw new IOException();
                    var info = new FileInfo(target.FilePath!);
                    if (info.LinkTarget != null)
                        info = info.ResolveLinkTarget(true) as FileInfo ?? throw new IOException();
                    if (!sources.TryGetValue(info.FullName, out var source))
                    {
                        using var stream = Open(info.FullName);
                        source = new(info.FullName, info.Length, info.LastWriteTimeUtc);
                        sources.Add(info.FullName, source);
                    }
                    source.Addons.Add(target);
                }
                catch (Exception ex) when (IsFileError(ex)) { skipped.Add(target); }
                scanned++;
                if (scanned == 1 || scanned % 64 == 0 || scanned == targets.Length)
                    progress?.Report(new(VpkDuplicatePhase.Sizing, scanned, targets.Length, 0, 0,
                        Path.GetFileName(target.FilePath) ?? target.Name));
            }

            token.ThrowIfCancellationRequested();
            var candidates = sources.Values.GroupBy(s => s.Size).Where(g => g.Count() >= 2).SelectMany(g => g).ToArray();
            count = candidates.Length;
            total = candidates.Sum(s => s.Size);
            var buffer = new byte[64 * 1024];
            foreach (var source in candidates)
            {
                token.ThrowIfCancellationRequested();
                void Report() => progress?.Report(new(VpkDuplicatePhase.Hashing, processed, count, bytes, total,
                    Path.GetFileName(source.Path)));
                Report();
                token.ThrowIfCancellationRequested();
                try
                {
                    using var stream = Open(source.Path);
                    if (stream.Length != source.Size) throw new IOException();
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long remaining = source.Size;
                    while (remaining > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (read == 0) throw new EndOfStreamException();
                        hash.AppendData(buffer, 0, read);
                        bytes += read;
                        remaining -= read;
                        if ((source.Size - remaining) % (4 * 1024 * 1024) == 0) Report();
                    }
                    token.ThrowIfCancellationRequested();
                    var current = new FileInfo(source.Path);
                    if (current.Length != source.Size || current.LastWriteTimeUtc != source.Modified)
                        throw new IOException();
                    var key = (source.Size, Convert.ToHexString(hash.GetHashAndReset()));
                    if (!matches.TryGetValue(key, out var files)) matches[key] = files = [];
                    files.Add(new(source.Path, source.Addons.ToArray()));
                }
                catch (Exception ex) when (IsFileError(ex)) { skipped.AddRange(source.Addons); }
                processed++;
                Report();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        var groups = matches.Where(m => m.Value.Count >= 2)
            .Select(m => new VpkDuplicateGroup(m.Key.Size, m.Key.Hash, m.Value.ToArray()))
            .OrderByDescending(g => g.ReclaimableBytes).ThenByDescending(g => g.FileSize).ToArray();
        return new(groups, scanned, count, skipped.ToArray(), token.IsCancellationRequested);
    }
}

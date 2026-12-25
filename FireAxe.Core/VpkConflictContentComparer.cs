using System.Security.Cryptography;
using SteamDatabase.ValvePak;

namespace FireAxe;

public enum ConflictContentComparisonStatus { Identical, Different, Unreadable }
public enum ConflictReadError
{
    MissingFile, MissingShard, MissingEntry, Truncated, Crc, Ambiguous, DirectoryTooLarge, Changed, ReadFailed
}

public sealed record ConflictParticipant(Guid AddonId, string Name, bool Enabled, int Priority, string? Path);
public sealed record ConflictContentEntry(ConflictParticipant Participant, int? Group, bool MetadataOnly, ConflictReadError? Error);
public sealed record ConflictContentComparison(ConflictContentComparisonStatus Status, IReadOnlyList<ConflictContentEntry> Entries)
{
    internal int HashBytes { get; init; }
    internal string[] Shards { get; init; } = [];
}

public static class VpkConflictContentComparer
{
    private const int Limit = 32 * 1024 * 1024;
    internal const int Budget = 4 * Limit;

    private sealed record Stamp(string Path, long Length, DateTime Modified)
    {
        public static Stamp Capture(string path)
        {
            var info = new FileInfo(path);
            return new(path, info.Length, info.LastWriteTimeUtc);
        }
    }

    private sealed class Candidate(ConflictParticipant participant)
    {
        public ConflictParticipant Participant => participant;
        public Stamp? Directory, Shard;
        public string? ShardPath;
        public (long Length, uint Crc) Key;
        public ConflictReadError? Error;
        public string? Hash;
        public bool MetadataOnly;
    }

    public static Task<ConflictContentComparison> CompareAsync(string file, IEnumerable<ConflictParticipant> participants,
        CancellationToken token = default)
    {
        return CompareAsync(file, participants, Budget, token);
    }

    internal static Task<ConflictContentComparison> CompareAsync(string file, IEnumerable<ConflictParticipant> participants,
        int budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = participants.Select(p => new Candidate(p)).ToArray();
        return Task.Run(() => Compare(file.Replace('\\', '/'), snapshot, Math.Min(Budget, budget), token), token);
    }

    private static ConflictContentComparison Compare(string file, Candidate[] items, long remaining, CancellationToken token)
    {
        long initial = remaining;
        foreach (var item in items)
            item.Error = Inspect(item, file, false, token);

        foreach (var bucket in items.Where(i => i.Error == null).GroupBy(i => i.Key))
        {
            token.ThrowIfCancellationRequested();
            var length = bucket.Key.Length;
            foreach (var item in bucket)
            {
                token.ThrowIfCancellationRequested();
                item.MetadataOnly = length > Limit || length > remaining;
                if (item.MetadataOnly || bucket.Count() == 1) continue;
                remaining -= length;
                item.Error = Inspect(item, file, true, token);
            }

            // A skipped entry can share the directory group only when no collision was observed.
            var hashes = bucket.Where(i => i.Error == null && i.Hash != null).Select(i => i.Hash).Distinct().Take(2).ToArray();
            if (hashes.Length == 1)
                foreach (var item in bucket.Where(i => i.MetadataOnly)) item.Hash = hashes[0];
        }

        var groups = new Dictionary<(long, uint, string?), int>();
        var entries = new List<ConflictContentEntry>();
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            int? group = null;
            if (item.Error == null)
            {
                var key = (item.Key.Length, item.Key.Crc, item.Hash);
                groups.TryAdd(key, groups.Count + 1);
                group = groups[key];
            }
            entries.Add(new(item.Participant, group, item.MetadataOnly, item.Error));
        }
        var status = items.Length < 2 || items.Any(i => i.Error != null) ? ConflictContentComparisonStatus.Unreadable
            : groups.Count == 1 ? ConflictContentComparisonStatus.Identical : ConflictContentComparisonStatus.Different;
        return new(status, entries)
        {
            HashBytes = (int)(initial - remaining),
            Shards = items.Where(i => i.ShardPath != null).Select(i => i.ShardPath!).Distinct().ToArray()
        };
    }

    // Reopen only matching candidates. Never retain a library of parsed trees or open handles.
    internal static (byte[] Data, ConflictTextDiffError? Error) ReadText(ConflictParticipant participant, string file, CancellationToken token)
    {
        var item = new Candidate(participant);
        if (Inspect(item, file.Replace('\\', '/'), false, token) != null) return ([], ConflictTextDiffError.ReadFailed);
        if (item.Key.Length > VpkConflictTextDiff.MaxBytes) return ([], ConflictTextDiffError.FileTooLarge);
        var data = new byte[(int)item.Key.Length];
        if (Inspect(item, file.Replace('\\', '/'), true, token, data) != null) return ([], ConflictTextDiffError.ReadFailed);
        return (data, null);
    }

    private static ConflictReadError? Inspect(Candidate item, string file, bool hash, CancellationToken token, byte[]? buffer = null)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(item.Participant.Path)) return ConflictReadError.MissingFile;
        var path = item.Participant.Path;
        bool shard = false;
        try
        {
            using var fs = File.OpenRead(path);
            var stamp = Stamp.Capture(path);
            if (hash && item.Directory != stamp) return ConflictReadError.Changed;
            item.Directory = stamp;
            using var reader = new BinaryReader(fs, System.Text.Encoding.UTF8, leaveOpen: true);
            if (reader.ReadUInt32() != 0x55aa1234) return ConflictReadError.ReadFailed;
            uint version = reader.ReadUInt32();
            uint tree = reader.ReadUInt32();
            if (tree > Limit) return ConflictReadError.DirectoryTooLarge;
            if (version is not (1 or 2)) return ConflictReadError.ReadFailed;
            long dataStart = (version == 1 ? 12L : 28L) + tree;
            long dataLength = version == 1 ? fs.Length - dataStart : reader.ReadUInt32();
            if (dataLength < 0 || dataStart + dataLength > fs.Length) return ConflictReadError.Truncated;
            fs.Position = 0;
            using var pak = new Package();
            pak.SetFileName(path);
            pak.Read(fs);
            PackageEntry? entry = null;
            foreach (var candidate in pak.Entries!.Values.SelectMany(g => g))
            {
                token.ThrowIfCancellationRequested();
                if (!candidate.GetFullPath().Replace('\\', '/').Equals(file, StringComparison.OrdinalIgnoreCase)) continue;
                if (entry != null) return ConflictReadError.Ambiguous;
                entry = candidate;
            }
            if (entry == null) return ConflictReadError.MissingEntry;
            var key = (VpkResourceAnalyzer.Size(entry), entry.CRC32);
            if (hash && item.Key != key) return ConflictReadError.Changed;
            item.Key = key;
            if (entry.Length > 0)
            {
                shard = entry.ArchiveIndex != 0x7fff;
                if (shard)
                {
                    string prefix = path.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase) ? path[..^8] : path[..^4];
                    item.ShardPath = $"{prefix}_{entry.ArchiveIndex:D3}.vpk";
                    var part = Stamp.Capture(item.ShardPath);
                    if (hash && item.Shard != part) return ConflictReadError.Changed;
                    item.Shard = part;
                    using var stream = File.OpenRead(part.Path);
                    dataLength = stream.Length;
                }
                if ((long)entry.Offset + entry.Length > dataLength) return ConflictReadError.Truncated;
            }
            if (hash)
            {
                token.ThrowIfCancellationRequested();
                var bytes = buffer ?? new byte[(int)item.Key.Length];
                pak.ReadEntry(entry, bytes, validateCrc: true);
                token.ThrowIfCancellationRequested();
                if (buffer == null) item.Hash = Convert.ToHexString(SHA256.HashData(bytes));
            }
            return stamp != Stamp.Capture(path) || item.Shard is { } s && s != Stamp.Capture(s.Path)
                ? ConflictReadError.Changed : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return shard ? ConflictReadError.MissingShard : ConflictReadError.MissingFile;
        }
        catch (EndOfStreamException) { return ConflictReadError.Truncated; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message.Contains("CRC", StringComparison.OrdinalIgnoreCase)
                ? ConflictReadError.Crc : ConflictReadError.ReadFailed;
        }
    }
}

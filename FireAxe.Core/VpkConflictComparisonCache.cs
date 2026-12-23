using System.Text;

namespace FireAxe;

public sealed class VpkConflictComparisonCache
{
    private sealed record Cached(ConflictContentComparison Result, string Shards);
    private readonly Dictionary<string, Cached> _entries = [];
    private readonly Queue<string> _order = new();
    private readonly Dictionary<string, int> _files = new(StringComparer.OrdinalIgnoreCase);

    private static string Normalize(string file) => file.Replace('\\', '/').TrimStart('/');

    internal bool ContainsFile(string file)
    {
        lock (_entries) return _files.ContainsKey(Normalize(file));
    }
    public static VpkConflictComparisonCache Shared { get; } = new();

    private static string? Fingerprint(IEnumerable<string?> paths)
    {
        try { return ReadFingerprint(paths); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string ReadFingerprint(IEnumerable<string?> paths)
    {
        var key = new StringBuilder();
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path)) { key.Append('|'); continue; }
            var info = new FileInfo(path);
            key.Append('|').Append(OperatingSystem.IsWindows() ? info.FullName.ToUpperInvariant() : info.FullName)
                .Append('|').Append(info.Exists ? info.Length : -1).Append('|').Append(info.LastWriteTimeUtc.Ticks);
        }
        return key.ToString();
    }

    internal static string? Key(string file, ConflictParticipant[] snapshot)
    {
        var fingerprint = Fingerprint(snapshot.Select(p => p.Path));
        return fingerprint == null ? null : Normalize(file).ToUpperInvariant() + "\0" + fingerprint;
    }

    internal ConflictContentComparison? Lookup(string? key, ConflictParticipant[] snapshot)
    {
        if (key == null) return null;
        Cached? entry;
        lock (_entries)
            if (!_entries.TryGetValue(key, out entry)) return null;
        if (entry.Shards != Fingerprint(entry.Result.Shards)) return null;
        return entry.Result with
        {
            Entries = entry.Result.Entries.Select((e, i) => e with { Participant = snapshot[i] }).ToArray(),
            HashBytes = 0
        };
    }

    internal void Store(string key, ConflictContentComparison result)
    {
        if (result.Entries.Any(e => e.Error is ConflictReadError.Changed or ConflictReadError.ReadFailed)) return;
        if (Fingerprint(result.Shards) is not { } shards) return;
        var cached = new Cached(result, shards);
        lock (_entries)
        {
            if (!_entries.ContainsKey(key))
            {
                _order.Enqueue(key);
                var file = key[..key.IndexOf('\0')];
                _files[file] = _files.GetValueOrDefault(file) + 1;
            }
            _entries[key] = cached;
            if (_order.Count > 1000)
            {
                var evicted = _order.Dequeue();
                _entries.Remove(evicted);
                var file = evicted[..evicted.IndexOf('\0')];
                if (--_files[file] == 0) _files.Remove(file);
            }
        }
    }
}

// One sequential consumer per run. Cache hits do not spend any of the run's read budget.
public sealed class VpkConflictBatch
{
    private readonly VpkConflictComparisonCache _cache;
    private int _remaining;

    public VpkConflictBatch() : this(VpkConflictComparisonCache.Shared, VpkConflictContentComparer.Budget) { }

    internal VpkConflictBatch(VpkConflictComparisonCache cache, int budget)
    {
        _cache = cache;
        _remaining = Math.Min(budget, VpkConflictContentComparer.Budget);
    }

    public bool MayHaveResult(string file) => _cache.ContainsFile(file);

    public Task<ConflictContentComparison?> CheckAsync(string file, ConflictParticipant[] participants,
        bool cacheOnly, CancellationToken token)
    {
        if (cacheOnly && !MayHaveResult(file)) return Task.FromResult<ConflictContentComparison?>(null);
        var snapshot = participants.ToArray();
        return Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var key = VpkConflictComparisonCache.Key(file, snapshot);
            var hit = _cache.Lookup(key, snapshot);
            if (cacheOnly || hit != null) return hit;
            var result = await VpkConflictContentComparer.CompareAsync(file, snapshot, _remaining, token).ConfigureAwait(false);
            _remaining -= result.HashBytes;
            token.ThrowIfCancellationRequested();
            if (key != null)
            {
                if (key != VpkConflictComparisonCache.Key(file, snapshot))
                    return new ConflictContentComparison(ConflictContentComparisonStatus.Unreadable,
                        snapshot.Select(p => new ConflictContentEntry(p, null, false, ConflictReadError.Changed)).ToArray());
                _cache.Store(key, result);
            }
            return result;
        }, token);
    }
}

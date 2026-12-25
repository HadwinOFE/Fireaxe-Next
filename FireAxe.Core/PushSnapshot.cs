using Newtonsoft.Json;
using System.Text;
using ValveKeyValue;

namespace FireAxe;

public sealed record PushSnapshotSummary(DateTime SavedAtUtc, int WillAddCount, int WillRemoveCount,
    int WillKeepCount, int BeforeLinkCount, int AfterLinkCount, string Digest);
public sealed record PushRollbackResult(int RestoredLinkCount);

public enum PushRollbackRefusalReason
{
    MissingSnapshot, InvalidSnapshot, SnapshotChanged, MissingSources, ListChanged,
    LinksChanged, NameCollision, UncertainList
}

public sealed class PushRollbackRefusedException(PushRollbackRefusalReason reason, params string[] details)
    : IOException($"Rollback refused: {reason}. {string.Join(", ", details)}")
{
    public PushRollbackRefusalReason Reason { get; } = reason;
    public IReadOnlyList<string> Details { get; } = details;
}

internal sealed record PushSnapshot(int Version, string Game, DateTime SavedAtUtc, byte[]? BeforeListBase64,
    string BeforeListHash, string AfterListHash, long AfterListWriteTimeUtcTicks,
    Dictionary<string, string> BeforeLinks, Dictionary<string, string> AfterLinks, string Checksum)
{
    internal static string FilePath(string game) =>
        Path.Join(Path.GetDirectoryName(GamePathUtils.GetAddonListPath(game)), ".fireaxe-push-snapshot.json");

    internal static PushSnapshot Create(string game, DateTime saved, byte[]? before, string afterHash,
        long ticks, Dictionary<string, string> old, Dictionary<string, string> next)
    {
        var snapshot = new PushSnapshot(1, game, saved, before, PushRecovery.Hash(before), afterHash, ticks, old, next, "");
        return snapshot with { Checksum = snapshot.ComputeChecksum() };
    }

    private string ComputeChecksum() =>
        PushRecovery.Hash(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(this with { Checksum = "" })));

    internal bool Valid(string game) =>
        Version == 1 && Game == Path.GetFullPath(game) && SavedAtUtc.Kind == DateTimeKind.Utc &&
        AfterListWriteTimeUtcTicks > 0 && AfterListHash.Length == 64 &&
        BeforeListHash == PushRecovery.Hash(BeforeListBase64) &&
        BeforeLinks.Concat(AfterLinks).All(p => PushRecovery.IsManaged(p.Key) && !string.IsNullOrEmpty(p.Value)) &&
        Checksum == ComputeChecksum();

    internal static PushSnapshot Parse(byte[] bytes, string game)
    {
        var snapshot = JsonConvert.DeserializeObject<PushSnapshot>(Encoding.UTF8.GetString(bytes));
        return snapshot != null && snapshot.Valid(game) ? snapshot : throw new InvalidDataException(FilePath(game));
    }

    internal void Publish()
    {
        var path = FilePath(Game);
        PushRecovery.ReadRegular(path); // Never follow or replace a reparse point.
        FileSystemUtils.AtomicWriteAllText(path, JsonConvert.SerializeObject(this));
    }

    internal static void Consume(string game, string digest)
    {
        var path = FilePath(game);
        if (PushRecovery.ReadRegular(path) is not { } bytes) return;
        if (PushRecovery.Hash(bytes) != digest) throw new IOException(path);
        File.Delete(path);
    }
}

public sealed partial class AddonRoot
{
    public PushSnapshotSummary? TryGetLastPushSnapshot()
    {
        var game = GamePath;
        try
        {
            if (!GamePathUtils.CheckValidity(game)) return null;
            var (snapshot, digest) = ReadSnapshot(game);
            var dir = GamePathUtils.GetAddonsPath(game);
            string Canonical(string target) => Normalize(Path.GetFullPath(target, dir));
            var before = snapshot.BeforeLinks.Values.Select(Canonical).ToArray();
            var after = snapshot.AfterLinks.Values.Select(Canonical).ToArray();
            var old = before.ToHashSet();
            var next = after.ToHashSet();
            return new(snapshot.SavedAtUtc, before.Count(t => !next.Contains(t)), after.Count(t => !old.Contains(t)),
                old.Count(next.Contains), before.Length, after.Length, digest);
        }
        catch (Exception) { return null; }
    }

    private static (PushSnapshot Snapshot, string Digest) ReadSnapshot(string game)
    {
        var path = PushSnapshot.FilePath(game);
        try
        {
            var bytes = PushRecovery.ReadRegular(path) ??
                throw new PushRollbackRefusedException(PushRollbackRefusalReason.MissingSnapshot, path);
            return (PushSnapshot.Parse(bytes, game), PushRecovery.Hash(bytes));
        }
        catch (Exception ex) when (ex is not PushRollbackRefusedException)
        {
            throw new PushRollbackRefusedException(PushRollbackRefusalReason.InvalidSnapshot, path);
        }
    }

    public Task<PushRollbackResult> RollbackPushAsync(PushSnapshotSummary? confirmed = null)
    {
        this.ThrowIfInvalid();
        var game = EnsureValidGamePath();
        return Task.Run(() => RollbackPush(game, confirmed));
    }

    public PushRollbackResult RollbackPush()
    {
        this.ThrowIfInvalid();
        return RollbackPush(EnsureValidGamePath(), null);
    }

    private PushRollbackResult RollbackPush(string game, PushSnapshotSummary? confirmed)
    {
        using var pushLock = PushRecovery.Acquire(game);
        PushRecovery.Recover(game);
        var (snapshot, digest) = ReadSnapshot(game);
        if (confirmed != null && confirmed.Digest != digest)
            throw new PushRollbackRefusedException(PushRollbackRefusalReason.SnapshotChanged);
        var dir = GamePathUtils.GetAddonsPath(game);
        var list = GamePathUtils.GetAddonListPath(game);
        var targets = snapshot.BeforeLinks.Values.Select(t => Path.GetFullPath(t, dir)).Distinct().ToArray();
        var missing = targets.Where(t => !File.Exists(t)).ToArray();
        if (missing.Length > 0)
            throw new PushRollbackRefusedException(PushRollbackRefusalReason.MissingSources, missing);

        byte[]? current;
        try { current = PushRecovery.ReadRegular(list); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PushRollbackRefusedException(PushRollbackRefusalReason.ListChanged, list);
        }
        if (current == null || PushRecovery.Hash(current) != snapshot.AfterListHash)
            throw new PushRollbackRefusedException(PushRollbackRefusalReason.ListChanged, list);
        if (snapshot.BeforeListBase64 == null && !OnlyManagedEntries(current))
            throw new PushRollbackRefusedException(PushRollbackRefusalReason.UncertainList, list);

        var expected = new Dictionary<string, string>(snapshot.AfterLinks);
        var reserved = snapshot.BeforeLinks.Keys.ToHashSet(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFileSystemEntries(dir))
        {
            var name = Path.GetFileName(path);
            if (!PushRecovery.IsManaged(name) || File.GetAttributes(path).HasFlag(FileAttributes.Directory)
                || new FileInfo(path).LinkTarget is not { } target)
            {
                if (reserved.Contains(name))
                    throw new PushRollbackRefusedException(PushRollbackRefusalReason.NameCollision, path);
                continue;
            }
            if (!expected.Remove(name, out var original) || original != target)
                throw new PushRollbackRefusedException(PushRollbackRefusalReason.LinksChanged, path);
        }
        if (expected.Count != 0)
            throw new PushRollbackRefusedException(PushRollbackRefusalReason.LinksChanged, expected.Keys.ToArray());

        ProbePushLink(dir, targets.FirstOrDefault(), null);
        var transaction = PushRecovery.Start(game, current, snapshot.AfterLinks, snapshot.BeforeLinks, digest);
        try
        {
            transaction.Stage();
            foreach (var (name, target) in snapshot.BeforeLinks)
                File.CreateSymbolicLink(Path.Join(dir, name), target);
            transaction.PrepareRollback(snapshot.BeforeListBase64);
            transaction.Commit();
        }
        catch (Exception ex)
        {
            bool restored;
            try { restored = !transaction.Finish(); }
            catch (Exception recovery) { throw new PushRecoveryException(PushRecovery.JournalPath(game), recovery); }
            throw new PushRollbackException(restored, ex);
        }
        CompletePushTransaction(transaction, game);
        return new(snapshot.BeforeLinks.Count);
    }

    private static bool OnlyManagedEntries(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var document = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream);
            if (document.Name != "AddonList") return false;
            foreach (var (name, value) in document.Root)
                if (!PushRecovery.IsManaged(name) || (string)value is not ("0" or "1")) return false;
            return true;
        }
        catch (Exception) { return false; }
    }
}

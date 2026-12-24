using Newtonsoft.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FireAxe;

// The journal lives beside addonlist.txt, independent of which library initiates the next Push.
// Only managed basenames are stored. Paths used for mutation are always derived locally.
internal sealed class PushRecovery
{
    internal const string JournalName = ".fireaxe-push.json";
    private static readonly Regex Managed = new(
        @"\A(?:fireaxe_link_[0-9a-fA-F]+|local_[0-9a-fA-F]{32}|workshop_[0-9]+)\.vpk\z");
    internal static bool IsManaged(string name) => Managed.IsMatch(name) &&
        (!name.StartsWith("workshop_", StringComparison.Ordinal) ||
            ulong.TryParse(name.AsSpan()["workshop_".Length..^".vpk".Length], out _));

    private enum Phase { Staging = 1, Linking, Writing, Ready, Restoring }

    private sealed record Manifest(int Version, Guid Id, string Game, Phase Phase,
        Dictionary<string, string> Old, Dictionary<string, string> Next,
        string Before, long BeforeTime, string? After = null, long? PublishedTime = null,
        string? RollbackDigest = null, PushSnapshot? Snapshot = null);

    private readonly string _addons;
    private readonly string _list;
    private readonly string _journal;
    private readonly string _candidate;
    private Manifest _state;
    private string? _saved;

    private PushRecovery(string game, Manifest state, string? saved)
    {
        _state = state;
        _saved = saved;
        _addons = GamePathUtils.GetAddonsPath(game);
        _list = GamePathUtils.GetAddonListPath(game);
        _journal = JournalPath(game);
        _candidate = $"{_list}.{state.Id:N}.tmp";
    }

    internal static string JournalPath(string game) =>
        Path.Join(Path.GetDirectoryName(GamePathUtils.GetAddonListPath(game)), JournalName);

    internal static bool HasJournal(string game) => Attributes(JournalPath(game)) != null;

    internal static IDisposable Acquire(string game) => new PushLock(JournalPath(game) + ".lock");

    internal sealed class PushLock(string path) : IDisposable
    {
        private FileStream? _stream = new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        public void Dispose()
        {
            var stream = Interlocked.Exchange(ref _stream, null);
            if (stream is null) return;
            stream.Dispose();
            // A subsequent owner may have acquired the file already.
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static PushRecovery Start(string game, byte[]? previousList,
        Dictionary<string, string> old, Dictionary<string, string> next, string? rollbackDigest = null)
    {
        var state = new Manifest(rollbackDigest == null ? 1 : 2, Guid.NewGuid(), Path.GetFullPath(game), Phase.Staging,
            old, next, Hash(previousList), File.GetLastWriteTimeUtc(GamePathUtils.GetAddonListPath(game)).Ticks,
            RollbackDigest: rollbackDigest);
        var transaction = new PushRecovery(game, state, null);
        transaction.Validate();
        transaction.Save(state);
        return transaction;
    }

    private string Link(string name) => Path.Join(_addons, name);
    internal string Backup(string name) => $"{Link(name)}.{_state.Id:N}.tmp";

    internal void Stage()
    {
        foreach (var (name, target) in _state.Old)
        {
            Require(ReadLink(Link(name)) == target, name);
            File.Move(Link(name), Backup(name));
            Require(ReadLink(Backup(name)) == target, name);
        }
        Save(_state with { Phase = Phase.Linking });
    }

    internal void Prepare(Dictionary<string, string> created, string text, Action<string, string> write,
        DateTime? savedAtUtc = null, byte[]? previous = null) =>
        PrepareBytes(created, Encoding.UTF8.GetBytes(text), () => write(_candidate, text), savedAtUtc, previous);

    internal void PrepareRollback(byte[]? bytes)
    {
        Require(_state.RollbackDigest != null, _journal);
        if (bytes == null)
        {
            // With no original list, unlinking the current list is the atomic commit point.
            Save(_state with { Phase = Phase.Ready, After = Missing });
            return;
        }
        PrepareBytes(_state.Next, bytes, () =>
        {
            // A short write must never look like a foreign replacement during recovery.
            var temp = _candidate + "." + Guid.NewGuid().ToString("N");
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output)
                {
                    output.Write(bytes);
                    output.Flush(true);
                }
                File.Move(temp, _candidate);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
        }, null, null);
    }

    private void PrepareBytes(Dictionary<string, string> created, byte[] bytes, Action write,
        DateTime? savedAtUtc, byte[]? previous)
    {
        Save(_state with { Phase = Phase.Writing, Next = created, After = Hash(bytes) });
        Require(ReadRegular(_candidate) == null, _candidate);
        write();
        Require(Hash(ReadRegular(_candidate)) == _state.After, _candidate);

        // Two pushes may serialize identical lists while pointing to different VPKs.
        // Persist a distinct timestamp too, so a missing candidate alone never proves commit.
        if (_state.Before == _state.After && File.GetLastWriteTimeUtc(_candidate).Ticks == _state.BeforeTime)
            File.SetLastWriteTimeUtc(_candidate, File.GetLastWriteTimeUtc(_candidate).AddSeconds(2));
        var time = File.GetLastWriteTimeUtc(_candidate);
        Require(_state.Before != _state.After || time.Ticks != _state.BeforeTime, _candidate);
        var snapshot = savedAtUtc is DateTime saved
            ? PushSnapshot.Create(_state.Game, saved, previous, _state.After!, time.Ticks, _state.Old, created)
            : null;
        Save(_state with { Phase = Phase.Ready, PublishedTime = time.Ticks, Snapshot = snapshot });
    }

    internal void Commit()
    {
        Require(_state.Phase == Phase.Ready && !Validate(), _journal);
        // Recheck the destination after validating potentially thousands of links.
        Require(Hash(ReadRegular(_list)) == _state.Before &&
            File.GetLastWriteTimeUtc(_list).Ticks == _state.BeforeTime, _list);
        if (_state.After == Missing) File.Delete(_list);
        else File.Move(_candidate, _list, overwrite: _state.Before != Missing);
    }

    // Returns true only if the replacement was published. A second interruption during
    // restore/cleanup leaves the same journal usable even if some moves already finished.
    internal static bool Recover(string game)
    {
        var path = JournalPath(game);
        try
        {
            if (ReadRegular(path) is not { } bytes) return false;
            string json = Encoding.UTF8.GetString(bytes);
            var state = JsonConvert.DeserializeObject<Manifest>(json)
                ?? throw new InvalidDataException(path);
            Require(state.Version == (state.RollbackDigest == null ? 1 : 2) && state.Id != Guid.Empty && state.Game == Path.GetFullPath(game)
                && Enum.IsDefined(state.Phase) && state.Old != null && state.Next != null, path);
            var transaction = new PushRecovery(game, state, json);
            return transaction.Finish();
        }
        catch (Exception ex)
        {
            throw new PushRecoveryException(path, ex);
        }
    }

    internal bool Finish()
    {
        bool committed = Validate();
        if (committed)
        {
            // Keep the journal until the snapshot operation has also completed. Both are replayable.
            if (_state.Snapshot is { } snapshot) snapshot.Publish();
            foreach (var (name, target) in _state.Old)
                DeleteLink(Backup(name), target);
            if (_state.RollbackDigest != null) PushSnapshot.Consume(_state.Game, _state.RollbackDigest);
        }
        else
        {
            if (_state.Phase != Phase.Restoring) Save(_state with { Phase = Phase.Restoring });
            foreach (var (name, target) in _state.Next)
            {
                if (!_state.Old.ContainsKey(name) || ReadLink(Backup(name)) != null)
                    DeleteLink(Link(name), target);
            }
            foreach (var (name, target) in _state.Old)
            {
                if (ReadLink(Backup(name)) is not { } actual) continue;
                Require(actual == target, name);
                File.Move(Backup(name), Link(name));
            }
            if (ReadRegular(_candidate) is { } candidate)
            {
                Require(Hash(candidate) == _state.After, _candidate);
                File.Delete(_candidate);
            }
        }
        CheckJournal();
        File.Delete(_journal);
        return committed;
    }

    // Preflight the entire transaction before touching even one link on recovery.
    private bool Validate()
    {
        CheckJournal();
        var s = _state;
        bool rollback = s.RollbackDigest != null;
        Require(s.Old.Keys.All(IsManaged) && s.Next.Keys.All(n => IsManaged(n) && (rollback || n.StartsWith("fireaxe_link_", StringComparison.Ordinal)))
            && s.Old.Values.Concat(s.Next.Values).All(t => !string.IsNullOrEmpty(t)), _journal);
        var names = s.Old.Keys.Union(s.Next.Keys).ToHashSet();
        Require(names.Count == names.Distinct(StringComparer.OrdinalIgnoreCase).Count(), _journal);
        foreach (var path in Directory.EnumerateFiles(_addons))
        {
            var name = Path.GetFileName(path);
            if (IsManaged(name) && !names.Contains(name))
                Require(new FileInfo(path).LinkTarget == null, name);
        }

        var candidate = ReadRegular(_candidate);
        var current = Hash(ReadRegular(_list));
        bool deleting = s.After == Missing;
        if (deleting) Require(rollback && s.Before != Missing && candidate == null, _journal);
        bool committed = s.Phase == Phase.Ready && (deleting ? current == Missing : candidate == null);
        if (s.Snapshot is { } snapshot)
            Require(!rollback && snapshot.Valid(s.Game) && snapshot.BeforeListHash == s.Before &&
                snapshot.AfterListHash == s.After && snapshot.AfterListWriteTimeUtcTicks == s.PublishedTime &&
                snapshot.BeforeLinks.SequenceEqual(s.Old) && snapshot.AfterLinks.SequenceEqual(s.Next), _journal);
        if (rollback)
        {
            var raw = ReadRegular(PushSnapshot.FilePath(s.Game));
            if (!committed || raw != null)
            {
                Require(Hash(raw) == s.RollbackDigest, _journal);
                var source = PushSnapshot.Parse(raw!, s.Game);
                Require(source.AfterLinks.SequenceEqual(s.Old) && source.BeforeLinks.SequenceEqual(s.Next)
                    && source.AfterListHash == s.Before && (s.After == null || source.BeforeListHash == s.After), _journal);
            }
        }
        if (s.Phase == Phase.Ready && !deleting)
        {
            Require(s.PublishedTime != null && s.After != null &&
                File.GetLastWriteTimeUtc(committed ? _list : _candidate).Ticks == s.PublishedTime, _list);
            Require(s.Before != s.After || s.BeforeTime != s.PublishedTime, _journal);
        }
        if (!committed) Require(File.GetLastWriteTimeUtc(_list).Ticks == s.BeforeTime, _list);
        Require(current == (committed ? s.After : s.Before), _list);
        if (candidate != null)
            Require((s.Phase is Phase.Writing or Phase.Ready or Phase.Restoring) && Hash(candidate) == s.After, _candidate);

        foreach (string name in names)
        {
            s.Old.TryGetValue(name, out var old);
            s.Next.TryGetValue(name, out var next);
            var actual = ReadLink(Link(name));
            var staged = old == null ? null : ReadLink(Backup(name));
            Require(staged == null || staged == old, name);
            if (s.Phase == Phase.Staging)
                Require(actual == (staged == null ? old : null), name);
            else if (s.Phase == Phase.Restoring && old != null && staged == null)
                Require(actual == old, name);
            else
            {
                Require(committed || staged == old, name);
                Require(actual == next || ((s.Phase is Phase.Linking or Phase.Restoring) && actual == null), name);
            }
        }
        return committed;
    }

    private void CheckJournal()
    {
        string? actual = ReadRegular(_journal) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;
        Require(actual == _saved, _journal);
    }

    private void Save(Manifest state)
    {
        CheckJournal();
        string json = JsonConvert.SerializeObject(state);
        FileSystemUtils.AtomicWriteAllText(_journal, json);
        _saved = json;
        _state = state;
    }

    private static void DeleteLink(string path, string target)
    {
        if (ReadLink(path) is not { } actual) return;
        Require(actual == target, path);
        File.Delete(path);
    }

    private static string? ReadLink(string path)
    {
        var attributes = Attributes(path);
        if (attributes == null) return null;
        Require(!attributes.Value.HasFlag(FileAttributes.Directory), path);
        return new FileInfo(path).LinkTarget ?? throw new IOException($"Expected a symbolic link at {path}.");
    }

    internal static byte[]? ReadRegular(string path)
    {
        var attributes = Attributes(path);
        if (attributes == null) return null;
        Require((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0, path);
        return File.ReadAllBytes(path);
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
    }

    private const string Missing = "missing";
    internal static string Hash(byte[]? bytes) => bytes == null ? Missing : Convert.ToHexString(SHA256.HashData(bytes));

    private static void Require(bool valid, string path)
    {
        if (!valid) throw new IOException($"Unexpected Push state at {path}.");
    }
}

public sealed class PushRecoveryException(string journal, Exception cause)
    : IOException($"Push recovery paused. Check {journal}.", cause)
{
    public string Journal { get; } = journal;
}

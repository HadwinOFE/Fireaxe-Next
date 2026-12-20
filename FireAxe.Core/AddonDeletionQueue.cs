using Serilog;

namespace FireAxe;

public enum DeletionMode { Recycle, Permanent, Missing }

// Owned by the library, so the picker and main explorer see the same pending nodes.
// Mutations run on the model thread. Pending nodes remain intact in autosaves.
public sealed class AddonDeletionQueue
{
    private readonly AddonRoot _root;
    private readonly List<Batch> _batches = [];
    internal object SyncRoot => _batches;
    internal AddonDeletionQueue(AddonRoot root) => _root = root;
    public event Action? Changed;
    private int _blocked;
    internal bool HasPending
    {
        get { lock (_batches) return _batches.Count != 0; }
    }

    public IDisposable BlockNew()
    {
        lock (_batches) _blocked++;
        bool released = false;
        return DisposableUtils.Create(() =>
        {
            lock (_batches)
            {
                if (!released) _blocked--;
                released = true;
            }
        });
    }

    public Batch? Begin(IEnumerable<AddonNode> nodes, DeletionMode mode)
    {
        Batch? batch;
        lock (_batches) batch = BeginCore(nodes, mode);
        if (batch != null) NotifyChanged();
        return batch;
    }

    private void NotifyChanged()
    {
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try { handler(); }
            catch (Exception ex) { Log.Error(ex, "Deletion queue change handler failed."); }
        }
    }

    private Batch? BeginCore(IEnumerable<AddonNode> nodes, DeletionMode mode)
    {
        if (_blocked != 0 || !_root.IsValid) return null;
        var selected = nodes.Where(n => n.IsValid && n.Root == _root).ToHashSet();
        var targets = selected.Where(n => !HasSelectedAncestor(n)).ToArray();
        if (targets.Length == 0 || targets.Any(n => n.IsPendingDeletion ||
            n.GetSelfAndDescendantsByDfsPreorder().Any(child => child.PendingDeletion))) return null;

        var batch = new Batch(this, targets, mode);
        _batches.Add(batch);
        foreach (var node in targets) node.PendingDeletion = true;
        batch.Start();
        return batch;

        bool HasSelectedAncestor(AddonNode node)
        {
            for (var parent = node.Group; parent != null; parent = parent.Group)
                if (selected.Contains(parent)) return true;
            return false;
        }
    }

    public async Task<bool> DrainAsync()
    {
        using var block = BlockNew();
        Batch[] batches;
        lock (_batches) batches = _batches.ToArray();
        foreach (var batch in batches) batch.Commit();
        var results = await Task.WhenAll(batches.Select(b => b.Completion));
        return results.All(result => result.Failures.Count == 0);
    }

    public sealed record Result(bool Undone, int Deleted, int Skipped, IReadOnlyList<(string Path, Exception Error)> Failures);

    public sealed class Batch
    {
        private readonly AddonDeletionQueue _queue;
        private readonly TaskCompletionSource<bool> _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Target[] _targets;
        public int Count => _targets.Length;
        public string FirstName => _targets[0].Name;
        public DeletionMode Mode { get; }
        public bool SupportsUndo => Mode is DeletionMode.Permanent or DeletionMode.Missing;
        public Task Decision => _decision.Task;
        public Task<Result> Completion { get; private set; } = null!;

        internal Batch(AddonDeletionQueue queue, AddonNode[] targets, DeletionMode mode)
        {
            _queue = queue;
            Mode = mode;
            _targets = targets.Select(node => new Target(node, mode)).ToArray();
        }

        internal void Start()
        {
            Completion = RunAsync();
            if (!SupportsUndo) Commit();
        }

        public void Commit() => _decision.TrySetResult(true);
        public bool Undo() => SupportsUndo && _decision.TrySetResult(false);

        private async Task<Result> RunAsync()
        {
            try
            {
                if (!await _decision.Task) return new(true, 0, 0, []);
                int skipped = 0;
                var failed = new List<(string, Exception)>();
                var tasks = new List<(string Path, Task Work)>();
                // File-backed targets take the same lock again to detach after I/O.
                lock (_queue._batches)
                {
                    foreach (var target in _targets)
                    {
                        try
                        {
                            if (!_queue._root.IsValid || !target.IsCurrent())
                            {
                                skipped++;
                                continue;
                            }
                            tasks.Add((target.Path, target.DeleteAsync()));
                        }
                        catch (Exception ex) { failed.Add((target.Path, ex)); }
                    }
                }
                foreach (var (path, work) in tasks)
                {
                    try { await work; }
                    catch (Exception ex) { failed.Add((path, ex)); }
                }
                return new(false, Count - skipped - failed.Count, skipped, failed);
            }
            finally
            {
                bool notify;
                lock (_queue._batches)
                {
                    foreach (var target in _targets) target.Node.PendingDeletion = false;
                    _queue._batches.Remove(this);
                    notify = _targets.Any(t => t.Node.IsValid);
                }
                if (notify) _queue.NotifyChanged();
            }
        }

        private sealed class Target(AddonNode node, DeletionMode mode)
        {
            public AddonNode Node { get; } = node;
            public string Name { get; } = node.Name;
            public string Path { get; } = node.NodePath;
            private readonly Guid _id = node.Id;
            private readonly AddonGroup? _parent = node.Group;
            private readonly AddonNode[] _tree = node.GetSelfAndDescendantsByDfsPreorder().ToArray();
            private readonly FileStamp? _stamp = mode == DeletionMode.Missing ? null : Stamp(node);
            // A write inside a subfolder need not update the outer folder timestamp.
            // Check the contents as well before a deferred, irreversible directory delete.
            private readonly Dictionary<string, FileStamp>? _contents =
                mode == DeletionMode.Permanent && node.RequireFile && node.IsDirectory &&
                node.Name != AddonNode.NullName && Directory.Exists(node.FullFilePath)
                    ? Contents(node.FullFilePath).ToDictionary(item => item.Path, item => item.Stamp)
                    : null;

            public Task DeleteAsync() => _stamp == null ? Node.DestroyAsync()
                : Node.DestroyWithFileAsync(mode == DeletionMode.Permanent,
                    path => StampPath(path) == _stamp && ContentsUnchanged(path), IsSameNode);

            public bool IsCurrent()
            {
                if (!IsSameNode()) return false;
                return Stamp(Node) == _stamp && (_contents == null || ContentsUnchanged(Node.FullFilePath));
            }

            private bool IsSameNode() => Node.IsValid && Node.Id == _id && Node.Group == _parent &&
                Node.NodePath == Path && _tree.SequenceEqual(Node.GetSelfAndDescendantsByDfsPreorder());

            private bool ContentsUnchanged(string path)
            {
                if (_contents == null) return true;
                int count = 0;
                foreach (var item in Contents(path))
                {
                    if (!_contents.TryGetValue(item.Path, out var stamp) || stamp != item.Stamp) return false;
                    count++;
                }
                return count == _contents.Count;
            }

            private static IEnumerable<(string Path, FileStamp Stamp)> Contents(string path)
            {
                var pending = new Stack<DirectoryInfo>();
                pending.Push(new DirectoryInfo(path));
                while (pending.TryPop(out var directory))
                {
                    if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    foreach (var item in directory.EnumerateFileSystemInfos())
                    {
                        yield return (item.FullName, FileStamp.From(item));
                        if (item is DirectoryInfo child) pending.Push(child);
                    }
                }
            }

            private readonly record struct FileStamp(DateTime Created, DateTime Modified, long Size, FileAttributes Attributes)
            {
                public static FileStamp From(FileSystemInfo info) =>
                    new(info.CreationTimeUtc, info.LastWriteTimeUtc, info is FileInfo file ? file.Length : -1, info.Attributes);
            }

            private static FileStamp? Stamp(AddonNode node)
            {
                if (!node.RequireFile || node.Name == AddonNode.NullName) return null;
                var path = node.FullFilePath;
                FileSystemUtils.EnsurePathUnderDirectory(path, node.Root.DirectoryPath);
                return StampPath(path);
            }

            private static FileStamp? StampPath(string path)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(path); }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path);
                return FileStamp.From(info);
            }
        }
    }
}

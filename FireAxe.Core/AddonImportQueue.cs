using Serilog;

namespace FireAxe;

// One queue per open library. Call from the root's scheduler thread, like ImportAsync.
// Reserve a place before the first await so leaving also waits for queued scans.
public sealed class AddonImportQueue(AddonRoot root)
{
    private Task _tail = Task.CompletedTask;
    private int _blocked;

    public bool IsBlocked => _blocked != 0;

    public IDisposable BlockNew()
    {
        _blocked++;
        bool released = false;
        return DisposableUtils.Create(() =>
        {
            if (released) return;
            released = true;
            _blocked--;
        });
    }

    public Task DrainAsync() => _tail;

    public static bool IsSupportedFile(string path)
        => ImportScanner.IsVpk(path) || ArchiveVpkExtractor.IsSupportedArchiveExtension(Path.GetExtension(path));

    public Task<AddonRoot.ImportResult?> ScanAsync(AddonGroup? group = null)
        => EnqueueAsync(group, async directory =>
        {
            var snapshot = ImportScanner.CreateSnapshot(root, group);
            var plan = await Task.Run(() => ImportScanner.Scan(snapshot));
            return Apply(group, directory, plan.Items);
        });

    public Task<DropImportResult?> DropAsync(AddonGroup? group, IReadOnlyList<string> paths,
        Action<int, int, string, int, int>? progress = null,
        Func<ZipNamePrompt, Task<ZipNameSelection?>>? chooseName = null,
        CancellationToken cancellationToken = default)
        => EnqueueAsync(group, async directory =>
        {
            var result = new DropImportResult();
            var landed = new List<ImportPlanItem>();
            await Task.Run(() => result.CopyFilesAsync(paths, directory, landed, progress, chooseName, cancellationToken));
            if (landed.Count > 0)
            {
                result.Import = Apply(group, directory, landed);
            }
            return result;
        });

    private async Task<T?> EnqueueAsync<T>(AddonGroup? group, Func<string, Task<T>> run) where T : class
    {
        if (IsBlocked) return null;

        using var blockMove = group?.BlockMove();
        string directory = group?.FullFilePath ?? root.DirectoryPath;
        var previous = _tail;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tail = completed.Task;
        try
        {
            await previous;
            ValidateTarget(group, directory);
            return await run(directory);
        }
        finally
        {
            // A failed operation reports to its own caller and never poisons the queue.
            completed.SetResult();
        }
    }

    private void ValidateTarget(AddonGroup? group, string directory)
    {
        root.ThrowIfInvalid();
        if (group != null && (!group.IsValid || group.Root != root || group.IsPendingDeletion
            || group.FullFilePath != directory))
        {
            throw new InvalidOperationException("The import target is no longer available.");
        }
    }

    private AddonRoot.ImportResult Apply(AddonGroup? group, string directory, IReadOnlyList<ImportPlanItem> items)
    {
        ValidateTarget(group, directory);
        using var block = root.BlockAutoCheck();
        var results = new List<AddonRoot.ImportResultItem>(items.Count);
        // Resolve folders first as in AddonRoot.ApplyImport: pack.zip and pack.vpk
        // need the folder name reserved before assigning the local addon's unique name.
        var plans = new List<ImportPlan>();
        foreach (var batch in items.GroupBy(item => item.GroupRelativePath))
        {
            try
            {
                var parent = ResolveGroup(group, batch.Key);
                var pending = new List<ImportPlanItem>();
                foreach (var item in batch)
                {
                    // A drop can restore a missing file without needing a second node.
                    var known = parent.TryGetNodeByName(Path.GetFileNameWithoutExtension(item.SourcePath));
                    if (known != null && string.Equals(known.FileName, Path.GetFileName(item.SourcePath),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    {
                        continue;
                    }
                    pending.Add(item with { GroupRelativePath = "" });
                }
                plans.Add(new ImportPlan(parent as AddonGroup, pending));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to resolve import folder {Path}", batch.Key);
                foreach (var item in batch)
                {
                    results.Add(new RegistrationFailure(root, item.SourcePath, ex));
                }
            }
        }
        // ApplyImport handles individual file errors once the destination group exists.
        foreach (var plan in plans)
        {
            results.AddRange(root.ApplyImport(plan).Items);
        }
        return new AddonRoot.ImportResult(results);
    }

    private IAddonNodeContainer ResolveGroup(AddonGroup? group, string relativePath)
    {
        IAddonNodeContainer parent = group is null ? root : group;
        foreach (string segment in relativePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (AddonNode.SanitizeName(segment) != segment)
                throw new InvalidFilePathException(relativePath);

            var child = parent.TryGetNodeByName(segment);
            if (child == null)
            {
                var folder = AddonNode.Create<AddonGroup>(root, parent as AddonGroup);
                folder.Name = segment;
                parent = folder;
            }
            else if (child is AddonGroup { IsPendingDeletion: false } existing)
            {
                parent = existing;
            }
            else
            {
                throw new AddonNameExistsException(segment);
            }
        }
        return parent;
    }

    private sealed class RegistrationFailure(AddonRoot root, string path, Exception error)
        : AddonRoot.ImportResultItem(root, path, null)
    {
        public override bool Success => false;
        public override Exception Exception => error;
        public override AddonNode Addon => throw new InvalidOperationException();
    }
}

public sealed class DropImportResult
{
    public AddonRoot.ImportResult? Import { get; internal set; }
    public List<string> SkippedFileNames { get; } = [];
    public List<string> FailedArchiveNames { get; } = [];
    public List<string> NoVpkArchiveNames { get; } = [];
    public List<string> UnsafeEntryKeys { get; } = [];
    public List<string> FailedFileNames { get; } = [];
    public int IgnoredFileCount { get; private set; }

    internal async Task CopyFilesAsync(IReadOnlyList<string> paths, string directory, List<ImportPlanItem> landed,
        Action<int, int, string, int, int>? progress, Func<ZipNamePrompt, Task<ZipNameSelection?>>? chooseName,
        CancellationToken cancellationToken)
    {
        var archives = new List<string>();
        foreach (string path in paths)
        {
            if (cancellationToken.IsCancellationRequested) return;
            if (!ImportScanner.IsVpk(path))
            {
                if (ArchiveVpkExtractor.IsSupportedArchiveExtension(Path.GetExtension(path))) archives.Add(path);
                else IgnoredFileCount++;
                continue;
            }

            string name = Path.GetFileName(path);
            string target = Path.Join(directory, name);
            if (File.Exists(target))
            {
                SkippedFileNames.Add(name);
                continue;
            }
            try
            {
                Directory.CreateDirectory(directory);
                CopyToNewFile(path, target);
                landed.Add(new ImportPlanItem(target, "", ImportPlanItemKind.Local, null));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to copy dropped file {Path}", path);
                FailedFileNames.Add(name);
            }
        }

        for (int i = 0; i < archives.Count; i++)
        {
            string path = archives[i];
            string name = Path.GetFileName(path);
            string folder = Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrWhiteSpace(folder) || folder is "." or "..") folder = name;
            try
            {
                var outcome = await ArchiveVpkExtractor.ExtractVpkFilesCore(path, Path.Join(directory, folder),
                    (done, total) => progress?.Invoke(i + 1, archives.Count, name, done, total),
                    limits: null,
                    // Record each move immediately, even if the archive later fails to read.
                    onExtracted: target => landed.Add(new ImportPlanItem(target,
                        Path.GetRelativePath(directory, Path.GetDirectoryName(target)!),
                        ImportPlanItemKind.Local, null)), chooseName, cancellationToken);
                if (outcome.Cancelled) break;
                SkippedFileNames.AddRange(outcome.SkippedFileNames.Select(file => Path.Join(folder, file)));
                UnsafeEntryKeys.AddRange(outcome.UnsafeEntryKeys);
                FailedFileNames.AddRange(outcome.FailedEntryNames.Select(file => Path.Join(folder, file)));
                if (!outcome.HasVpkEntries) NoVpkArchiveNames.Add(name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Warning("Failed to extract dropped archive ({Reason}).", ex.GetType().Name);
                FailedArchiveNames.Add(name);
            }
        }
    }

    private static void CopyToNewFile(string source, string target)
    {
        // Never expose a partially copied VPK to a later scan or duplicate check.
        string temp = Path.Join(Path.GetDirectoryName(target), Path.GetRandomFileName() + ".copying");
        using var input = File.OpenRead(source);
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output) input.CopyTo(output);
            File.Move(temp, target);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}

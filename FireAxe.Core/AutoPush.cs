using Microsoft.Win32.SafeHandles;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace FireAxe;

public enum AutoPushRefusal
{
    PendingChanges, InvalidGamePath, MissingFiles, ExternalDrift, InspectionUnavailable, RecoveryRequired, SourceBusy
}

public sealed class AutoPushRefusedException(AutoPushRefusal reason, string? detail = null)
    : IOException(string.IsNullOrEmpty(detail) ? $"Auto Push refused: {reason}." : $"Auto Push refused: {reason} ({detail}).")
{
    public AutoPushRefusal Reason { get; } = reason;
}

public sealed partial class AddonRoot
{
    internal int AutomaticRepairDepth;
    public bool IsApplyingAutomaticRepair => AutomaticRepairDepth != 0;

    private sealed class AutoPushCapture
    {
        public readonly List<Guid> Sources = [];
        public readonly HashSet<Guid> Missing = [];
    }

    // Remember newly authorized paths across a burst. FileInfo caches all three values in
    // a single stat. Full identity checks and source leases are taken on a worker thread.
    internal readonly record struct FileMetadata(long Size, DateTime Created, DateTime Modified);

    // Only the owner thread captures the tree. No observable node is dereferenced by disk work.
    public sealed class AutoPushPlan
    {
        internal AutoPushPlan(AddonRoot root, ImmutableArray<(string Name, string Target, int Priority)> items,
            ImmutableArray<Guid> sources, ImmutableHashSet<Guid> missing, AutoPushPlan? previous, AutoPushPlan? baseline)
        {
            Owner = root;
            Game = root.GamePath;
            Library = root.DirectoryPath;
            Items = items;
            Sources = sources;
            Missing = missing;
            Keys = [.. items.Select(i => Normalize(i.Target))];
            HasMissing = missing.Count != 0;
            if (previous == null || baseline == null || items.IsEmpty || Keys.SequenceEqual(baseline.Keys)) return;
            var installed = baseline.Keys.ToHashSet();
            var added = ImmutableDictionary.CreateBuilder<string, FileMetadata>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            for (int i = 0; i < items.Length; i++)
            {
                if (installed.Contains(Keys[i])) continue;
                var path = items[i].Target;
                if (!previous.Additions.TryGetValue(path, out var metadata))
                {
                    var file = new FileInfo(path);
                    if (!file.Exists) { HasMissing = true; continue; }
                    metadata = new(file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc);
                }
                added.Add(path, metadata);
            }
            Additions = added.ToImmutable();
        }

        internal AddonRoot Owner { get; }
        internal string Library { get; }
        internal ImmutableArray<(string Name, string Target, int Priority)> Items { get; }
        internal ImmutableArray<Guid> Sources { get; }
        internal ImmutableHashSet<Guid> Missing { get; }
        internal ImmutableArray<string> Keys { get; }
        internal ImmutableDictionary<string, FileMetadata> Additions { get; } = ImmutableDictionary<string, FileMetadata>.Empty;
        public string Game { get; }
        public bool HasMissing { get; }
        public bool Awaits(Guid id) => Missing.Contains(id);
        public bool SameTargets(AutoPushPlan other) => Owner == other.Owner && Game == other.Game
            && Keys.SequenceEqual(other.Keys) && Missing.SetEquals(other.Missing);

        public bool SameIntent(AutoPushPlan other) => SameTargets(other) && Sources.SequenceEqual(other.Sources)
            && Items.SequenceEqual(other.Items);

        public bool ResolvesOnlyMissing(AutoPushPlan updated)
        {
            if (Owner != updated.Owner || Game != updated.Game || !updated.Missing.IsSubsetOf(Missing)) return false;
            int prior = 0;
            for (int i = 0; i < updated.Items.Length; i++)
            {
                if (Missing.Contains(updated.Sources[i])) continue;
                if (prior >= Items.Length || Sources[prior] != updated.Sources[i] || Items[prior] != updated.Items[i])
                    return false;
                prior++;
            }
            return prior == Items.Length;
        }
    }

    public AutoPushPlan CaptureAutoPushPlan(AutoPushPlan? previous = null, AutoPushPlan? baseline = null)
    {
        this.ThrowIfInvalid();
        var capture = new AutoPushCapture();
        var items = EffectivePushPlan(capture).ToImmutableArray();
        return new(this, items, [.. capture.Sources], [.. capture.Missing], previous, baseline);
    }

    // Share the preview reader, including duplicate, rank, dangling link and invalid-value checks.
    private sealed class AutoPushEvidence
    {
        public byte[]? List;
        public readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Links = new();
    }

    internal sealed record DiskIdentity(string ListHash, long Written, string SnapshotHash,
        ImmutableSortedDictionary<string, string> Links)
    {
        // Exact byte/timestamp check used under PushRecovery.Acquire to prevent TOCTOU races during commit.
        internal bool MatchesExact(DiskIdentity other) => ListHash == other.ListHash && Written == other.Written
            && SnapshotHash == other.SnapshotHash && Links.SequenceEqual(other.Links);

        // Managed-state check used across idle time so L4D2 rewriting addonlist.txt (formatting or
        // unmanaged Workshop entries) does not falsely poison Auto Push when managed links/entries match.
        internal bool MatchesManagedState(DiskIdentity other) =>
            SnapshotHash == other.SnapshotHash && Links.SequenceEqual(other.Links);

        internal static DiskIdentity Read(string game, byte[]? list, Dictionary<string, string> links)
        {
            var hash = PushRecovery.Hash(list);
            long time = File.GetLastWriteTimeUtc(GamePathUtils.GetAddonListPath(game)).Ticks;
            var bytes = PushRecovery.ReadRegular(PushSnapshot.FilePath(game));
            if (bytes != null)
            {
                PushSnapshot snapshot;
                try { snapshot = PushSnapshot.Parse(bytes, game); }
                catch (Exception) { throw new AutoPushRefusedException(AutoPushRefusal.InspectionUnavailable, "bad-snapshot"); }
                if (snapshot.AfterLinks.Count != links.Count ||
                    snapshot.AfterLinks.Any(p => links.GetValueOrDefault(p.Key) != p.Value))
                    throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift, "snapshot-links");
            }
            return new(hash, time, PushRecovery.Hash(bytes), links.ToImmutableSortedDictionary(StringComparer.Ordinal));
        }
    }

    // Timestamp/length alone cannot detect a replacement copied over with preserved timestamps.
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);

    internal readonly record struct SourceStamp(FileMetadata Metadata, uint Volume, uint IndexHigh, uint IndexLow)
    {
        public static SourceStamp Read(SafeFileHandle handle)
        {
            ByHandleFileInformation info = default;
            if (OperatingSystem.IsWindows() && !GetFileInformationByHandle(handle, out info))
                throw new AutoPushRefusedException(AutoPushRefusal.InspectionUnavailable, "source-handle");
            return new(new(RandomAccess.GetLength(handle), File.GetCreationTimeUtc(handle),
                File.GetLastWriteTimeUtc(handle)), info.Volume, info.IndexHigh, info.IndexLow);
        }
    }

    private static SafeFileHandle OpenSource(string library, string path)
    {
        if (!FileSystemUtils.IsPathUnderDirectory(path, library)
            || !path.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
            throw new AutoPushRefusedException(AutoPushRefusal.InspectionUnavailable, "source-path");
        try
        {
            for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift, "source-reparse");
                if (string.Equals(part, library, FileSystemUtils.PathComparison)) break;
            }
            return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new AutoPushRefusedException(AutoPushRefusal.MissingFiles);
        }
    }

    public sealed class AutoPushCheck
    {
        internal AutoPushCheck(AutoPushPlan plan, int generation, DiskIdentity disk,
            ImmutableDictionary<string, SourceStamp> sources, DeploymentReport report, long totalFileSize)
        {
            Plan = plan;
            Generation = generation;
            Disk = disk;
            Sources = sources;
            Report = report;
            TotalFileSize = totalFileSize;
            Signature = PlanSignature(plan.Game, plan.Items);
        }

        public AutoPushPlan Plan { get; }
        public DeploymentReport Report { get; }
        public int LinkedFileCount => Plan.Items.Length;
        public long TotalFileSize { get; }
        public string Signature { get; }
        internal int Generation { get; }
        internal DiskIdentity Disk { get; }
        internal ImmutableDictionary<string, SourceStamp> Sources { get; }

        internal void VerifyBeforeStaging(byte[]? previous, Dictionary<string, string> links)
        {
            ValidateGame(Plan.Game);
            if (Generation != Volatile.Read(ref Plan.Owner._pushGeneration) || Plan.Owner.GamePath != Plan.Game
                || !Disk.MatchesExact(DiskIdentity.Read(Plan.Game, previous, links))
                || Disk.ListHash != PushRecovery.Hash(PushRecovery.ReadRegular(GamePathUtils.GetAddonListPath(Plan.Game))))
                throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift, "before-staging");
        }

        internal void VerifySourcePaths(List<SafeFileHandle>? leases = null)
        {
            foreach (var (path, stamp) in Sources)
            {
                var handle = OpenSource(Plan.Library, path);
                using var localLease = leases == null ? handle : null;
                leases?.Add(handle);
                if (SourceStamp.Read(handle) != stamp)
                    throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift, "source-changed");
            }
        }
    }

    private static void ValidateGame(string game)
    {
        string dir = GamePathUtils.GetAddonsPath(game);
        if (!Path.IsPathFullyQualified(game) || !GamePathUtils.CheckValidity(game) || !Directory.Exists(dir)
            || new[] { game, Path.GetDirectoryName(dir)!, dir }.Any(p =>
                (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0))
            throw new AutoPushRefusedException(AutoPushRefusal.InvalidGamePath);
        if (PushRecovery.HasJournal(game))
            throw new AutoPushRefusedException(AutoPushRefusal.RecoveryRequired);
    }

    // Without a prior proof this only accepts an already synchronized library, never a pending diff.
    public Task<AutoPushCheck> InspectAutoPushAsync(AutoPushPlan plan, AutoPushCheck? baseline, CancellationToken token)
    {
        if (plan.Owner != this || baseline != null && (baseline.Plan.Owner != this || baseline.Plan.Game != plan.Game))
            throw new AutoPushRefusedException(AutoPushRefusal.PendingChanges);
        return Task.Run(() => InspectAutomatic(plan, baseline, token), token);
    }

    private AutoPushCheck InspectAutomatic(AutoPushPlan plan, AutoPushCheck? baseline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int generation = Volatile.Read(ref _pushGeneration);
        string game = plan.Game;
        ValidateGame(game);
        if (plan.HasMissing) throw new AutoPushRefusedException(AutoPushRefusal.MissingFiles);
        var evidence = new AutoPushEvidence();
        var report = InspectDisk(game, plan.Items, [], token, evidence);
        var disk = DiskIdentity.Read(game, evidence.List, evidence.Links);
        bool pristine = report.AddonListStatus == AddonListReadStatus.Missing && evidence.Links.Count == 0
            && report.ManualFiles.IsEmpty && disk.SnapshotHash == PushRecovery.Hash(null);
        if (report.Items.Any(i => i.LinkName != null && i.OldIndex == null))
            throw new AutoPushRefusedException(AutoPushRefusal.InspectionUnavailable, "disabled-managed-link");
        if (report.ManualFiles.Any(PushRecovery.IsManaged))
            throw new AutoPushRefusedException(AutoPushRefusal.InspectionUnavailable, "managed-manual-file");
        if (!pristine)
        {
            if (report.Status != DeploymentStatus.Complete)
                throw new AutoPushRefusedException(AutoPushRefusal.InspectionUnavailable, $"status={report.AddonListStatus}");
            if (!report.Diagnostics.IsEmpty)
            {
                bool onlyLibraryBrokenLinks = report.Diagnostics.All(d => d.Kind == DeploymentDiagnosticKind.BrokenSymlink)
                    && report.Items.Where(i => i.Flags.HasFlag(DeploymentItemFlags.BrokenSymlink))
                        .All(i => FileSystemUtils.IsPathUnderDirectory(i.Target, plan.Library));
                if (onlyLibraryBrokenLinks)
                    throw new AutoPushRefusedException(AutoPushRefusal.PendingChanges, "broken-library-link");
                throw new AutoPushRefusedException(AutoPushRefusal.InspectionUnavailable,
                    $"diag={string.Join(",", report.Diagnostics.Select(d => d.Kind).Distinct())}");
            }
        }

        var installed = report.Items.Where(i => i.OldIndex != null).OrderBy(i => i.OldIndex)
            .Select(i => Normalize(i.Target));
        if (baseline != null && (baseline.Generation != generation || !disk.MatchesManagedState(baseline.Disk)))
            throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift, "baseline-disk");
        var sources = ImmutableDictionary.CreateBuilder<string, SourceStamp>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (baseline != null) sources.AddRange(baseline.Sources);
        long totalFileSize = 0;
        foreach (var item in plan.Items)
        {
            token.ThrowIfCancellationRequested();
            using var handle = OpenSource(plan.Library, item.Target);
            var stamp = SourceStamp.Read(handle);
            if (sources.TryGetValue(item.Target, out var prior) && prior != stamp ||
                plan.Additions.TryGetValue(item.Target, out var added) && added != stamp.Metadata)
                throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift, "plan-addition");
            sources[item.Target] = stamp;
            totalFileSize += stamp.Metadata.Size;
        }
        if (!installed.SequenceEqual((baseline?.Plan ?? plan).Keys))
            throw new AutoPushRefusedException(AutoPushRefusal.PendingChanges);
        if (generation != Volatile.Read(ref _pushGeneration) || PushRecovery.HasJournal(game))
            throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift, "generation-or-journal");
        return new(plan, generation, disk, sources.ToImmutable(), report, totalFileSize);
    }

    // Called on the owner thread at the final hand-off. Keep deletions and moves out until Finish().
    public IDisposable HoldAutoPushSources(AutoPushPlan before, AutoPushPlan after)
    {
        var blocks = new List<IDisposable> { Deletions.BlockNew() };
        try
        {
            if (Deletions.HasPending) throw new AutoPushRefusedException(AutoPushRefusal.SourceBusy);
            foreach (var id in before.Sources.Concat(after.Sources).Distinct())
            {
                if (!TryGetNodeById(id, out var source) || source.IsPendingDeletion ||
                    source is WorkshopVpkAddon { DownloadItem: not null })
                    throw new AutoPushRefusedException(AutoPushRefusal.SourceBusy);
                blocks.Add(source.BlockMove());
            }
            return DisposableUtils.Create(() => blocks.ForEach(b => b.Dispose()));
        }
        catch
        {
            blocks.ForEach(b => b.Dispose());
            throw;
        }
    }

    public Task<AutoPushCheck> CommitAutoPushAsync(AutoPushCheck check, Func<Task<bool>> beginCommit,
        CancellationToken token) => CommitAutoPushAsync(check, beginCommit, token,
            (path, target) => File.CreateSymbolicLink(path, target), FileSystemUtils.AtomicWriteAllText);

    internal Task<AutoPushCheck> CommitAutoPushAsync(AutoPushCheck check, Func<Task<bool>> beginCommit,
        CancellationToken token, Action<string, string> createLink, Action<string, string> writeList)
    {
        var plan = check.Plan;
        var game = plan.Game;
        if (plan.Owner != this || check.Report.ToAdd + check.Report.ToRemove + check.Report.OrderChanged == 0)
            throw new AutoPushRefusedException(AutoPushRefusal.PendingChanges);
        return Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            ValidateGame(game);
            using var gameLock = PushRecovery.Acquire(game);
            ValidateGame(game);
            PushRecovery.Recover(game);
            var leases = new List<SafeFileHandle>();
            try
            {
                check.VerifySourcePaths(leases);
                token.ThrowIfCancellationRequested();
                if (!await beginCommit().ConfigureAwait(false)) throw new OperationCanceledException(token);
                // No cancellation from here. A failure of even one automatic link restores the whole batch.
                PublishPlanLocked(game, plan.Items, createLink, writeList, null, check);
                return InspectAutomatic(plan, null, CancellationToken.None);
            }
            finally { leases.ForEach(handle => handle.Dispose()); }
        }, token);
    }
}

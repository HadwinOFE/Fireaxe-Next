using System.Collections.Immutable;
using System.Text;
using ValveKeyValue;

namespace FireAxe;

public enum DeploymentStatus { Complete, Partial, Unavailable }
public enum AddonListReadStatus { NotRead, Read, Missing, Blank, Corrupt, Locked, Unreadable }
public enum DeploymentChangeKind { ToAdd, ToRemove, Unchanged }
[Flags]
public enum DeploymentItemFlags
{
    None = 0, OrderChanged = 1, BrokenSymlink = 2, Duplicate = 4,
    LinkWithoutEntry = 8, InvalidValue = 16, WillEnable = 32
}
public enum DeploymentDiagnosticKind
{
    BrokenSymlink, Duplicate, LinkWithoutEntry, EntryWithoutLink, InvalidValue, AddonListUnavailable
}

public sealed record DeploymentDiagnostic(DeploymentDiagnosticKind Kind, string Name);
public sealed record DeploymentItem(string Name, string Target, string? LinkName, DeploymentChangeKind Change,
    DeploymentItemFlags Flags, int? OldIndex, int? NewIndex, string? LinkPath, Guid? AddonId);

public sealed record DeploymentReport(DeploymentStatus Status, AddonListReadStatus AddonListStatus,
    ImmutableArray<DeploymentItem> Items, ImmutableArray<string> ManualFiles,
    ImmutableArray<DeploymentDiagnostic> Diagnostics, bool Stale)
{
    public int ToAdd => Items.Count(i => i.Change == DeploymentChangeKind.ToAdd);
    public int ToRemove => Items.Count(i => i.Change == DeploymentChangeKind.ToRemove);
    public int Unchanged => Items.Count(i => i.Change == DeploymentChangeKind.Unchanged);
    public int OrderChanged => Items.Count(i => i.Flags.HasFlag(DeploymentItemFlags.OrderChanged));
}

public sealed partial class AddonRoot
{
    private int _pushGeneration;

    public Task<DeploymentReport> InspectDeploymentAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var generation = Volatile.Read(ref _pushGeneration);
        var game = GamePath;
        var plan = EffectivePushPlan().ToArray();
        var library = new Dictionary<string, (string Name, Guid? Id)>();
        foreach (var addon in _idToNode.Values.OfType<VpkAddon>())
        {
            ct.ThrowIfCancellationRequested();
            if (!addon.IsPendingDeletion && addon.VpkFilePath is { Length: > 0 } path)
                library.TryAdd(Normalize(path), (addon.NodePath, addon.Id));
        }
        return Task.Run(() =>
        {
            var stale = false;
            try
            {
                if (GamePathUtils.CheckValidity(game))
                {
                    stale = PushRecovery.HasJournal(game);
                    var report = InspectDisk(game, plan, library, ct);
                    return report with { Stale = stale || PushRecovery.HasJournal(game)
                        || generation != Volatile.Read(ref _pushGeneration) };
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Serilog.Log.Debug(e, "Cannot inspect deployment");
            }
            return new DeploymentReport(DeploymentStatus.Unavailable, AddonListReadStatus.NotRead,
                [], [], [], stale || generation != Volatile.Read(ref _pushGeneration));
        }, ct);
    }

    private sealed record DiskLink(string Name, string Target, string Key, bool Broken);
    private sealed record ListEntry(string Value, int? Index);

    private static AddonListReadStatus ReadDeploymentList(string game, Dictionary<string, ListEntry> entries,
        AutoPushEvidence? evidence)
    {
        byte[]? bytes;
        try { bytes = PushRecovery.ReadRegular(GamePathUtils.GetAddonListPath(game)); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            return AddonListReadStatus.Locked;
        }
        catch (Exception) { return AddonListReadStatus.Unreadable; }
        if (bytes == null) return AddonListReadStatus.Missing;
        if (evidence != null) evidence.List = bytes;
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
            var text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text)) return AddonListReadStatus.Blank;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
            var document = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream);
            if (!string.Equals(document.Name, "AddonList", StringComparison.OrdinalIgnoreCase))
                return AddonListReadStatus.Corrupt;
            int index = 0;
            foreach (var (name, value) in document.Root)
            {
                if (evidence != null && (!evidence.Names.Add(name) || (string)value is not ("0" or "1")))
                    return AddonListReadStatus.Corrupt;
                if (!PushRecovery.IsManaged(name)) continue;
                var state = (string)value;
                entries.Add(name, new(state, state == "1" ? ++index : null));
            }
            return AddonListReadStatus.Read;
        }
        catch (Exception)
        {
            entries.Clear();
            return AddonListReadStatus.Corrupt;
        }
    }

    private static DeploymentReport InspectDisk(string game, IReadOnlyList<(string Name, string Target, int Priority)> plan,
        Dictionary<string, (string Name, Guid? Id)> library, CancellationToken ct, AutoPushEvidence? evidence = null)
    {
        var dir = GamePathUtils.GetAddonsPath(game);
        var entries = new Dictionary<string, ListEntry>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var status = ReadDeploymentList(game, entries, evidence);
        bool reliable = status == AddonListReadStatus.Read;
        var manual = new List<string>();
        var links = new List<DiskLink>();
        var diagnostics = new List<DeploymentDiagnostic>();
        if (!reliable) diagnostics.Add(new(DeploymentDiagnosticKind.AddonListUnavailable, "addonlist.txt"));
        foreach (var path in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (!PushRecovery.IsManaged(name) || File.GetAttributes(path).HasFlag(FileAttributes.Directory)
                || new FileInfo(path).LinkTarget is not { Length: > 0 } target)
            {
                manual.Add(name);
                continue;
            }
            var full = Path.GetFullPath(target, dir);
            evidence?.Links.Add(name, target);
            links.Add(new(name, full, Normalize(full), !File.Exists(full)));
        }

        var planned = plan.Select((p, i) => (p.Name, p.Target, Index: i + 1))
            .ToDictionary(p => Normalize(p.Target));
        var items = new List<DeploymentItem>();
        foreach (var group in links.GroupBy(l => l.Key))
        {
            ct.ThrowIfCancellationRequested();
            // Prefer the first enabled entry, then a disabled entry, then filename order.
            var ordered = group.OrderBy(l => entries.GetValueOrDefault(l.Name)?.Index ?? int.MaxValue)
                .ThenByDescending(l => entries.GetValueOrDefault(l.Name)?.Value == "0").ToArray();
            foreach (var link in ordered)
            {
                var duplicate = link != ordered[0];
                var matched = planned.Remove(link.Key, out var next);
                var flags = DeploymentItemFlags.None;
                void Flag(DeploymentItemFlags flag, DeploymentDiagnosticKind kind)
                {
                    flags |= flag;
                    diagnostics.Add(new(kind, link.Name));
                }
                if (duplicate) Flag(DeploymentItemFlags.Duplicate, DeploymentDiagnosticKind.Duplicate);
                if (link.Broken) Flag(DeploymentItemFlags.BrokenSymlink, DeploymentDiagnosticKind.BrokenSymlink);
                if (!entries.Remove(link.Name, out var entry))
                {
                    if (reliable) Flag(DeploymentItemFlags.LinkWithoutEntry, DeploymentDiagnosticKind.LinkWithoutEntry);
                }
                else if (entry.Value == "0" && matched) flags |= DeploymentItemFlags.WillEnable;
                else if (entry.Value is not ("0" or "1"))
                    Flag(DeploymentItemFlags.InvalidValue, DeploymentDiagnosticKind.InvalidValue);
                var source = library.GetValueOrDefault(link.Key);
                items.Add(new(source.Name ?? Path.GetFileName(link.Target), link.Target, link.Name,
                    matched ? DeploymentChangeKind.Unchanged : DeploymentChangeKind.ToRemove,
                    flags, entry?.Index, matched ? next.Index : null, Path.Join(dir, link.Name), source.Id));
            }
        }
        foreach (var (name, entry) in entries)
        {
            if (manual.Contains(name, entries.Comparer)) continue;
            diagnostics.Add(new(DeploymentDiagnosticKind.EntryWithoutLink, name));
            if (entry.Value is not ("0" or "1")) diagnostics.Add(new(DeploymentDiagnosticKind.InvalidValue, name));
        }
        foreach (var (key, p) in planned)
        {
            var source = library.GetValueOrDefault(key);
            items.Add(new(source.Name ?? Path.GetFileName(p.Target), p.Target, null,
                DeploymentChangeKind.ToAdd, DeploymentItemFlags.None, null, p.Index, null, source.Id));
        }

        // Compare ranks in the intersection. Display indices remain absolute and one-based.
        var common = items.Where(i => i.OldIndex != null && i.NewIndex != null && i.Flags == DeploymentItemFlags.None);
        var old = common.OrderBy(i => i.OldIndex).ToArray();
        var moved = common.OrderBy(i => i.NewIndex).Where((item, rank) => item != old[rank]).ToHashSet();
        return new(reliable ? DeploymentStatus.Complete : DeploymentStatus.Partial, status,
            [.. items.OrderBy(i => i.NewIndex ?? int.MaxValue).Select(i => moved.Contains(i)
                ? i with { Flags = i.Flags | DeploymentItemFlags.OrderChanged } : i)],
            [.. manual], [.. diagnostics], false);
    }
}

using Serilog;
using System.Collections.Concurrent;
using SteamDatabase.ValvePak;
using System;
using System.Collections.Frozen;
using System.Collections.Immutable;

namespace FireAxe;

public interface IVpkAddonConflictIgnoringFileSet
{
    bool ShouldIgnore(string file);
}

public class VpkAddonConflictIgnoringFileSet : IVpkAddonConflictIgnoringFileSet
{
    private readonly IReadOnlySet<string>[] _sets;
    private readonly Func<IReadOnlySet<string>?>[] _setProviders;

    public VpkAddonConflictIgnoringFileSet(IEnumerable<IReadOnlySet<string>> sets, IEnumerable<Func<IReadOnlySet<string>?>>? setProviders = null)
    {
        ArgumentNullException.ThrowIfNull(sets);
        setProviders ??= [];

        _sets = [.. sets];
        _setProviders = [.. setProviders];
    }

    public static VpkAddonConflictIgnoringFileSet Empty { get; } = new([]);
    
    public bool ShouldIgnore(string file)
    {
        ArgumentNullException.ThrowIfNull(file);

        foreach (var set in _sets)
        {
            if (set.Contains(file))
            {
                return true;
            }
        }
        foreach (var setProvider in _setProviders)
        {
            if (setProvider()?.Contains(file) ?? false)
            {
                return true;
            }
        }
        return false;
    }
}

public class VpkAddonConflictCheckSettings
{
    public IVpkAddonConflictIgnoringFileSet IgnoringFileSet { get; init; } = VpkAddonConflictIgnoringFileSet.Empty;

    public static VpkAddonConflictCheckSettings Default { get; } = new();
}

public static class AddonConflictUtils
{
    private static readonly FrozenSet<string> s_commonIgnoringVpkFiles = FrozenSet.ToFrozenSet([
        "addoninfo.txt", "addoninfo.jpg", "addonimage.jpg", "addonimage.vtf", 
        "sound/sound.cache", 
        "scripts/vscripts/mapspawn_addon.nut", "scripts/vscripts/response_testbed_addon.nut", "scripts/vscripts/scriptedmode_addon.nut", "scripts/vscripts/director_base_addon.nut"
    ], StringComparer.OrdinalIgnoreCase);

    private static string[]? GetVpkFileList(string vpkPath)
    {
        if (VpkArchiveCache.TryGetCachedFiles(vpkPath, out var cachedFiles))
        {
            return cachedFiles;
        }

        VpkArchiveCache.IoGate.Wait();
        try
        {
            var (_, _, files) = VpkArchiveCache.InspectOrRead(vpkPath);
            return files;
        }
        finally
        {
            VpkArchiveCache.IoGate.Release();
        }
    }

    /// <summary>
    /// Snapshot of everything the conflict scan needs, captured from the live
    /// node tree. <see cref="CreateSnapshot"/> must run on the calling
    /// (scheduler) thread; the scan itself only reads this snapshot.
    /// </summary>
    internal sealed class VpkConflictSnapshot
    {
        internal required IReadOnlyList<VpkConflictSnapshotItem> Items { get; init; }
    }

    internal sealed class VpkConflictSnapshotItem
    {
        internal required VpkAddon Addon { get; init; }
        internal required string VpkPath { get; init; }
        internal List<AddonNode> Entries { get; init; } = [];
        internal required int Priority { get; init; }
        internal required IReadOnlySet<string> IgnoredFiles { get; init; }
    }

    /// <summary>
    /// Reads the live node tree (enabled-in-hierarchy traversal, reference
    /// resolution, VPK paths, priorities, ignored files) into a snapshot.
    /// Must be called on the calling (scheduler) thread; do not call from a
    /// background scan.
    /// </summary>
    internal static VpkConflictSnapshot CreateSnapshot(IEnumerable<AddonNode> addons)
    {
        ArgumentNullException.ThrowIfNull(addons);

        var items = new List<VpkConflictSnapshotItem>();
        var itemIndexByAddon = new Dictionary<VpkAddon, int>();
        foreach (var addon in addons.SelectMany(addon => addon.GetAllNodesEnabledInHierarchy()))
        {
            AddonNode? actualAddon;
            if (addon is RefAddonNode refAddon)
            {
                actualAddon = refAddon.ActualSourceAddon;
            }
            else
            {
                actualAddon = addon;
            }
            if (actualAddon is VpkAddon { IsConflictCheckIgnored: false } actualVpkAddon)
            {
                if (actualVpkAddon.VpkFilePath is { } vpkPath)
                {
                    if (itemIndexByAddon.TryGetValue(actualVpkAddon, out var existingIndex))
                    {
                        var existingItem = items[existingIndex];
                        if (addon.PriorityInHierarchy == existingItem.Priority)
                        {
                            existingItem.Entries.Add(addon);
                        }
                        else if (addon.PriorityInHierarchy > existingItem.Priority)
                        {
                            items[existingIndex] = new VpkConflictSnapshotItem
                            {
                                Addon = existingItem.Addon,
                                VpkPath = existingItem.VpkPath,
                                Entries = [addon],
                                Priority = addon.PriorityInHierarchy,
                                IgnoredFiles = existingItem.IgnoredFiles,
                            };
                        }
                    }
                    else
                    {
                        itemIndexByAddon[actualVpkAddon] = items.Count;
                        items.Add(new VpkConflictSnapshotItem
                        {
                            Addon = actualVpkAddon,
                            VpkPath = vpkPath,
                            Entries = [addon],
                            Priority = addon.PriorityInHierarchy,
                            IgnoredFiles = actualVpkAddon.ConflictIgnoringFiles.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase),
                        });
                    }
                }
            }
        }

        return new VpkConflictSnapshot { Items = items };
    }

    /// <summary>
    /// Pure background scan over a snapshot: reads VPK file lists and computes
    /// conflicts. Touches no live node state.
    /// </summary>
    internal static Task<VpkAddonConflictResult> ScanConflictsAsync(VpkConflictSnapshot snapshot, VpkAddonConflictCheckSettings? settings = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        settings ??= VpkAddonConflictCheckSettings.Default;
        var vpkItems = snapshot.Items;

        return Task.Run(
            () =>
            {
                var priorityGroups = new Dictionary<int, (
                    Dictionary<string, VpkAddon> FirstAddonByFile,
                    Dictionary<string, HashSet<VpkAddon>> ConflictAddonsByFile,
                    Dictionary<VpkAddon, HashSet<string>> AddonToFiles)>();

                foreach (var vpkItem in vpkItems)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var vpkPath = vpkItem.VpkPath;
                    if (!File.Exists(vpkPath))
                    {
                        continue;
                    }

                    var vpkFiles = GetVpkFileList(vpkPath);
                    if (vpkFiles is null)
                    {
                        continue;
                    }

                    var addon = vpkItem.Addon;
                    var priority = vpkItem.Priority;
                    if (!priorityGroups.TryGetValue(priority, out var priorityGroup))
                    {
                        priorityGroup = (
                            new Dictionary<string, VpkAddon>(StringComparer.OrdinalIgnoreCase),
                            new Dictionary<string, HashSet<VpkAddon>>(StringComparer.OrdinalIgnoreCase),
                            new Dictionary<VpkAddon, HashSet<string>>());
                        priorityGroups[priority] = priorityGroup;
                    }
                    var (firstAddonByFile, conflictAddonsByFile, addonToFiles) = priorityGroup;

                    foreach (var file in vpkFiles)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (s_commonIgnoringVpkFiles.Contains(file) || vpkItem.IgnoredFiles.Contains(file) || settings.IgnoringFileSet.ShouldIgnore(file))
                        {
                            continue;
                        }

                        if (conflictAddonsByFile.TryGetValue(file, out var conflictSet))
                        {
                            if (conflictSet.Add(addon))
                            {
                                AddAddonFile(addonToFiles, addon, file);
                            }
                        }
                        else if (firstAddonByFile.TryGetValue(file, out var firstAddon))
                        {
                            if (firstAddon != addon)
                            {
                                conflictSet = [firstAddon, addon];
                                conflictAddonsByFile[file] = conflictSet;
                                AddAddonFile(addonToFiles, firstAddon, file);
                                AddAddonFile(addonToFiles, addon, file);
                            }
                        }
                        else
                        {
                            firstAddonByFile[file] = addon;
                        }
                    }
                }

                static void AddAddonFile(Dictionary<VpkAddon, HashSet<string>> addonToFiles, VpkAddon targetAddon, string file)
                {
                    if (!addonToFiles.TryGetValue(targetAddon, out var files))
                    {
                        files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        addonToFiles[targetAddon] = files;
                    }
                    files.Add(file);
                }

                var resultFileToAddons = new Dictionary<string, HashSet<VpkAddon>>(StringComparer.OrdinalIgnoreCase);
                var resultAddonToFiles = new Dictionary<VpkAddon, HashSet<string>>();

                foreach (var (_, conflictAddonsByFile, addonToFiles) in priorityGroups.Values)
                {
                    foreach (var (file, addons) in conflictAddonsByFile)
                    {
                        if (!resultFileToAddons.TryGetValue(file, out var resultAddons))
                        {
                            resultAddons = new HashSet<VpkAddon>();
                            resultFileToAddons[file] = resultAddons;
                        }
                        resultAddons.UnionWith(addons);
                    }
                    foreach (var (addon, files) in addonToFiles)
                    {
                        if (!resultAddonToFiles.TryGetValue(addon, out var resultFiles))
                        {
                            resultFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            resultAddonToFiles[addon] = resultFiles;
                        }
                        resultFiles.UnionWith(files);
                    }
                }

                return new VpkAddonConflictResult(
                    resultFileToAddons.ToDictionary(kvp => kvp.Key, kvp => (IEnumerable<VpkAddon>)kvp.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
                    resultAddonToFiles.Select(kvp => (kvp.Key, (IEnumerable<string>)kvp.Value.ToArray())).ToDictionary(),
                    vpkItems.Where(i => resultAddonToFiles.ContainsKey(i.Addon)).ToDictionary(i => i.Addon)
                );
            },
            cancellationToken
        );
    }

    public static Task<VpkAddonConflictResult> CheckVpkConflictsAsync(IEnumerable<AddonNode> addons, VpkAddonConflictCheckSettings? settings = null, CancellationToken cancellationToken = default)
    {
        // Snapshot on the calling thread, scan in the background.
        var snapshot = CreateSnapshot(addons);
        return ScanConflictsAsync(snapshot, settings, cancellationToken);
    }

}

public class VpkAddonConflictResult
{
    private readonly IReadOnlyDictionary<string, IEnumerable<VpkAddon>> _fileToAddons;
    private readonly IReadOnlyDictionary<VpkAddon, IEnumerable<string>> _addonToFiles;

    internal VpkAddonConflictResult(IReadOnlyDictionary<string, IEnumerable<VpkAddon>> fileToAddons, IReadOnlyDictionary<VpkAddon, IEnumerable<string>> addonToFiles,
        IReadOnlyDictionary<VpkAddon, AddonConflictUtils.VpkConflictSnapshotItem>? items = null)
    {
        _fileToAddons = fileToAddons;
        _addonToFiles = addonToFiles;
        _items = items ?? ImmutableDictionary<VpkAddon, AddonConflictUtils.VpkConflictSnapshotItem>.Empty;
    }

    private readonly IReadOnlyDictionary<VpkAddon, AddonConflictUtils.VpkConflictSnapshotItem> _items;

    public int GetEffectivePriority(VpkAddon addon) =>
        _items.TryGetValue(addon, out var item) ? item.Priority : addon.PriorityInHierarchy;

    public IReadOnlyList<AddonNode> GetEffectiveEntries(VpkAddon addon) =>
        _items.TryGetValue(addon, out var item) ? item.Entries.AsReadOnly() : [];

    public bool TryPrioritize(VpkAddon addon) => Resolve(addon, true);

    public bool TryDisable(VpkAddon addon) => Resolve(addon, false);

    private bool Resolve(VpkAddon addon, bool prioritize)
    {
        if (!addon.IsValid || addon.IsConflictCheckIgnored || !_items.TryGetValue(addon, out var item))
            return false;

        // Only change the tied highest entries. Lower references belong to other plans.
        var entries = item.Entries.Distinct().ToArray();
        if (entries.Length == 0 || entries.Any(node => !node.IsValid || !node.IsEnabledInHierarchy
            || node.PriorityInHierarchy != item.Priority
            || (node is RefAddonNode reference && reference.ActualSourceAddon != addon)))
            return false;

        // The same file may conflict in multiple priority groups. Move above
        // the highest opponent shown for any of this addon's conflict files.
        long delta = 0;
        if (prioritize)
        {
            int maxPriority = GetConflictingFiles(addon).SelectMany(GetConflictingAddons)
                .Max(GetEffectivePriority);
            delta = (long)maxPriority + 1 - item.Priority;
            if (maxPriority == int.MaxValue || entries.Any(node => node.Priority + delta > int.MaxValue))
                return false;
        }
        foreach (var entry in entries)
        {
            if (prioritize) entry.Priority = (int)(entry.Priority + delta);
            else entry.IsEnabled = false;
        }
        return true;
    }

    public bool HasConflict => _addonToFiles.Count > 0;

    public IEnumerable<VpkAddon> ConflictingAddons => _addonToFiles.Keys;

    public IEnumerable<string> ConflictingFiles => _fileToAddons.Keys;

    public IEnumerable<VpkAddon> GetConflictingAddons(string file)
    {
        ArgumentNullException.ThrowIfNull(file);

        if (_fileToAddons.TryGetValue(file, out var addons))
        {
            return addons;
        }

        return [];
    }

    public IEnumerable<string> GetConflictingFiles(VpkAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        if (_addonToFiles.TryGetValue(addon, out var files))
        {
            return files;
        }

        return [];
    }

    public IEnumerable<VpkAddon> GetConflictingAddons(VpkAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        IEnumerable<VpkAddon> GetRaw()
        {
            if (_addonToFiles.TryGetValue(addon, out var files))
            {
                foreach (var file in files)
                {
                    if (_fileToAddons.TryGetValue(file, out var addons))
                    {
                        foreach (var addon2 in addons)
                        {
                            if (addon2 != addon && GetEffectivePriority(addon2) == GetEffectivePriority(addon))
                            {
                                yield return addon2;
                            }
                        }
                    }
                }
            }
        }

        return GetRaw().Distinct();
    }

    public IEnumerable<string> GetConflictingFiles(VpkAddon addon1, VpkAddon addon2)
    {
        ArgumentNullException.ThrowIfNull(addon1);
        ArgumentNullException.ThrowIfNull(addon2);

        if (GetEffectivePriority(addon1) != GetEffectivePriority(addon2))
        {
            return [];
        }

        return GetConflictingFiles(addon1).Intersect(GetConflictingFiles(addon2), StringComparer.OrdinalIgnoreCase);
    }

    public IEnumerable<VpkAddon> GetConflictingAddons(VpkAddon addon, string file)
    {
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(file);

        var priority = GetEffectivePriority(addon);
        return GetConflictingAddons(file).Where(addon0 => addon0 != addon && GetEffectivePriority(addon0) == priority);
    }

    public IEnumerable<(VpkAddon Addon, IEnumerable<string> Files)> GetConflictingAddonsWithFiles(VpkAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        return GetConflictingAddons(addon).Select(addon0 => (addon0, (IEnumerable<string>)(GetConflictingFiles(addon0, addon).ToArray())));
    }

    public IEnumerable<(string File, IEnumerable<VpkAddon> Addons)> GetConflictingFilesWithAddons(VpkAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        return GetConflictingFiles(addon).Select(file => (file, (IEnumerable<VpkAddon>)(GetConflictingAddons(addon, file).ToArray())));
    }
}

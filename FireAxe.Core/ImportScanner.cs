using Newtonsoft.Json;
using Serilog;
using System;

namespace FireAxe;

// B1: Import scan/apply split. The scanner is the pure-data variant of the
// old AddonNodeFileFinder: it enumerates the disk against a snapshot of the
// existing tree and produces an ImportPlan, creating no groups and touching
// no live nodes, so it can run on a background thread. AddonRoot.ApplyImport
// replays the plan on the scheduler thread.

internal enum ImportPlanItemKind
{
    Local,
    Workshop,
}

internal sealed record ImportPlanItem(
    string SourcePath,
    string GroupRelativePath,
    ImportPlanItemKind Kind,
    ulong? PublishedFileId);

internal sealed class ImportPlan
{
    internal ImportPlan(AddonGroup? baseGroup, IReadOnlyList<ImportPlanItem> items)
    {
        BaseGroup = baseGroup;
        Items = items;
    }

    // Identity of the group the import is rooted at (null = the root itself).
    // Carried for the apply phase only; the scan never reads or mutates it.
    public AddonGroup? BaseGroup { get; }

    public IReadOnlyList<ImportPlanItem> Items { get; }
}

// Snapshot of one existing node, keyed by FileName in its parent container.
internal sealed class ExistingNodeSnapshot
{
    internal ExistingNodeSnapshot(bool isGroup, Dictionary<string, ExistingNodeSnapshot>? children)
    {
        IsGroup = isGroup;
        Children = children;
    }

    public bool IsGroup { get; }

    // Non-null only for groups.
    public Dictionary<string, ExistingNodeSnapshot>? Children { get; }
}

internal sealed class ImportScanSnapshot
{
    internal ImportScanSnapshot(
        string baseDirectoryPath,
        AddonGroup? baseGroup,
        Dictionary<string, ExistingNodeSnapshot> existingNodes)
    {
        BaseDirectoryPath = baseDirectoryPath;
        BaseGroup = baseGroup;
        ExistingNodes = existingNodes;
    }

    public string BaseDirectoryPath { get; }

    public AddonGroup? BaseGroup { get; }

    public Dictionary<string, ExistingNodeSnapshot> ExistingNodes { get; }
}

internal static class ImportScanner
{
    internal static bool IsVpk(string path)
        => string.Equals(Path.GetExtension(path), ".vpk", StringComparison.OrdinalIgnoreCase);

    // Reads the live tree; must be called on the scheduler (calling) thread.
    // The returned snapshot is plain data and safe to scan in the background.
    public static ImportScanSnapshot CreateSnapshot(AddonRoot addonRoot, AddonGroup? group)
    {
        string baseDirectoryPath = group?.FullFilePath ?? addonRoot.DirectoryPath;
        var existingNodes = SnapshotContainer(group is null ? addonRoot : group);
        return new ImportScanSnapshot(baseDirectoryPath, group, existingNodes);
    }

    // Pure disk enumeration against the snapshot; creates nothing.
    public static ImportPlan Scan(ImportScanSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var items = new List<ImportPlanItem>();
        ScanDirectory(snapshot.BaseDirectoryPath, snapshot.ExistingNodes, new List<string>(), items, cancellationToken);
        return new ImportPlan(snapshot.BaseGroup, items);
    }

    private static Dictionary<string, ExistingNodeSnapshot> SnapshotContainer(IAddonNodeContainer container, int depth = 0)
    {
        var dict = new Dictionary<string, ExistingNodeSnapshot>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var node in container.Nodes)
        {
            dict[node.FileName] = node is AddonGroup group
                ? new ExistingNodeSnapshot(true, depth < FileSystemUtils.MaxScanDepth ? SnapshotContainer(group, depth + 1) : null)
                : new ExistingNodeSnapshot(false, null);
        }
        return dict;
    }

    private static void ScanDirectory(
        string directoryPath,
        Dictionary<string, ExistingNodeSnapshot>? existingNodes,
        List<string> groupSegments,
        List<ImportPlanItem> items,
        CancellationToken cancellationToken)
    {
        var entries = FileSystemUtils.ReadDirectoryEntries(directoryPath, cancellationToken);
        if (entries is null) return;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string entryPath = entry.FullName;
            string entryName = entry.Name;
            ExistingNodeSnapshot? existingNode = null;
            bool nodeExists = existingNodes is not null
                && existingNodes.TryGetValue(entryName, out existingNode);

            if (entry is DirectoryInfo child)
            {
                if (entryName.Equals(AddonRoot.AddonRootDirectoryName, StringComparison.OrdinalIgnoreCase)
                    || !FileSystemUtils.ShouldScanChild(child, groupSegments.Count))
                    continue;

                if (nodeExists && existingNode is { IsGroup: false })
                {
                    // A known non-group node (e.g. a workshop addon) owns this
                    // directory; never descend into it.
                    continue;
                }

                if (!nodeExists && entry.Extension.Equals(".workshop", StringComparison.OrdinalIgnoreCase))
                {
                    string metaInfoFilePath = Path.Join(entryPath, WorkshopVpkAddon.MetaInfoFileName);
                    WorkshopVpkMetaInfo? metaInfo = null;
                    try
                    {
                        if (File.Exists(metaInfoFilePath))
                        {
                            metaInfo = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaInfoFilePath), WorkshopVpkAddon.s_metaInfoJsonSettings);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Exception occurred during reading workshop meta info file: {FilePath}", metaInfoFilePath);
                    }
                    if (metaInfo != null)
                    {
                        items.Add(new ImportPlanItem(
                            entryPath,
                            GroupRelativePath(groupSegments),
                            ImportPlanItemKind.Workshop,
                            metaInfo.PublishedFileId));
                        continue;
                    }
                    // No usable meta info: fall through and descend, as before.
                }

                groupSegments.Add(entryName);
                ScanDirectory(entryPath, existingNode?.Children, groupSegments, items, cancellationToken);
                groupSegments.RemoveAt(groupSegments.Count - 1);
            }
            else
            {
                if (nodeExists)
                {
                    continue;
                }
                if (IsVpk(entryPath))
                {
                    items.Add(new ImportPlanItem(
                        entryPath,
                        GroupRelativePath(groupSegments),
                        ImportPlanItemKind.Local,
                        null));
                }
            }
        }
    }

    private static string GroupRelativePath(List<string> groupSegments)
        => string.Join(Path.DirectorySeparatorChar, groupSegments);
}

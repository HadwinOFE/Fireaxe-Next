using Serilog;

namespace FireAxe;

public sealed class WorkshopDependencyPlan
{
    public sealed class Entry(WorkshopDependency item, WorkshopVpkAddon[] matches, bool converted)
    {
        public WorkshopDependency Item { get; } = item;
        public IReadOnlyList<WorkshopVpkAddon> Matches { get; } = matches;
        public bool Converted { get; } = converted;
        public WorkshopVpkAddon? Existing { get; set; } = matches.FirstOrDefault();
        public bool Selected { get; set; } = item.Available;
        public bool NeedsCheck => Existing is not { IsValid: true } || Existing.PublishedFileId != Item.Id
            || (Existing.DownloadItem is null && (!File.Exists(Existing.VpkFilePath)
                || Existing.Problems.OfType<AddonDownloadRequiredProblem>().Any()));
    }

    private readonly AddonRoot _root;
    private readonly AddonGroup? _parent;
    private readonly WorkshopVpkAddon? _target;
    private readonly ulong? _originalId;
    public IReadOnlyList<Entry> Entries { get; }

    public WorkshopDependencyPlan(WorkshopDependencies dependencies, AddonRoot root, AddonGroup? parent, WorkshopVpkAddon? target)
    {
        _root = root;
        _parent = parent;
        _target = target;
        _originalId = target?.PublishedFileId;
        var nodes = root.GetDescendants().ToArray();
        var workshop = nodes.OfType<WorkshopVpkAddon>().Where(node => node != target).ToLookup(node => node.PublishedFileId);
        var local = nodes.OfType<LocalVpkAddon>().Select(node => node.FormerPublishedFileId).ToHashSet();
        Entries = dependencies.Items.Select((item, index) => new Entry(item,
            index == 0 && target is not null ? [target] : workshop[item.Id].ToArray(),
            local.Contains(item.Id))).ToArray();
    }

    // Revalidate the whole selection before changing the tree. No awaits between
    // validation, creation and wiring references on the root's owning thread.
    public WorkshopVpkAddon? Apply(string? groupName, bool link)
    {
        if (!_root.IsValid || (_parent is not null && (!_parent.IsValid || _parent.Root != _root))
            || (_target is not null && (!_target.IsValid || _target.Root != _root || _target.Group != _parent
                || _target.PublishedFileId != _originalId))) return null;

        var selected = Entries.Where(entry => entry.Selected && entry.Item.Available).ToArray();
        if (selected.Length == 0 || selected[0] != Entries[0]) return null;
        var current = _root.GetDescendants().OfType<WorkshopVpkAddon>().Where(node => node != _target).ToLookup(node => node.PublishedFileId);
        foreach (var entry in selected)
        {
            if (entry.Existing is { } existing)
            {
                if (!existing.IsValid || !entry.Matches.Contains(existing)
                    || (existing != _target && !current[entry.Item.Id].Contains(existing))) return null;
            }
            else if (entry.Matches.Count != 0 || current.Contains(entry.Item.Id)) return null;
        }

        WorkshopVpkAddon? main = null;
        List<(WorkshopVpkAddon Node, ulong Id)> missing = [];
        using (_root.BlockAutoCheck())
        {
            var parent = _parent;
            if (!string.IsNullOrWhiteSpace(groupName) && selected.Any(entry => entry.Existing is null))
            {
                parent = AddonNode.Create<AddonGroup>(_root, parent);
                parent.Name = parent.Parent.GetUniqueChildName(groupName.Trim());
            }

            foreach (var entry in selected)
            {
                var item = entry.Item;
                bool check = entry.NeedsCheck;
                var node = entry.Existing;
                if (node is null)
                {
                    node = AddonNode.Create<WorkshopVpkAddon>(_root, parent);
                    string title = item.Details!.Title;
                    node.Name = node.Parent.GetUniqueChildName(string.IsNullOrWhiteSpace(title) ? item.Id.ToString() : title);
                }
                node.PublishedFileId = item.Id;
                if (main is null) main = node;
                else if (link) main.AddDependentAddon(node.Id);
                if (check) missing.Add((node, item.Id));
            }
            if (link) main!.CheckDependencies();
        }

        foreach (var (node, id) in missing) _ = QueueMissingAsync(node, id);
        return main;
    }

    private static async Task QueueMissingAsync(WorkshopVpkAddon node, ulong id)
    {
        try { await node.DownloadMissingAsync(id); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error(ex, "Could not queue workshop file {Id}.", id); }
    }
}

namespace FireAxe;

/// <summary>A one-shot undo record for a recursive operation in one open library.</summary>
public sealed class RecursiveEnableChange
{
    private sealed record Snapshot(AddonNode Node, Guid Id, AddonGroup? Parent,
        AddonGroupEnableStrategy? Strategy, long Revision);

    private readonly AddonRoot _root;
    private readonly List<Snapshot[]> _changes = [];

    public bool Enabled { get; }
    public int ChangedCount { get; private set; }
    public bool ProtectedGroups { get; private set; }

    private RecursiveEnableChange(AddonRoot root, bool enabled)
    {
        _root = root;
        Enabled = enabled;
    }

    public static RecursiveEnableChange Apply(AddonRoot root, IEnumerable<AddonNode> selection,
        bool enabled, bool groupsOnly)
    {
        root.ThrowIfInvalid();
        var result = new RecursiveEnableChange(root, enabled);
        var selected = selection.Where(n => n.IsValid && n.Root == root && (!groupsOnly || n is AddonGroup))
            .ToHashSet();

        // Flattened search can select both an ancestor and a descendant.
        // Traverse the top-level selections only, respecting strategy boundaries.
        foreach (var start in selected)
        {
            if (start.GetAncestors().OfType<AddonNode>().Any(selected.Contains)) continue;
            using var walk = start.GetSelfAndDescendantsEnumeratorByDfsPreorder();
            while (walk.MoveNext())
            {
                var node = walk.Current;
                if (groupsOnly && node is not AddonGroup) continue;
                if (IsExclusive(node as AddonGroup))
                {
                    // Switch the group as a unit; never pick a different variant.
                    walk.SkipDescendantsOfCurrent();
                    result.ProtectedGroups = true;
                }

                // An All parent controls its direct children's switches. They
                // are handled together when the parent is visited.
                if (node.Group?.EnableStrategy == AddonGroupEnableStrategy.All)
                {
                    if (node == start && node.IsEnabled != enabled)
                        result.ProtectedGroups = true;
                    continue;
                }
                if (node.IsEnabled == enabled)
                {
                    if (node is AddonGroup { EnableStrategy: AddonGroupEnableStrategy.All } group
                        && group.Children.Any(child => child.IsEnabled != enabled))
                        result.ProtectedGroups = true;
                    continue;
                }

                // Enabling a single selection must not disable an unselected
                // sibling or pick a winner based on selection order.
                if (enabled && IsExclusive(node.Group) &&
                    node.Group!.Children.Any(other => other != node && (other.IsEnabled || selected.Contains(other))))
                {
                    result.ProtectedGroups = true;
                    walk.SkipDescendantsOfCurrent();
                    continue;
                }

                var linked = LinkedSwitches(node).ToArray();
                if (linked.Any(n => n.IsEnabled != node.IsEnabled || (groupsOnly && n is not AddonGroup)))
                {
                    // A mixed All group cannot be toggled without overwriting
                    // a mod or losing an inconsistent pre-existing selection.
                    result.ProtectedGroups = true;
                    continue;
                }

                node.IsEnabled = enabled;
                result._changes.Add(linked.Select(n => new Snapshot(n, n.Id, n.Group,
                    (n as AddonGroup)?.EnableStrategy, n.EnableRevision)).ToArray());
                result.ChangedCount += linked.Length;
            }
        }
        return result;
    }

    private static bool IsExclusive(AddonGroup? group)
        => group?.EnableStrategy is AddonGroupEnableStrategy.Single or AddonGroupEnableStrategy.SingleRandom;

    // Follow only links that AddonGroup.OnIsEnabledChanged actually propagates.
    private static IEnumerable<AddonNode> LinkedSwitches(AddonNode first)
    {
        if (first is not AddonGroup { EnableStrategy: AddonGroupEnableStrategy.All })
        {
            yield return first;
            yield break;
        }
        using var walk = first.GetSelfAndDescendantsEnumeratorByDfsPreorder();
        while (walk.MoveNext())
        {
            var node = walk.Current;
            yield return node;
            if (node is not AddonGroup { EnableStrategy: AddonGroupEnableStrategy.All })
                walk.SkipDescendantsOfCurrent();
        }
    }

    public int Undo()
    {
        if (!_root.IsValid) return 0;
        int restored = 0;
        foreach (var linked in _changes)
        {
            var first = linked[0].Node;
            if (linked.Any(s => !s.Node.IsValid || !_root.TryGetNodeById(s.Id, out var node)
                || node != s.Node || node.Group != s.Parent || node.EnableRevision != s.Revision
                || (node as AddonGroup)?.EnableStrategy != s.Strategy))
                continue;

            // Never touch newly linked children or replace a newer exclusive choice.
            if (first.Group?.EnableStrategy == AddonGroupEnableStrategy.All ||
                (!Enabled && IsExclusive(first.Group) && first.Group!.Children.Any(n => n.IsEnabled)) ||
                LinkedSwitches(first).Count() != linked.Length)
                continue;

            first.IsEnabled = !Enabled;
            restored += linked.Length;
        }
        _changes.Clear();
        return restored;
    }
}

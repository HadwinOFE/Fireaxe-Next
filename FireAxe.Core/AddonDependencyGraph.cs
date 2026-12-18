using System.Collections.Immutable;

namespace FireAxe;

public enum DependencyUnlinkMode { DirectOnly, DisableRefSyncAndRemove, RemoveFromSource }

public sealed class AddonDependencyGraph
{
    public sealed record Edge(AddonNode Dependent, Guid DependencyId, AddonNode? Dependency, AddonNode? SyncSourceAddon)
    {
        public bool IsSyncedFromSource => SyncSourceAddon != null;
    }

    private readonly Dictionary<Guid, AddonNode> _nodes;
    private readonly ILookup<Guid, Edge> _forward;
    private readonly ILookup<Guid, Edge> _reverse;
    private readonly HashSet<Guid> _active = [];
    private readonly HashSet<Guid> _enabled;

    private AddonDependencyGraph(AddonRoot root)
    {
        _nodes = root.GetDescendants().Where(Available).ToDictionary(n => n.Id);
        var edges = _nodes.Values.SelectMany(n => n.DependentAddonIds.Select(id =>
            new Edge(n, id, _nodes.GetValueOrDefault(id), SyncSource(n, id)))).ToArray();
        _forward = edges.ToLookup(e => e.Dependent.Id);
        _reverse = edges.OrderByDescending(e => e.Dependent.IsEnabledInHierarchy)
            .ThenByDescending(e => e.Dependent.IsEnabled).ThenBy(e => e.Dependent.Name)
            .ToLookup(e => e.DependencyId);
        _enabled = _nodes.Values.Where(n => n.IsEnabledInHierarchy).Select(n => n.Id).ToHashSet();
        var blocked = _nodes.Values.Where(n => n.Group?.IsEnabledInHierarchy == false).Select(n => n.Id).ToHashSet();
        if (!root.IsAutoEnableDependenciesOnCheck) return;

        // A check turns on the dependency itself, never its parent group.
        var queue = new Queue<Guid>(_enabled);
        while (queue.TryDequeue(out var id))
        {
            if (!_active.Add(id)) continue;
            foreach (var edge in Dependencies(id))
                if (edge.Dependency != null && !blocked.Contains(edge.DependencyId))
                    queue.Enqueue(edge.DependencyId);
        }
    }

    private static bool Available(AddonNode n) => n.IsValid && !n.IsPendingDeletion;

    public static AddonNode? SyncSource(AddonNode node, Guid id) =>
        node is RefAddonNode { IsDependenciesSyncEnabled: true, ActualSourceAddon: { } source }
        && source.ContainsDependentAddon(id) ? source : null;

    public static AddonDependencyGraph Build(AddonRoot root) => new(root);
    public IEnumerable<Edge> Dependencies(Guid id) => _forward[id];
    public IEnumerable<Edge> Dependents(Guid id) => _reverse[id];
    public AddonNode? Node(Guid id) => _nodes.GetValueOrDefault(id);
    public bool IsActive(Edge edge) => edge.Dependency != null && _active.Contains(edge.Dependent.Id);
    public IEnumerable<Guid> Roots(bool reverse) => (reverse ? _reverse : _forward).Select(g => g.Key);

    public IEnumerable<AddonNode> ActiveEnablingChain(Guid target)
    {
        if (!_nodes.ContainsKey(target)) yield break;
        var visited = new HashSet<Guid> { target };
        var queue = new Queue<Guid>();
        queue.Enqueue(target);
        while (queue.TryDequeue(out var id))
        {
            foreach (var edge in Dependents(id))
            {
                var upstream = edge.Dependent.Id;
                if (!_active.Contains(upstream) || !visited.Add(upstream)) continue;
                if (_enabled.Contains(upstream)) yield return edge.Dependent;
                queue.Enqueue(upstream);
            }
        }
    }

    public sealed class Branch
    {
        private readonly Lazy<Branch[]> _children;
        public Guid Id { get; }
        public Edge? Link { get; }
        public bool IsCycle { get; }
        public IReadOnlyList<Branch> Children => _children.Value;

        internal Branch(AddonDependencyGraph graph, Guid id, bool reverse, Edge? link, ImmutableHashSet<Guid> path)
        {
            Id = id;
            Link = link;
            IsCycle = path.Contains(id);
            _children = new(() =>
            {
                if (IsCycle) return [];
                var next = path.Add(id);
                return (reverse ? graph.Dependents(id) : graph.Dependencies(id))
                    .Select(e => new Branch(graph, reverse ? e.Dependent.Id : e.DependencyId, reverse, e, next))
                    .ToArray();
            });
        }
    }

    public Branch Tree(Guid id, bool reverse) => new(this, id, reverse, null, []);

    public static void UnlinkDependency(AddonNode dependent, Guid dependencyId, DependencyUnlinkMode mode)
    {
        if (!Available(dependent) || !dependent.ContainsDependentAddon(dependencyId)) return;
        var source = SyncSource(dependent, dependencyId);
        if (source != null && mode == DependencyUnlinkMode.DirectOnly) return;
        if (mode == DependencyUnlinkMode.DisableRefSyncAndRemove && dependent is RefAddonNode reference)
            reference.IsDependenciesSyncEnabled = false;

        var owner = mode == DependencyUnlinkMode.RemoveFromSource ? source : dependent;
        if (owner == null || !Available(owner)) return;
        owner.RemoveDependentAddon(dependencyId);
        owner.CheckDependencies();
        foreach (var item in owner.Root.GetDescendants().OfType<RefAddonNode>())
        {
            if (!Available(item) || !item.IsDependenciesSyncEnabled || item.ActualSourceAddon != owner) continue;
            item.CheckDependenciesSync();
            item.CheckDependencies();
        }
    }

    public static IReadOnlyList<Edge> FindDanglingDependencies(AddonRoot root) =>
        Build(root)._forward.SelectMany(group => group).Where(e => e.Dependency == null).ToArray();

    public static (int Links, int Nodes) CleanupDanglingDependencies(AddonRoot root)
    {
        var links = FindDanglingDependencies(root);
        var nodes = links.Select(e => e.Dependent).Distinct().ToArray();
        foreach (var edge in links)
            edge.Dependent.RemoveDependentAddon(edge.DependencyId);
        foreach (var node in nodes)
        {
            if (node is RefAddonNode { IsDependenciesSyncEnabled: true, ActualSourceAddon: { } source } reference
                && Available(source)) reference.CheckDependenciesSync();
            node.CheckDependencies();
        }
        return (links.Count, nodes.Length);
    }
}

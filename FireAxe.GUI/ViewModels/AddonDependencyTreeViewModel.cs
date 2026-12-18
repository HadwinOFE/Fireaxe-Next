using System;
using System.Collections.Generic;
using System.Linq;
using FireAxe.Resources;
using ReactiveUI;
using Graph = FireAxe.AddonDependencyGraph;

namespace FireAxe.ViewModels;

public sealed class AddonDependencyTreeViewModel : ViewModelBase
{
    private Graph _graph;
    private int _direction;
    private int _filter;
    private string? _search;
    private IReadOnlyList<Row> _rows = [];

    public AddonDependencyTreeViewModel(AddonRoot root)
    {
        Root = root;
        _graph = Graph.Build(root);
        Apply();
    }

    public AddonRoot Root { get; }
    public AddonNode? FocusAddon { get; private set; }
    public bool HasFocus => FocusAddon != null;
    public string FocusText => string.Format(Texts.DependencyFocus, FocusAddon?.Name);
    public int MissingCount { get; private set; }
    public bool CanClean => MissingCount > 0;
    public IReadOnlyList<Row> Rows => _rows;
    public bool IsEmpty => Rows.Count == 0;
    public bool HasSearch => !string.IsNullOrEmpty(Search);
    public bool HasActiveFilterOrSearch => Filter != 0 || !string.IsNullOrWhiteSpace(Search);
    public string Summary => string.Format(Texts.DependencySummary, Rows.Count, MissingCount);
    public void ClearSearch() => Search = string.Empty;

    public int Direction
    {
        get => _direction;
        set
        {
            if (_direction == value) return;
            this.RaiseAndSetIfChanged(ref _direction, value);
            Apply();
        }
    }
    public int Filter
    {
        get => _filter;
        set
        {
            if (_filter == value) return;
            this.RaiseAndSetIfChanged(ref _filter, value);
            Apply();
        }
    }
    public string? Search
    {
        get => _search;
        set
        {
            if (_search == value) return;
            this.RaiseAndSetIfChanged(ref _search, value);
            Apply();
        }
    }

    public void Focus(AddonNode? addon)
    {
        FocusAddon = addon;
        this.RaiseAndSetIfChanged(ref _search, null, nameof(Search));
        this.RaiseAndSetIfChanged(ref _filter, 0, nameof(Filter));
        this.RaiseAndSetIfChanged(ref _direction, 0, nameof(Direction));
        Refresh();
    }

    public void ClearFocus() => Focus(null);

    public void Refresh()
    {
        if (!Root.IsValid) return;
        _graph = Graph.Build(Root);
        if (FocusAddon != null && _graph.Node(FocusAddon.Id) != FocusAddon) FocusAddon = null;
        Apply();
    }

    internal static string Status(AddonNode? node, bool sync)
    {
        var state = node == null ? Texts.DependencyMissing : node.IsEnabledInHierarchy ? Texts.DependencyOn :
            node.IsEnabled ? Texts.DependencyBlocked : Texts.DependencyOff;
        return sync ? state + " · " + Texts.DependencySync : state;
    }

    internal static string NameOf(AddonNode? node, Guid id) =>
        node?.Name ?? $"{Texts.DependencyMissing} {id.ToString("N")[..8]}";

    private void Apply()
    {
        var graph = _graph;
        bool reverse = Direction == 0;
        var ids = graph.Roots(true).Concat(graph.Roots(false)).Distinct().ToArray();
        MissingCount = ids.Where(id => graph.Node(id) == null).Sum(id => graph.Dependents(id).Count());
        this.RaisePropertyChanged(nameof(MissingCount));
        this.RaisePropertyChanged(nameof(FocusAddon));
        this.RaisePropertyChanged(nameof(CanClean));
        this.RaisePropertyChanged(nameof(FocusText));
        this.RaisePropertyChanged(nameof(HasFocus));

        IEnumerable<Guid> Adjacent(Guid id, bool backwards) => backwards
            ? graph.Dependents(id).Select(e => e.Dependent.Id)
            : graph.Dependencies(id).Select(e => e.DependencyId);

        // Peel valid leaves. The remaining paths reach either a cycle or a missing node.
        HashSet<Guid>? keep = null;
        if (Filter == 2)
        {
            var counts = ids.ToDictionary(id => id, id => Adjacent(id, reverse).Count());
            var leaves = new Queue<Guid>(ids.Where(id => counts[id] == 0 && graph.Node(id) != null));
            keep = ids.ToHashSet();
            while (leaves.TryDequeue(out var id))
            {
                keep.Remove(id);
                foreach (var parent in Adjacent(id, !reverse))
                    if (--counts[parent] == 0 && graph.Node(parent) != null) leaves.Enqueue(parent);
            }
        }

        var query = Search?.Trim();
        HashSet<Guid>? matches = null;
        if (!string.IsNullOrEmpty(query))
        {
            matches = ids.Where(id => (graph.Node(id) is { IsValid: true } node ? node.NodePath : NameOf(null, id))
                .Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToHashSet();
            if (FocusAddon is { IsValid: true } && FocusAddon.NodePath.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                matches.Add(FocusAddon.Id);
            var queue = new Queue<Guid>(matches);
            while (queue.TryDequeue(out var id))
                foreach (var parent in Adjacent(id, !reverse))
                    if (matches.Add(parent)) queue.Enqueue(parent);
        }

        bool active = Filter == 1;
        bool Include(Graph.Branch b) => (!active || b.Link == null || graph.IsActive(b.Link))
            && (keep == null || keep.Contains(b.Id)) && (matches == null || matches.Contains(b.Id));
        int Score(Guid id) => (reverse ? graph.Dependents(id) : graph.Dependencies(id)).Count(graph.IsActive);
        IEnumerable<Guid> roots = FocusAddon == null ? graph.Roots(reverse) : [FocusAddon.Id];
        // Missing reverse roots need the full chain of users, even when those users have no issues.
        bool MissingChild(Graph.Branch child) => matches == null || matches.Contains(child.Id);
        _rows = roots.Where(id => !active || Score(id) > 0)
            .OrderByDescending(Score).ThenByDescending(id => Adjacent(id, reverse).Count())
            .Select(id => graph.Tree(id, reverse)).Where(Include)
            .Select(b => new Row(this, graph, b, HasFocus ? 2 : 0,
                reverse && graph.Node(b.Id) == null ? MissingChild : Include)).ToArray();
        this.RaisePropertyChanged(nameof(Rows));
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(HasSearch));
        this.RaisePropertyChanged(nameof(HasActiveFilterOrSearch));
        this.RaisePropertyChanged(nameof(Summary));
    }

    public sealed class Row
    {
        private readonly AddonDependencyTreeViewModel _owner;
        private readonly Lazy<Row[]> _children;
        public IReadOnlyList<Row> Children => _children.Value;
        public Graph.Edge? Link { get; }
        public AddonNode? Addon { get; }
        public bool HasAddon => Addon != null;
        public bool HasLink => Link != null;
        public bool Expanded { get; set; }
        public string Name { get; }
        private AddonNodeSimpleViewModel? _preview;
        public AddonNodeSimpleViewModel? Preview => Addon == null ? null : _preview ??= new(Addon);
        public string? PathText { get; }
        public bool HasPathText => !string.IsNullOrEmpty(PathText);
        public int ChildCount => Children.Count;
        public bool HasChildren => ChildCount > 0;
        public bool IsMissing => Addon == null;
        public bool IsEnabledState => Addon is { IsEnabledInHierarchy: true };
        public bool IsBlockedState => Addon is { IsEnabledInHierarchy: false, IsEnabled: true };
        public bool IsDisabledState => Addon is { IsEnabled: false };
        public bool IsSyncedFromSource => Link?.IsSyncedFromSource == true;
        public bool IsCycle { get; }
        public string ToggleText => Addon?.IsEnabled == true ? Texts.Disable : Texts.Enable;
        public string? Hint => Link == null ? null : string.Format(Texts.DependencyEdge,
            Link.Dependent.Name, NameOf(Link.Dependency, Link.DependencyId));

        internal Row(AddonDependencyTreeViewModel owner, Graph graph, Graph.Branch branch, int depth,
            Func<Graph.Branch, bool> include)
        {
            _owner = owner;
            Link = branch.Link;
            Addon = graph.Node(branch.Id);
            Name = Addon?.Name ?? Texts.DependencyMissing;
            PathText = Addon == null ? $"ID: {branch.Id.ToString("N")[..8]}" : Addon.Group?.NodePath;
            IsCycle = branch.IsCycle;
            Expanded = depth > 0 && !branch.IsCycle;
            _children = new(() => branch.Children.Where(include)
                .Select(b => new Row(owner, graph, b, depth - 1, include)).ToArray());
        }

        public void Jump()
        {
            if (Addon is { IsValid: true }) MessageBus.Current.SendMessage(new AddonNodeJumpMessage(Addon));
        }

        public void Toggle()
        {
            if (Addon is { IsValid: true, IsPendingDeletion: false }) Addon.IsEnabled = !Addon.IsEnabled;
            _owner.Refresh();
        }
    }
}

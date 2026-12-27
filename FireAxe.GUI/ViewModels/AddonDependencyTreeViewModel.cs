using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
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
    private int _rootCount;
    private HashSet<Guid>? _matches;
    private HashSet<Guid>? _issues;
    private readonly Dictionary<Guid, ChildCounts> _counts = [];
    private readonly record struct ChildCounts(int Visible, int BeforeIssueFilter, int Active, int Total);
    private bool Reverse => Direction == 0;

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
    public ObservableCollection<DependencyTreeRow> VisibleRows { get; private set; } = [];
    public bool IsEmpty => VisibleRows.Count == 0;
    public bool HasSearch => !string.IsNullOrEmpty(Search);
    public bool HasActiveFilterOrSearch => Filter != 0 || !string.IsNullOrWhiteSpace(Search);
    public string Summary => string.Format(Texts.DependencySummary, _rootCount, MissingCount);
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

    private void UpdateSummary()
    {
        MissingCount = _graph.Roots(true).Where(id => _graph.Node(id) == null).Sum(id => _graph.Dependents(id).Count());
        this.RaisePropertyChanged(nameof(MissingCount));
        this.RaisePropertyChanged(nameof(CanClean));
        this.RaisePropertyChanged(nameof(Summary));
    }

    private IEnumerable<Graph.Edge> Edges(Guid id) => Reverse ? _graph.Dependents(id) : _graph.Dependencies(id);
    private Guid ChildId(Graph.Edge edge) => Reverse ? edge.Dependent.Id : edge.DependencyId;
    private bool Matches(Guid id) => _matches == null || _matches.Contains(id);
    private IEnumerable<Guid> Roots => FocusAddon == null ? _graph.Roots(Reverse) : [FocusAddon.Id];
    private bool Include(Guid child, bool active) => (Filter != 1 || active) && Matches(child);
    private bool PassesIssueFilter(Guid id) => _issues == null || _issues.Contains(id);

    private void Apply()
    {
        var graph = _graph;
        bool reverse = Reverse;
        var query = Search?.Trim();
        var ids = Filter == 2 || !string.IsNullOrEmpty(query)
            ? graph.Roots(true).Concat(graph.Roots(false)).Distinct().ToArray() : [];
        this.RaisePropertyChanged(nameof(FocusAddon));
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

        // Count once per node without copying any edges or materializing child rows.
        // Reverse missing roots retain the full chain of users in the issues view.
        _matches = matches;
        _issues = keep;
        _counts.Clear();
        foreach (var id in graph.Roots(reverse))
        {
            int visible = 0, beforeIssueFilter = 0, active = 0, total = 0;
            foreach (var edge in Edges(id))
            {
                total++;
                bool isActive = graph.IsActive(edge);
                if (isActive) active++;
                var child = ChildId(edge);
                if (!Include(child, isActive)) continue;
                beforeIssueFilter++;
                if (PassesIssueFilter(child)) visible++;
            }
            _counts[id] = new(visible, beforeIssueFilter, active, total);
        }

        var roots = Roots.Where(id => Matches(id) && PassesIssueFilter(id))
            .Select(id => (Id: id, Counts: _counts.GetValueOrDefault(id)))
            .Where(item => Filter != 1 || item.Counts.Active > 0)
            .OrderByDescending(item => item.Counts.Active).ThenByDescending(item => item.Counts.Total)
            .Select(item => new DependencyTreeRow(this, item.Id));
        VisibleRows = new(HasFocus ? roots.SelectMany(FocusedRows) : roots);
        _rootCount = HasFocus ? Math.Min(1, VisibleRows.Count) : VisibleRows.Count;
        UpdateSummary();
        this.RaisePropertyChanged(nameof(VisibleRows));
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(HasSearch));
        this.RaisePropertyChanged(nameof(HasActiveFilterOrSearch));
    }

    // Populate the two initial levels in display order, without repeatedly shifting siblings.
    private IEnumerable<DependencyTreeRow> FocusedRows(DependencyTreeRow row)
    {
        yield return row;
        if (row.Depth >= 2 || !row.CanExpand) yield break;
        row.SetExpanded(true);
        foreach (var child in CreateChildren(row))
            foreach (var visible in FocusedRows(child))
                yield return visible;
    }

    private IEnumerable<DependencyTreeRow> CreateChildren(DependencyTreeRow row)
    {
        foreach (var edge in Edges(row.Id))
        {
            var child = ChildId(edge);
            if (Include(child, _graph.IsActive(edge)) && (row.InMissingChain || PassesIssueFilter(child)))
                yield return new DependencyTreeRow(this, child, row, edge);
        }
    }

    public void ToggleExpand(DependencyTreeRow row) => row.IsExpanded = !row.IsExpanded;

    public void Expand(DependencyTreeRow row)
    {
        if (!row.CanExpand || row.IsExpanded) return;
        int index = VisibleRows.IndexOf(row);
        if (index < 0) return;
        row.SetExpanded(true);
        foreach (var child in CreateChildren(row))
            VisibleRows.Insert(++index, child);
    }

    public void Collapse(DependencyTreeRow row)
    {
        if (!row.IsExpanded) return;
        int index = VisibleRows.IndexOf(row);
        if (index < 0) return;
        row.SetExpanded(false);
        int end = index + 1;
        while (end < VisibleRows.Count && VisibleRows[end].Depth > row.Depth)
            end++;
        while (--end > index)
            VisibleRows.RemoveAt(end);
    }

    private bool ActiveLinksChanged(Graph previous)
    {
        // A toggle can change enabled state without changing the active chain.
        // Only inspect branches reachable in the current focus and search.
        var visited = new HashSet<Guid>();
        var pending = new Queue<Guid>(Roots.Where(Matches));
        while (pending.TryDequeue(out var id))
        {
            if (!visited.Add(id)) continue;
            var edges = Edges(id);
            if ((!HasFocus || FocusAddon?.Id == id) && edges.Any(_graph.IsActive) != edges.Any(previous.IsActive))
                return true;
            foreach (var edge in edges)
            {
                var child = ChildId(edge);
                if (!Matches(child)) continue;
                if (_graph.IsActive(edge) != previous.IsActive(edge)) return true;
                if (HasFocus && _graph.IsActive(edge)) pending.Enqueue(child);
            }
        }
        return false;
    }

    private void RefreshStates()
    {
        if (!Root.IsValid) return;
        var previous = _graph;
        _graph = Graph.Build(Root);
        if (Filter == 1 && ActiveLinksChanged(previous))
        {
            Apply();
            return;
        }
        UpdateSummary();
        foreach (var row in VisibleRows)
            row.RefreshState();
    }

    public sealed class DependencyTreeRow : ViewModelBase
    {
        private readonly AddonDependencyTreeViewModel _owner;
        private AddonNodeSimpleViewModel? _preview;
        private bool _isExpanded;

        internal Guid Id { get; }
        internal bool InMissingChain { get; }
        internal bool AreChildrenCreated { get; private set; }
        public DependencyTreeRow? Parent { get; }
        public int Depth { get; }
        public Thickness IndentMargin => new(Depth * 22, 0, 0, 0);
        public bool ShowGuide => Depth > 0;
        public Graph.Edge? Link { get; }
        public AddonNode? Addon { get; }
        public bool HasAddon => Addon != null;
        public bool HasLink => Link != null;
        public string Name { get; }
        public AddonNodeSimpleViewModel? Preview => Addon == null ? null : _preview ??= new CompactAddonPreviewViewModel(Addon);
        public string? PathText { get; }
        public bool HasPathText => !string.IsNullOrEmpty(PathText);
        public int ChildCount { get; }
        public bool HasChildren => ChildCount > 0;
        public bool CanExpand => HasChildren && !IsCycle;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (value) _owner.Expand(this);
                else _owner.Collapse(this);
            }
        }
        public bool IsMissing => Addon == null;
        public bool IsEnabledState => Addon is { IsEnabledInHierarchy: true };
        public bool IsBlockedState => Addon is { IsEnabledInHierarchy: false, IsEnabled: true };
        public bool IsDisabledState => Addon is { IsEnabled: false };
        public bool IsSyncedFromSource => Link?.IsSyncedFromSource == true;
        public bool IsCycle { get; }
        public string StatusText => Status(Addon, false);
        public string ToggleText => Addon?.IsEnabled == true ? Texts.Disable : Texts.Enable;
        public string? Hint => Link == null ? null : string.Format(Texts.DependencyEdge,
            Link.Dependent.Name, NameOf(Link.Dependency, Link.DependencyId));

        internal DependencyTreeRow(AddonDependencyTreeViewModel owner, Guid id, DependencyTreeRow? parent = null, Graph.Edge? link = null)
        {
            _owner = owner;
            Id = id;
            Parent = parent;
            Link = link;
            Addon = owner._graph.Node(id);
            Name = Addon?.Name ?? Texts.DependencyMissing;
            PathText = Addon == null ? $"ID: {id.ToString("N")[..8]}" : Addon.Group?.NodePath;
            InMissingChain = parent?.InMissingChain ?? (IsMissing && owner.Reverse);
            if (parent != null)
            {
                parent.AreChildrenCreated = true;
                Depth = parent.Depth + 1;
                for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
                {
                    if (ancestor.Id != id) continue;
                    IsCycle = true;
                    break;
                }
            }
            if (!IsCycle && owner._counts.TryGetValue(id, out var counts))
                ChildCount = InMissingChain ? counts.BeforeIssueFilter : counts.Visible;
        }

        internal void SetExpanded(bool value) =>
            this.RaiseAndSetIfChanged(ref _isExpanded, value, nameof(IsExpanded));

        internal void RefreshState()
        {
            this.RaisePropertyChanged(nameof(IsEnabledState));
            this.RaisePropertyChanged(nameof(IsBlockedState));
            this.RaisePropertyChanged(nameof(IsDisabledState));
            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(ToggleText));
        }

        public void Jump()
        {
            if (Addon is { IsValid: true }) MessageBus.Current.SendMessage(new AddonNodeJumpMessage(Addon));
        }

        public void Toggle()
        {
            if (Addon is not { IsValid: true, IsPendingDeletion: false }) return;
            AutoPushCoordinator.Edit(Addon.Root, () => { Addon.IsEnabled = !Addon.IsEnabled; }, "dependency-tree");
            _owner.RefreshStates();
        }
    }
}

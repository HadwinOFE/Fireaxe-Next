using AwAUI;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell
{
    private AddonNode[] _visible = [];
    private readonly Ref<Element> _searchRef = new();
    private IDisposable? _searchTimer;
    private CancellationTokenSource? _searchCts;
    private string _search = "";
    private int _total;
    private bool _drawer, _filterTags, _flatten, _autoFlatten, _regex, _searching;
    private bool _ignoreCase = true, _ascending = true;
    private AddonNodeSortMethod _sort;
    private AddonEnableFilter _enable;
    private AddonNodeKindFilter _kind;
    private AddonStatusFilter _status;
    private AddonTagFilterMode _tagMode;
    private readonly HashSet<string> _selectedTags = [];
    private bool HasFilters => _search.Length > 0 || _filterTags || _status != 0 || _enable != 0 || _kind != 0;
    internal bool Searching => _searching;
    internal bool Flattened => _flatten;
    internal int ResultCount => _visible.Length;

    private void Refresh(bool reset = false, AddonNode[]? select = null)
    {
        _searchTimer?.Dispose();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        if (_currentGroup is { IsValid: false } or { IsPendingDeletion: true }) _currentGroup = null;
        if (_closed || _session.Root is not { } root) return;
        var scope = _currentGroup?.Children ?? root.Nodes;
        _total = _flatten ? scope.SelectMany(n => n.GetSelfAndDescendants()).Count(n => n is not AddonGroup && !n.IsPendingDeletion)
            : scope.Count(n => !n.IsPendingDeletion);

        void Publish(IEnumerable<AddonNode> source)
        {
            _searching = false;
            var result = source.Where(n => n.IsValid && !n.IsPendingDeletion);
            if (_sort != AddonNodeSortMethod.None) result = result.Order(new AddonNodeComparer(_sort, _ascending));
            _visible = result.ToArray();
            Viewport.SetItems(_visible, reset, select);
            Invalidate();
        }

        if (!HasFilters)
        {
            if (!_flatten) Publish(scope);
            else
            {
                // Core's flatten order is breadth-first, excluding group containers.
                var queue = new Queue<AddonNode>(scope);
                var flat = new List<AddonNode>(_total);
                while (queue.TryDequeue(out var node))
                    if (node is AddonGroup g) foreach (var child in g.Children) queue.Enqueue(child);
                    else flat.Add(node);
                Publish(flat);
            }
            return;
        }

        _searching = true;
        _searchCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _searchCts.Token;
        var options = new AddonNodeSearchOptions
        {
            EnableFilter = _enable, KindFilter = _kind, StatusFilter = _status, IgnoreCase = _ignoreCase,
            IsFlatten = _flatten, IsRegex = _regex, TagFilterMode = _tagMode,
            Tags = _filterTags ? new HashSet<string>(_selectedTags) : null
        };
        Invalidate();
        var found = new List<AddonNode>();
        // Core captures immutable search nodes on the UI thread and bounds regex matches to 200 ms.
        _ = SearchAsync();
        async Task SearchAsync()
        {
            try
            {
                await AddonNodeSearchUtils.SearchAsync(scope, _search, options, found.Add, token).ConfigureAwait(false);
                Post(() => { if (!token.IsCancellationRequested) Publish(found); });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Post(() => { if (!token.IsCancellationRequested) { _searching = false; Error(ex); Invalidate(); } });
            }
        }
    }

    private void ResetFilters(AddonNode[]? select = null)
    {
        _search = "";
        _filterTags = false;
        _enable = 0;
        _kind = 0;
        _status = 0;
        if (_autoFlatten || select != null) _flatten = false;
        _autoFlatten = false;
        Refresh(true, select);
    }

    private void QuickFilter()
    {
        bool quick = _enable == AddonEnableFilter.Enabled || _kind is AddonNodeKindFilter.Workshop or AddonNodeKindFilter.Local || _status != 0;
        if (quick && !_flatten) _autoFlatten = _flatten = true;
        if (!quick && _autoFlatten) _autoFlatten = _flatten = false;
        Refresh(true);
    }

    private static Node Combo(string label, string[] choices, int index, Action<int> choose) => new C.ComboBox
    {
        AriaLabel = label, ItemsSource = choices, SelectedIndex = index,
        SelectedIndexChanged = value => { if (value >= 0 && value < choices.Length && value != index) choose(value); }
    };

    private Div SortControls(bool compact)
    {
        var result = Box(compact ? "fa-sort-compact" : "fa-search-right",
            Button("fa-sort-dir-btn", _ascending ? Texts.Ascending : Texts.Descending, () =>
            {
                _session.Settings.IsAddonNodeAscendingOrder = _ascending = !_ascending;
                Refresh();
            }),
            Combo(Texts.SortMethodLabel, [Texts.Enum_AddonNodeSortMethod_None, Texts.Enum_AddonNodeSortMethod_Name,
                Texts.Enum_AddonNodeSortMethod_EnableState, Texts.Enum_AddonNodeSortMethod_Priority,
                Texts.Enum_AddonNodeSortMethod_PriorityInHierarchy, Texts.Enum_AddonNodeSortMethod_ProblemCount,
                Texts.Enum_AddonNodeSortMethod_Tag, Texts.Enum_AddonNodeSortMethod_CreationTime,
                Texts.Enum_AddonNodeSortMethod_FileSize], (int)_sort, i => { _session.Settings.AddonNodeSortMethod = _sort = (AddonNodeSortMethod)i; Refresh(); }),
            Combo(Texts.ViewModeLabel, [Texts.Enum_AddonNodeListItemViewKind_Grid, Texts.Enum_AddonNodeListItemViewKind_MediumTile,
                Texts.Enum_AddonNodeListItemViewKind_SmallTile, Texts.Enum_AddonNodeListItemViewKind_LargeTile],
                (int)_state.ViewKind, i => { _state.ViewKind = (AddonNodeListItemViewKind)i; _state.NotifyChanged(); }));
        return result;
    }

    private Div Toolbar()
    {
        bool compact = ExplorerLayout.UseMore(ListWidth);
        var input = new Input
        {
            Class = "fa-search-input", Value = _search, Ref = _searchRef, Placeholder = Texts.Search, AriaLabel = Texts.Search,
            OnInput = e =>
            {
                _search = e.Value;
                _searchTimer?.Dispose();
                _searchCts?.Cancel();
                _searchTimer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(500), () => Refresh(true));
                Invalidate();
            }
        };
        var search = Box("fa-search-box", Icons.Make(Icons.Search, 16, "var(--fa-text-secondary)"), input);
        double width = compact ? 220 : Math.Clamp(160 + ListWidth - ExplorerLayout.ToolbarWidth, 160, 220);
        search.Style = FormattableString.Invariant($"width:{width:0}px;");
        if (_search.Length > 0)
            search.Children.Add(Button("fa-clear", Texts.ClearSearch, () => { _search = ""; Refresh(true); },
                Icons.Make(Icons.Dismiss, 14, "var(--fa-text-secondary)")));
        var left = Box("fa-search-left", search,
            Button(_drawer ? "fa-more-btn active" : "fa-more-btn", Texts.SearchAndFilterOptions,
                () => { _drawer = !_drawer; Invalidate(); }, Icons.Make(Icons.More, 20)));
        if (!compact) return Box("fa-search-row", left, SortControls(false));
        var more = Button("fa-dropdown-btn", Texts.More, () => OpenMenu(MenuKind.Sort, true));
        more.Ref = _anchors[(int)MenuKind.Sort];
        return Box("fa-search-row", left, more);
    }

    private Div QuickBar()
    {
        Div Chip(string label, bool on, Action toggle) => Button(on ? "fa-qchip active" : "fa-qchip", label, () =>
        {
            toggle();
            QuickFilter();
        });
        Div Flag(string label, AddonStatusFilter flag) => Chip(label, _status.HasFlag(flag), () => _status ^= flag);
        var chips = Box("fa-qchip-group",
            Chip(Texts.QuickFilterEnabled, _enable == AddonEnableFilter.Enabled,
                () => _enable = _enable == AddonEnableFilter.Enabled ? 0 : AddonEnableFilter.Enabled),
            Flag(Texts.QuickFilterProblems, AddonStatusFilter.HasProblems),
            Flag(Texts.QuickFilterUpdates, AddonStatusFilter.HasUpdateAvailable),
            Flag(Texts.QuickFilterConflicts, AddonStatusFilter.HasVpkConflict),
            Chip(Texts.QuickFilterWorkshop, _kind == AddonNodeKindFilter.Workshop,
                () => _kind = _kind == AddonNodeKindFilter.Workshop ? 0 : AddonNodeKindFilter.Workshop),
            Chip(Texts.QuickFilterLocal, _kind == AddonNodeKindFilter.Local,
                () => _kind = _kind == AddonNodeKindFilter.Local ? 0 : AddonNodeKindFilter.Local));
        var bar = Box("fa-quick-filter-row", chips,
            new TextBlock(HasFilters ? Texts.QuickFilterMatches.FormatNoThrow(_visible.Length, _total)
                : Texts.QuickFilterTotal.FormatNoThrow(_visible.Length)) { Class = "fa-count-label" });
        if (HasFilters) bar.Children.Add(ActionButton(Texts.QuickFilterReset, () => ResetFilters()));
        return bar;
    }

    private static Div Pair(string label, Node control) =>
        Box("fa-pair", new TextBlock(label) { Class = "fa-pair-label" }, control);

    private static Div Check(string label, bool value, Action<bool> change) =>
        Pair(label, new C.CheckBox { AriaLabel = label, IsChecked = value, IsCheckedChanged = v =>
        {
            if (v is bool next && next != value) change(next);
        } });

    private Div Drawer(bool overlay)
    {
        var drawer = Box(overlay ? "fa-options overlay" : "fa-options",
            Check(Texts.IgnoreCase, _ignoreCase, v => { _ignoreCase = v; Refresh(true); }),
            Check(Texts.Flatten, _flatten, v => { _flatten = v; _autoFlatten = false; Refresh(true); }),
            Check(Texts.UseRegex, _regex, v => { _regex = v; Refresh(true); }),
            Check(Texts.Filter, _filterTags, v => { _filterTags = v; Refresh(true); }),
            Check(Texts.ShowModDetails, _session.Settings.ShowAddonDetails,
                v => { _session.Settings.ShowAddonDetails = v; Invalidate(); }),
            Check(Texts.ShowQuickFilterBar, _state.ShowQuickFilters, v => { _state.ShowQuickFilters = v; _state.NotifyChanged(); }),
            Pair(Texts.TagFilterMode, Combo(Texts.TagFilterMode, [Texts.Enum_AddonTagFilterMode_Or, Texts.Enum_AddonTagFilterMode_And,
                Texts.Enum_AddonTagFilterMode_Not], (int)_tagMode, i => { _tagMode = (AddonTagFilterMode)i; Refresh(true); })),
            Pair(Texts.QuickFilterState, Combo(Texts.QuickFilterState, [Texts.QuickFilterAll, Texts.QuickFilterEnabled,
                Texts.QuickFilterDisabled], (int)_enable, i => { _enable = (AddonEnableFilter)i; QuickFilter(); })),
            Pair(Texts.QuickFilterKind, Combo(Texts.QuickFilterKind, [Texts.QuickFilterAll, Texts.QuickFilterWorkshop,
                Texts.QuickFilterLocal, Texts.QuickFilterGroup, Texts.QuickFilterReference], (int)_kind,
                i => { _kind = (AddonNodeKindFilter)i; QuickFilter(); })));
        if (_filterTags)
        {
            drawer.Children.Add(new TextBlock(Texts.Tags));
            AddTags(drawer, TagList.Filter, AllTags().Select(t => new TagRow(t, _selectedTags.Contains(t))));
        }
        return drawer;
    }

    private IEnumerable<string> AllTags() => _session.Library.CustomTags.Concat(AddonTags.BuiltInTags).Distinct();

    private Div Navigation()
    {
        Node Nav(string label, string tip, AwAUI.Svg.SvgDocument icon, Action action, bool disabled = false)
        {
            var btn = Button(disabled ? "fa-nav-btn disabled" : "fa-nav-btn", label, () => { if (!disabled) action(); }, Icons.Make(icon, 25));
            btn.AriaDisabled = disabled;
            return Tip(tip, btn);
        }
        var crumbs = Box("fa-breadcrumbs");
        var chain = new Stack<AddonGroup>();
        for (var g = _currentGroup; g != null; g = g.Group) chain.Push(g);
        foreach (var g in chain)
        {
            var step = Button(g == _currentGroup ? "fa-crumb current" : "fa-crumb", g.Name, () => Navigate(g),
                Icons.Make(Icons.ArrowRight, 15), new TextBlock(g.Name));
            step.Key = g.Id;
            crumbs.Children.Add(step);
        }
        var bar = Box("fa-nav-bar",
            Nav(Texts.GoToParentGroup, Texts.GoToParentGroupTip, Icons.ArrowUp, Up, _currentGroup == null),
            Nav(Texts.GoToRootGroup, Texts.GoToRootGroup, Icons.Home, () => Navigate(null), _currentGroup == null),
            Nav(Texts.RefreshAndImport, Texts.RefreshAndImportTip, Icons.Sync, ScanCurrent), crumbs);
        if (_filterTags) bar.Children.Add(new TextBlock(Texts.FilterEnabledMessage));
        if (_searching) bar.Children.Add(Box("fa-inline", Box("fa-spinner"), new TextBlock(Texts.SearchingMessage)));
        return bar;
    }

    private Div Empty()
    {
        if (HasFilters)
            return Box("fa-empty", new TextBlock(Texts.NoMatchingAddonsHint),
                ActionButton(Texts.ClearSearchAndFilter, () => ResetFilters()));
        return Box("fa-empty", Box("fa-empty-card", Icons.Make(Icons.Folder, 36, "var(--fa-accent)"),
            new TextBlock(Texts.EmptyAddonListTitle) { Class = "fa-section-title" }, new TextBlock(Texts.EmptyAddonListHint),
            Box("fa-wrap", Button("fa-action primary", Texts.WorkshopAddon, NewWorkshop),
                ActionButton(Texts.WorkshopCollection, NewCollection), ActionButton(Texts.Import, ScanCurrent),
                ActionButton(Texts.Group, () => NewNode<AddonGroup>()))));
    }

    private Div Explorer()
    {
        var explorer = Box("fa-explorer", Navigation(), Toolbar());
        if (_state.ShowQuickFilters) explorer.Children.Add(QuickBar());
        var panel = Box("fa-panel-frame");
        WireDrop(panel);
        if (_movingNodes.Count > 0) panel.Children.Add(MovingBar());
        bool overlay = ListWidth < ExplorerLayout.FilterOverlayWidth;
        var body = Box("fa-panel-body");
        if (_drawer && !overlay) body.Children.Add(Drawer(false));
        var area = Box("fa-explorer-area", Viewport);
        area.Key = "viewport-area";
        if (_visible.Length == 0 && !_searching)
        {
            var empty = Empty();
            empty.OnPointerDown = e => { if (e.Button == PointerButtons.Right) Context(e.Position); };
            area.Children.Add(empty);
        }
        body.Children.Add(area);
        if (_drawer && overlay) body.Children.Add(Drawer(true));
        panel.Children.Add(body);
        if (_fileDrag) panel.Children.Add(DropOverlay());
        explorer.Children.Add(panel);
        return explorer;
    }
}

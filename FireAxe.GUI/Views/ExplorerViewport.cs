using AwAUI.Graphics;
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

internal readonly record struct CellMetrics(int Icon, int Width, int Height)
{
    public bool Grid => Width == 0;
    public int Lanes(double width) => Grid ? 1 : Math.Max(1, (int)(width / Width));
    public static CellMetrics For(AddonNodeListItemViewKind kind)
    {
        if (kind == AddonNodeListItemViewKind.Grid) return new(40, 0, 74);
        int size = kind switch
        {
            AddonNodeListItemViewKind.SmallTile => 75,
            AddonNodeListItemViewKind.LargeTile => 150,
            _ => 100
        };
        return new(size, size + 36, size + 82);
    }
}

// A single overlay serves all realized slots. Hovering changes only this component.
internal sealed partial class ExplorerToolTip : Component
{
    private Element? _target;
    private string? _text;
    private IDisposable? _timer;

    internal void Attach(ElementNode element)
    {
        element.OnPointerEnter = Enter;
        element.OnPointerLeave = Leave;
        element.OnFocus = Enter;
        element.OnBlur = Leave;
    }

    private void Enter(Event e)
    {
        if (e.CurrentTarget is not { AriaLabel: { Length: > 0 } label } target || !IsMounted) return;
        Hide();
        _target = target;
        _timer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(500), () =>
        {
            if (!IsMounted || _target != target || target.Root != Root || target.AriaLabel != label) return;
            _text = label;
            Invalidate();
        });
    }

    private void Leave(Event e)
    {
        if (_target == e.CurrentTarget) Hide();
    }

    internal void Hide()
    {
        _timer?.Dispose();
        _timer = null;
        _target = null;
        if (_text == null) return;
        _text = null;
        if (IsMounted) Invalidate();
    }

    protected override void OnUnmount() => Hide();

    protected override Node Build() => _text == null || _target == null ? new Fragment() : new C.Popup
    {
        Class = "fa-tip-popup", DismissOnPointerDownOutside = false, DismissOnFocusOutside = false,
        AnchorRect = _target.GetBoundingClientRect(), IsOpen = true, AutoFocus = false,
        Side = Side.Top, SideOffset = 6, AvoidCollisions = true, CollisionPadding = 8,
        ZOrder = OverlayZOrder.Tooltip, IsOpenChanged = open => { if (!open) Hide(); },
        Children = new NodeList([new Div
        {
            Class = "aw-tooltip", Role = Role.Tooltip, AriaLabel = _text,
            Attributes = { ["part"] = "content", ["data-state"] = "open" },
            Children = { new Text(_text) }
        }])
    };
}

internal static class AddonNodeEnableButton
{
    internal static (int State, string Fill, string Label) Resolve(AddonNode node) =>
        !node.IsEnabled ? (2, "--fa-text-secondary", Texts.AddonDisabled) :
        node.IsEnabledInHierarchy ? (0, "--fa-success", Texts.AddonEnabled) :
        (1, "--fa-warning", Texts.AddonEnabledSuppressed);

    internal static Div Create(AddonNode node, bool dark, Action<AddonNode> toggle, bool tile = false, ExplorerToolTip? tip = null)
    {
        var (state, fill, label) = Resolve(node);
        var icon = new Div { Class = "fa-state-icon", Children = { Icons.Cell(Icons.StateIcon(state, dark), 25, fill[2..]) } };
        var button = new Div
        {
            Class = tile ? "fa-enable-hit fa-tile-enable-pos" : "fa-enable-hit",
            AriaLabel = label, Role = Role.Button, TabIndex = 0,
            OnPointerDown = e => { if (e.Button == PointerButtons.Left) e.StopPropagation(); },
            OnClick = e => { e.StopPropagation(); toggle(node); },
            OnDoubleClick = e => e.StopImmediatePropagation(),
            OnKeyDown = e =>
            {
                if (e.Key is not ("Enter" or " ")) return;
                e.StopPropagation();
                e.PreventDefault();
                toggle(node);
            },
            Children = { tip != null ? icon : new C.ToolTip { Content = label, Children = new NodeList([icon]) } }
        };
        tip?.Attach(button);
        return button;
    }
}

// One stable component owns scrolling, recycling, and the selection model. The shell
// only observes committed selection changes. A drag never invalidates either tree.
internal sealed partial class ExplorerViewport : Component
{
    private readonly MainAppShell _shell;
    private readonly Virtualizer _virtual = new(0);
    private readonly VirtualizerRecyclingPool _pool = new();
    private readonly ScrollController _scroll = new() { ScrollAnchoring = false };
    private readonly Ref<Element> _host = new(), _patches = new();
    private readonly Ref<Element> _marqueeSurface = new();
    private static readonly Stroke MarqueeStroke = new(1);
    private Rect _marqueeRect;
    private readonly Func<RecycledVirtualItem, Node> _template;
    private readonly Action<AddonNode> _toggle;
    private readonly HashSet<int> _indexes = [];
    private readonly ExplorerToolTip _tip = new();
    private readonly Dictionary<AddonGroup, string> _counts = [];
    private bool _hadPatches;
    internal bool NeedsPatches => !_cell.Grid && _indexes.Count >= 3;
    private readonly SelectionModel<AddonNode> _selection = new() { SingleSelect = false };
    private AddonNode[] _items = [];
    private CellMetrics _cell;
    private double _width = 710, _height = 480;
    private int _anchor = -1, _cursor = -1;
    private int _first = -1, _last = -1;
    private long? _pointer;
    private bool _union, _drag;
    private readonly HashSet<int> _boxTarget = [];
    private HashSet<int> _snapshot = [];
    private Point _start, _end;
    private IDisposable? _edgeTimer;
    private int? _bringIntoView;
    [Motion] private partial float SelectionVersion { get; set; }

    internal ExplorerViewport(MainAppShell shell)
    {
        _shell = shell;
        _template = CreateItem;
        _toggle = shell.Toggle;
        _selection.Source = _items;
    }

    internal int Realized => _pool.ActiveSlotCount;
    internal int Builds { get; private set; }
    internal int Lanes => _virtual.Options.Lanes;
    internal bool Dragging => _drag;
    internal IReadOnlyList<AddonNode> Selected => _selection.SelectedItems;
    internal IReadOnlySet<int> Indexes => _indexes;
    internal ScrollController Scroller => _scroll;
    internal int Recycles => _pool.RecycleCount;
    internal CellMetrics Metrics => _cell;

    internal void SetItems(AddonNode[] items, bool reset = false, AddonNode[]? select = null)
    {
        Cancel();
        var keep = select ?? (reset ? [] : Selected.ToArray());
        _items = items;
        _selection.Source = items;
        _virtual.SetCount(items.Length);
        _anchor = _cursor = -1;
        _indexes.Clear();
        var keys = keep.ToHashSet();
        using (_selection.BatchUpdate())
        {
            _selection.Clear();
            if (keys.Count > 0)
                for (int i = 0; i < items.Length; i++)
                    if (keys.Contains(items[i])) { _selection.Select(i); _cursor = _anchor = i; }
        }
        _indexes.UnionWith(_selection.SelectedIndexes);
        if (reset) _scroll.JumpTo(0, 0);
        if (select is not null && _cursor >= 0) _bringIntoView = _cursor;
        Refresh();
    }

    internal void Refresh()
    {
        _tip.Hide();
        _shell.Thumbs.RefreshPaths();
        // The shell coalesces tree moves and enable notifications into SetItems/Refresh.
        // Snapshot once per published model, never while realizing a scroll band.
        _counts.Clear();
        if (_shell.State.ShowGroupCount)
            foreach (var item in _items)
            {
                if (!item.IsValid || item.IsPendingDeletion ||
                    ((item as RefAddonNode)?.ActualSourceAddon ?? item) is not AddonGroup group ||
                    _counts.ContainsKey(group)) continue;
                int enabled = 0, total = 0;
                foreach (var leaf in group.GetDescendants())
                {
                    if (leaf is AddonGroup || !leaf.IsValid || leaf.IsPendingDeletion) continue;
                    total++;
                    if (leaf.IsEnabled) enabled++;
                }
                _counts.Add(group, $"({enabled}/{total})");
            }
        UpdateMetrics();
        InvalidatePatches();
        if (IsMounted) Invalidate();
    }

    private void UpdateMetrics()
    {
        var next = CellMetrics.For(_shell.State.ViewKind);
        int lanes = next.Lanes(_width);
        // Keep large libraries bounded even when the user prefers eager small tile groups.
        int overscan = !next.Grid && !_shell.State.TileVirtualization && _items.Length < 100
            ? Math.Max(1, (_items.Length + lanes - 1) / lanes) : 1;
        if (_cell != next || Lanes != lanes || _virtual.Options.Overscan != overscan)
        {
            int top = _cell.Height == 0 ? 0 : (int)(_scroll.OffsetY / _cell.Height) * Lanes;
            _cell = next;
            _virtual.SetOptions(new VirtualizerOptions
            {
                Lanes = lanes, ItemSize = next.Height, Overscan = overscan,
                RecyclingMode = VirtualizerRecyclingMode.ReuseElements
            });
            _pool.Reset();
            if (top > 0) _bringIntoView ??= top;
        }
        _virtual.ViewportSize = _height;
        _virtual.ScrollOffset = _scroll.OffsetY;
    }

    protected override void OnMount() => Root!.LayoutCompleted += OnLayout;

    private void OnLayout(UIRoot root)
    {
        if (_host.Current is not { } host) return;
        var bounds = host.GetBoundingClientRect();
        double width = _scroll.ViewportSize.Width > 0 ? _scroll.ViewportSize.Width : bounds.Width;
        if (width <= 0 || bounds.Height <= 0) return;
        if (_width != width || _height != bounds.Height)
        {
            _width = width;
            _height = bounds.Height;
            UpdateMetrics();
            Invalidate();
        }
        if (_bringIntoView is int index && _items.Length > 0)
        {
            _bringIntoView = null;
            _scroll.JumpTo(0, _virtual.GetOffsetForIndex(Math.Min(index, _items.Length - 1)));
        }
        SyncScroll();
    }

    private void SyncScroll()
    {
        _virtual.ScrollOffset = _scroll.OffsetY;
        var range = _virtual.GetRange();
        if (_first != range.OverscanStartIndex || _last != range.OverscanEndIndex) Invalidate();
    }

    internal void Select(int index, bool toggle, bool range)
    {
        if ((uint)index >= (uint)_items.Length) return;
        using (_selection.BatchUpdate())
        {
            if (!toggle) _selection.Clear();
            if (range && _anchor >= 0)
                _selection.SelectRange(Math.Min(_anchor, index), Math.Max(_anchor, index));
            else
            {
                if (toggle && _indexes.Contains(index)) _selection.Deselect(index);
                else _selection.Select(index);
                _anchor = index;
            }
        }
        _cursor = index;
        Committed();
    }

    private void Committed()
    {
        _indexes.Clear();
        _indexes.UnionWith(_selection.SelectedIndexes);
        SelectionChanged();
        _shell.SelectionCommitted();
    }

    internal bool HandleKey(KeyEvent e)
    {
        if (e.Key == "Escape" && _pointer != null) { Cancel(); return true; }
        if (e.Key == "Escape")
        {
            _selection.Clear();
            _anchor = _cursor = -1;
            Committed();
            return true;
        }
        if (e.HasPrimaryModifier && e.Key.Equals("a", StringComparison.OrdinalIgnoreCase))
        {
            _selection.SelectAll();
            Committed();
            return true;
        }
        if (e.Key == "Enter" && Selected.Count == 1)
        {
            _shell.OpenGroup(Selected[0]);
            return true;
        }
        if (_items.Length == 0) return false;
        int target = e.Key switch
        {
            "ArrowUp" => _cursor - Lanes, "ArrowDown" => _cursor < 0 ? 0 : _cursor + Lanes,
            "ArrowLeft" => _cursor - 1, "ArrowRight" => _cursor + 1,
            "Home" => 0, "End" => _items.Length - 1,
            _ => int.MinValue
        };
        if (target == int.MinValue) return false;
        target = Math.Clamp(target, 0, _items.Length - 1);
        Select(target, false, e.Modifiers.HasFlag(KeyModifiers.Shift));
        _scroll.JumpTo(0, _virtual.GetOffsetForIndex(target));
        return true;
    }

    private static readonly string[] Corners = Enumerable.Range(0, 16).Select(i => " joined-" + i).ToArray();
    private string ItemClass(int index)
    {
        _ = SelectionVersion;
        string cls = _cell.Grid ? "fa-item-shell grid-cell" : "fa-item-shell tile-cell";
        if (!_indexes.Contains(index)) return cls;
        var r = SelectionCornerGeometry.ForSelectedIndex(index, _indexes, Lanes, _items.Length);
        int mask = (r.TopLeft == 0 ? 1 : 0) | (r.TopRight == 0 ? 2 : 0)
            | (r.BottomRight == 0 ? 4 : 0) | (r.BottomLeft == 0 ? 8 : 0);
        return cls + " selected" + Corners[mask];
    }

    private void SelectionChanged()
    {
        SelectionVersion++;
        InvalidatePatches();
    }

    private void InvalidatePatches()
    {
        // Erase the previous patch once on a 3 -> 2 transition.
        if (_hadPatches || NeedsPatches) (_patches.Current as DrawingSurfaceElement)?.InvalidatePaint();
        _hadPatches = NeedsPatches;
    }

    private void DrawPatches(DrawingSurfacePaintContext context)
    {
        if (!NeedsPatches) return;
        var color = Color.Parse(context.Style.GetCustomPropertyText("--fa-accent-subtle")!.Trim());
        var box = context.ContentBox;
        const float r = (float)SelectionCornerGeometry.FullRadius;
        // Limit the vertex scan to the realized band plus one neighbor ring.
        var band = new HashSet<int>();
        for (int i = Math.Max(0, _first - Lanes); i <= Math.Min(_items.Length - 1, _last + Lanes); i++)
            if (_indexes.Contains(i)) band.Add(i);
        foreach (var v in SelectionCornerGeometry.ConcaveVertices(band, Lanes, _items.Length))
        {
            float x = box.Left + v.VertexColumn * _cell.Width;
            float y = box.Top + v.VertexRow * _cell.Height - (float)_scroll.OffsetY;
            int dx = v.NotchDirectionX, dy = v.NotchDirectionY;
            var path = new PathBuilder().MoveTo(x - dx, y - dy).LineTo(x + r * dx, y - dy)
                .LineTo(x + r * dx, y)
                .AddArc(new Point(x + r * dx, y + r * dy), r, r, -dy * MathF.PI / 2, -dx * dy * MathF.PI / 2, true)
                .LineTo(x - dx, y + r * dy).Close().ToPath();
            context.DrawingContext.FillPath(path, color);
        }
    }

    private void Down(PointerEvent e)
    {
        if (e.Button == PointerButtons.Right) { _shell.Context(e.Position); return; }
        if (_pointer != null || e.Button != PointerButtons.Left || e.PointerType != PointerType.Mouse) return;
        var host = _host.Current!;
        var b = host.GetBoundingClientRect();
        e.PreventDefault();
        host.Focus();
        host.SetPointerCapture(e.PointerId);
        _pointer = e.PointerId;
        _union = (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0;
        _snapshot = [.. _indexes];
        _end = new(e.Position.X - b.Left, e.Position.Y - b.Top);
        _start = new(_end.X, _end.Y + (float)_scroll.OffsetY);
    }

    private void Move(PointerEvent e)
    {
        if (e.PointerId != _pointer) return;
        if (!e.Buttons.HasFlag(PointerButtons.Left)) { Cancel(); return; }
        var b = _host.Current!.GetBoundingClientRect();
        _end = new(e.Position.X - b.Left, e.Position.Y - b.Top);
        if (!_drag)
        {
            float x = _end.X - _start.X, y = _end.Y - _start.Y + (float)_scroll.OffsetY;
            if (x * x + y * y <= 16) return;
            _drag = true;
            SelectionChanged();
            Tick();
        }
        e.PreventDefault();
        UpdateBox();
    }

    private void Tick()
    {
        if (!_drag || !IsMounted) return;
        _edgeTimer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(30), () =>
        {
            if (!_drag) return;
            double delta = _end.Y < 24 ? -Math.Min(48, 6 + (24 - _end.Y) * .75)
                : _end.Y > _height - 24 ? Math.Min(48, 6 + (_end.Y - _height + 24) * .75) : 0;
            if (delta != 0)
            {
                _scroll.JumpTo(0, Math.Clamp(_scroll.OffsetY + delta, 0, _virtual.MaxScrollOffset));
                UpdateBox();
            }
            Tick();
        });
    }

    private void UpdateBox()
    {
        float scroll = (float)_scroll.OffsetY;
        float x = Math.Min(_start.X, _end.X), y = Math.Min(_start.Y - scroll, _end.Y);
        float w = Math.Abs(_start.X - _end.X), h = Math.Abs(_start.Y - scroll - _end.Y);
        // The overlay tracks the pointer even when the selected set stays unchanged.
        SetMarquee(new Rect(x, y, w, h));
        double width = _cell.Grid ? _width : _cell.Width;
        int left = Math.Max(0, (int)Math.Floor(x / width));
        int right = Math.Min(Lanes, (int)Math.Ceiling((x + w) / width));
        int first = Math.Max(0, (int)Math.Floor((y + scroll) / _cell.Height));
        int end = Math.Min(_virtual.RowCount, (int)Math.Ceiling((y + h + scroll) / _cell.Height));
        var target = _boxTarget;
        target.Clear();
        if (_union) target.UnionWith(_snapshot);
        if (w > 0 && h > 0)
            for (int row = first; row < end; row++)
                for (int col = left; col < right && row * Lanes + col < _items.Length; col++)
                    target.Add(row * Lanes + col);
        if (_indexes.SetEquals(target)) return;
        _indexes.Clear();
        _indexes.UnionWith(target);
        SelectionChanged();
    }

    private void SetMarquee(Rect rect)
    {
        _marqueeRect = rect;
        (_marqueeSurface.Current as DrawingSurfaceElement)?.InvalidatePaint();
    }

    private void DrawMarquee(DrawingSurfacePaintContext context)
    {
        if (_marqueeRect.IsEmpty) return;
        var box = _marqueeRect.Offset(context.ContentBox.Left, context.ContentBox.Top);
        float Snap(float value) => MathF.Round(value * context.Scale) / context.Scale;
        var rect = Rect.FromLTRB(Snap(box.Left), Snap(box.Top), Snap(box.Right), Snap(box.Bottom));
        if (rect.IsEmpty) return;

        // Avalonia applies 0.6 opacity to the whole rectangle. Keep fill and stroke
        // disjoint so that the one-pixel outline is never composited twice.
        var style = context.Style;
        var border = style.ResolveColor(style.BorderTopColor).WithAlpha(.6f);
        var dc = context.DrawingContext;
        if (rect.Width <= 2 || rect.Height <= 2)
        {
            dc.FillRect(rect, border);
            return;
        }
        dc.FillRect(rect.Inflate(-1), style.ResolveColor(style.Color));
        dc.StrokeRect(rect.Inflate(-.5f), border, MarqueeStroke);
    }

    private void Finish(PointerEvent e)
    {
        if (e.PointerId != _pointer) return;
        if (!_drag && !_union) _indexes.Clear();
        using (_selection.BatchUpdate())
        {
            _selection.Clear();
            foreach (int i in _indexes) _selection.Select(i);
        }
        _anchor = _cursor = _selection.SelectedIndex;
        Release();
        Committed();
    }

    private void Release()
    {
        _edgeTimer?.Dispose();
        _edgeTimer = null;
        _drag = false;
        if (_pointer is long id)
        {
            _pointer = null;
            _host.Current?.ReleasePointerCapture(id);
        }
        SetMarquee(Rect.Empty);
    }

    internal void Cancel()
    {
        if (_pointer == null) return;
        Release();
        _indexes.Clear();
        _indexes.UnionWith(_snapshot);
        SelectionChanged();
    }

    protected override void OnUnmount()
    {
        Root!.LayoutCompleted -= OnLayout;
        Release();
    }

    protected override Node Build()
    {
        Builds++;
        var range = _virtual.GetRange();
        _first = range.OverscanStartIndex;
        _last = range.OverscanEndIndex;
        var slots = _pool.Reconcile(_virtual.GetVirtualItems(), orderBySlot: false);
        var band = new Div
        {
            Class = _cell.Grid ? "fa-list-row" : $"fa-tile-row size-{_cell.Icon}",
            Style = FormattableString.Invariant($"margin-top:{(_first < 0 ? 0 : _first / Lanes * _cell.Height)}px;")
        };
        // The pool supplies stable slot keys. Keep flow in item order for monotonic hit testing.
        for (int i = 0; i < slots.Count; i++) band.Children.Add(_template(slots[i]));
        return new Div
        {
            Ref = _host, TabIndex = 0,
            BindClass = () => { _ = SelectionVersion; return _drag ? "fa-list-viewport box-selecting" : "fa-list-viewport"; },
            OnPointerDown = Down, OnPointerMove = Move, OnPointerUp = Finish, OnPointerCancel = _ => Cancel(),
            Children =
            {
                new Div
                {
                    Class = "fa-library-repeater", ScrollController = _scroll,
                    OnScroll = _ =>
                    {
                        SyncScroll();
                        _tip.Hide();
                        if (NeedsPatches) (_patches.Current as DrawingSurfaceElement)?.InvalidatePaint();
                        if (_drag) UpdateBox();
                    },
                    Children = { new Div
                    {
                        Class = "fa-scroll-extent",
                        Style = FormattableString.Invariant($"height:{_virtual.TotalSize}px;"),
                        Children = { band }
                    } }
                },
                new DrawingSurface { Ref = _patches, Class = "fa-concave-layer", Draw = DrawPatches, PaintVersion = NeedsPatches ? Builds : 0 },
                new DrawingSurface { Ref = _marqueeSurface, Class = "fa-marquee-layer", Draw = DrawMarquee, ClipToBounds = true },
                _tip
            }
        };
    }

    private Node Caption(string name, string cls)
    {
        var text = new Text(name) { Class = cls, AriaLabel = name };
        _tip.Attach(text);
        return text;
    }

    private Node CreateItem(RecycledVirtualItem slot)
    {
        int index = slot.Item.Index;
        var node = _items[index];
        // Destruction invalidates the Core object before its asynchronous file work completes.
        // Keep the lane occupied until the owner's final Refresh publishes the updated list.
        if (!node.IsValid || node.IsPendingDeletion)
            return new Div { Key = slot.SlotKey, Class = _cell.Grid ? "fa-item-shell grid-cell" : "fa-item-shell tile-cell" };
        var target = (node as RefAddonNode)?.ActualSourceAddon ?? node;
        bool source = _shell.State.ShowSourceBadge && target is WorkshopVpkAddon;
        var cover = AddonCover.For(_shell.Thumbs, node, _shell.IsSandbox, _cell.Icon,
            tile: !_cell.Grid, badge: _shell.State.ShowSourceBadge);
        string count = target is AddonGroup g ? _counts.GetValueOrDefault(g, "") : "";
        var card = new Div { Class = _cell.Grid ? "fa-node-card fa-grid-row" : "fa-node-card fa-tile-card" };
        var enable = AddonNodeEnableButton.Create(node, _shell.State.Dark, _toggle, !_cell.Grid, _tip);
        if (_cell.Grid)
        {
            var tags = new Div { Class = "fa-row-tags" };
            foreach (string tag in node.TagsInHierarchy)
                tags.Children.Add(new TextBlock(tag) { Key = tag, Class = "fa-row-tag" });
            var warn = new Div { Class = "fa-row-warning" };
            if (node.Problems.Count != 0) warn.Children.Add(Icons.Cell(Icons.Warning, 20, "fa-warning"));
            var steam = new Div { Class = "fa-row-workshop" };
            if (source) steam.Children.Add(Icons.Cell(Icons.Steam, 18, "fa-text-secondary"));
            card.Children.Add(new Div { Class = "fa-row-icon", Children = { cover } });
            card.Children.Add(new Div { Class = "fa-row-name", Children =
            {
                Caption(node.Name, "fa-wrap-title"),
                new TextBlock(count) { Class = "fa-count-label" }
            } });
            card.Children.Add(tags);
            card.Children.Add(new TextBlock(node.FileSize is { } size ? ProductionText.Bytes(size) : "") { Class = "fa-row-bytes" });
            card.Children.Add(new Div { Class = "fa-row-actions", Children = { warn, steam, enable } });
        }
        else
        {
            card.Children.Add(cover);
            card.Children.Add(new Div { Class = "fa-title-box", Children =
                { Caption(node.Name, "fa-tile-title") } });
            card.Children.Add(new TextBlock(count) { Class = "fa-tile-sub" });
            card.Children.Add(enable);
            if (node.Problems.Count > 0)
                card.Children.Add(new Div { Class = "fa-tile-warn-pos", Children =
                    { Icons.Cell(Icons.StateIcon(3, _shell.State.Dark), 22, "fa-warning") } });
        }
        return new Div
        {
            Key = slot.SlotKey, BindClass = () => ItemClass(index), AriaLabel = node.Name,
            OnPointerDown = e =>
            {
                if (e.Button is not (PointerButtons.Left or PointerButtons.Right)) return;
                e.StopPropagation();
                _host.Current?.Focus();
                if (e.Button == PointerButtons.Right)
                {
                    if (!_indexes.Contains(index)) Select(index, false, false);
                    _shell.Context(e.Position);
                }
                else Select(index, e.Modifiers.HasFlag(KeyModifiers.Control), e.Modifiers.HasFlag(KeyModifiers.Shift));
            },
            OnDoubleClick = e => { e.StopPropagation(); _shell.OpenGroup(node); },
            Children = { card }
        };
    }
}

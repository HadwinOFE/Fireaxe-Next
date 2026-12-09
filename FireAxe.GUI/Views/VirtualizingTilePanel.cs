using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;

namespace FireAxe.Views;

/// <summary>
/// Uniform-size virtualizing panel for the tile view: items are laid out in a
/// grid of equal cells and only the containers intersecting the effective
/// viewport (plus one buffer row on each side) are realized. Containers
/// leaving the realized range are cleared and pooled for reuse, so realized
/// count stays proportional to the viewport instead of the item count.
/// Selection, focus and keyboard navigation stay with the owning ListBox;
/// this panel only replaces its ItemsPanel (WrapPanel is the fallback when
/// tile virtualization is disabled in settings).
/// </summary>
public class VirtualizingTilePanel : VirtualizingPanel
{
    public static readonly StyledProperty<double> TileSizeProperty =
        AvaloniaProperty.Register<VirtualizingTilePanel, double>(nameof(TileSize), 100);

    // Cell geometry derived from the tile template (AddonNodeTileView):
    // icon panel is TileSize + 20 (margin), name panel is 30 high and the
    // group-count line reserves 16; the NodeBorder padding (5) and the
    // ListBoxItem padding (3) add 16 to both dimensions. Reserving the
    // count line for every cell keeps the grid uniform whether or not a
    // tile shows a group count.
    private const double CellWidthExtra = 36;
    private const double CellHeightExtra = 82;
    private const int MaxPooledContainers = 64;
    private const int InitialRealizedRows = 8;

    private readonly Dictionary<int, Control> _realized = new();
    private readonly Stack<Control> _recyclePool = new();
    private Rect _viewport;
    private int _columns = 1;
    private int _scrollToIndex = -1;

    static VirtualizingTilePanel()
    {
        TileSizeProperty.Changed.AddClassHandler<VirtualizingTilePanel>((x, _) => x.InvalidateMeasure());
    }

    public VirtualizingTilePanel()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    public double TileSize
    {
        get => GetValue(TileSizeProperty);
        set => SetValue(TileSizeProperty, value);
    }

    // Read-only geometry for box selection: the explorer view maps a drag
    // rectangle to tile indexes from these values instead of duplicating
    // the cell-size formula.
    internal int Columns => _columns;

    internal double CellWidth => TileSize + CellWidthExtra;

    internal double CellHeight => TileSize + CellHeightExtra;

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Items.Count;
        if (count == 0)
        {
            RecycleAll();
            return default;
        }

        var cellWidth = CellWidth;
        var cellHeight = CellHeight;
        var width = double.IsFinite(availableSize.Width)
            ? availableSize.Width
            : Bounds.Width > 0 ? Bounds.Width : cellWidth * InitialRealizedRows;
        _columns = Math.Max(1, (int)(width / cellWidth));
        var rows = (count + _columns - 1) / _columns;

        int firstRow;
        int lastRow;
        if (_viewport.Height <= 0)
        {
            // Before the first arrange the effective viewport is unknown;
            // realize a bounded first chunk, the viewport update that
            // follows will shrink/grow the range to fit.
            firstRow = 0;
            lastRow = Math.Min(rows - 1, InitialRealizedRows - 1);
        }
        else
        {
            firstRow = Math.Max(0, (int)((_viewport.Top - cellHeight) / cellHeight));
            lastRow = Math.Min(rows - 1, (int)((_viewport.Bottom + cellHeight) / cellHeight));
        }

        var firstIndex = firstRow * _columns;
        var lastIndex = Math.Min(count - 1, (lastRow + 1) * _columns - 1);

        RecycleOutsideRange(firstIndex, lastIndex);

        var cellSize = new Size(cellWidth, cellHeight);
        for (var i = firstIndex; i <= lastIndex; ++i)
        {
            GetOrCreateContainer(i).Measure(cellSize);
        }

        // The focused container may sit outside the realized range; keep it
        // measured so focus and its bounds survive scrolling away and back.
        foreach (var (index, container) in _realized)
        {
            if (index < firstIndex || index > lastIndex)
            {
                container.Measure(cellSize);
            }
        }

        if (_scrollToIndex >= firstIndex && _scrollToIndex <= lastIndex)
        {
            _scrollToIndex = -1;
        }

        return new Size(width, rows * cellHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cellWidth = CellWidth;
        var cellHeight = CellHeight;

        if (finalSize.Width > 0 && Math.Max(1, (int)(finalSize.Width / cellWidth)) != _columns)
        {
            // Width changed since measure (resize reflow): arrange with the
            // measured column count now and re-measure for the new width.
            InvalidateMeasure();
        }

        foreach (var (index, container) in _realized)
        {
            var column = index % _columns;
            var row = index / _columns;
            container.Arrange(new Rect(column * cellWidth, row * cellHeight, cellWidth, cellHeight));
        }

        return finalSize;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                ShiftRealized(e.NewStartingIndex, e.NewItems!.Count);
                break;
            case NotifyCollectionChangedAction.Remove:
                RecycleRange(e.OldStartingIndex, e.OldItems!.Count);
                ShiftRealized(e.OldStartingIndex + e.OldItems.Count, -e.OldItems.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
                RecycleRange(e.OldStartingIndex, e.OldItems!.Count);
                break;
            default:
                // Move / Reset: indices can no longer be trusted.
                RecycleAll();
                break;
        }

        InvalidateMeasure();
    }

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);
        if (oldValue is not null)
        {
            // Pooled containers belong to the old owner's generator.
            _realized.Clear();
            _recyclePool.Clear();
            _scrollToIndex = -1;
        }
    }

    protected override Control? ContainerFromIndex(int index)
    {
        return _realized.TryGetValue(index, out var container) ? container : null;
    }

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, realized) in _realized)
        {
            if (realized == container)
            {
                return index;
            }
        }

        return -1;
    }

    protected override IEnumerable<Control>? GetRealizedContainers()
    {
        return _realized.Values;
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count || ItemsControl is null)
        {
            return null;
        }

        var container = GetOrCreateContainer(index);
        var cellWidth = CellWidth;
        var cellHeight = CellHeight;
        container.Measure(new Size(cellWidth, cellHeight));
        container.Arrange(new Rect(
            index % _columns * cellWidth,
            index / _columns * cellHeight,
            cellWidth,
            cellHeight));

        // Keep the container realized until the viewport catches up with
        // the scroll, otherwise the next measure would recycle it before
        // it ever becomes visible.
        _scrollToIndex = index;
        container.BringIntoView();
        InvalidateMeasure();
        return container;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var count = Items.Count;
        if (count == 0)
        {
            return null;
        }

        var fromIndex = from is Control control ? IndexFromContainer(control) : -1;
        if (fromIndex < 0 && direction is not NavigationDirection.First and not NavigationDirection.Last)
        {
            return null;
        }

        var toIndex = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Next or NavigationDirection.Right => fromIndex + 1,
            NavigationDirection.Previous or NavigationDirection.Left => fromIndex - 1,
            NavigationDirection.Up => fromIndex - _columns,
            NavigationDirection.Down => fromIndex + _columns,
            _ => fromIndex,
        };

        if (toIndex == fromIndex)
        {
            return from;
        }

        if (wrap)
        {
            if (toIndex < 0)
            {
                toIndex = count - 1;
            }
            else if (toIndex >= count)
            {
                toIndex = 0;
            }
        }
        else if (toIndex < 0 || toIndex >= count)
        {
            return null;
        }

        return ScrollIntoView(toIndex);
    }

    private Control GetOrCreateContainer(int index)
    {
        if (_realized.TryGetValue(index, out var realized))
        {
            realized.SetCurrentValue(IsVisibleProperty, true);
            return realized;
        }

        var item = Items[index];
        var generator = ItemContainerGenerator!;
        Control container;
        if (generator.NeedsContainer(item, index, out var recycleKey))
        {
            if (_recyclePool.Count > 0)
            {
                container = _recyclePool.Pop();
            }
            else
            {
                container = generator.CreateContainer(item, index, recycleKey);
                AddInternalChild(container);
            }

            container.SetCurrentValue(IsVisibleProperty, true);
            generator.PrepareItemContainer(container, item, index);
            generator.ItemContainerPrepared(container, item, index);
        }
        else
        {
            container = (Control)item!;
            if (!Children.Contains(container))
            {
                AddInternalChild(container);
                generator.PrepareItemContainer(container, item, index);
                generator.ItemContainerPrepared(container, item, index);
            }

            container.SetCurrentValue(IsVisibleProperty, true);
        }

        _realized[index] = container;
        return container;
    }

    private void RecycleOutsideRange(int firstIndex, int lastIndex)
    {
        var focused = ItemsControl is not null
            ? KeyboardNavigation.GetTabOnceActiveElement(ItemsControl)
            : null;

        foreach (var index in _realized.Keys.Where(i => i < firstIndex || i > lastIndex).ToArray())
        {
            if (index == _scrollToIndex || _realized[index] == focused)
            {
                continue;
            }

            Recycle(index);
        }
    }

    private void RecycleRange(int startIndex, int count)
    {
        for (var i = startIndex; i < startIndex + count; ++i)
        {
            if (_realized.ContainsKey(i))
            {
                Recycle(i);
            }
        }
    }

    private void RecycleAll()
    {
        foreach (var index in _realized.Keys.ToArray())
        {
            Recycle(index);
        }

        _scrollToIndex = -1;
    }

    private void Recycle(int index)
    {
        var container = _realized[index];
        _realized.Remove(index);
        ItemContainerGenerator!.ClearItemContainer(container);
        container.SetCurrentValue(IsVisibleProperty, false);
        if (_recyclePool.Count < MaxPooledContainers)
        {
            _recyclePool.Push(container);
        }
        else
        {
            RemoveInternalChild(container);
        }
    }

    private void ShiftRealized(int fromIndex, int delta)
    {
        if (delta == 0)
        {
            return;
        }

        var shifted = _realized
            .Where(pair => pair.Key >= fromIndex)
            .OrderBy(pair => delta > 0 ? -pair.Key : pair.Key)
            .ToArray();
        foreach (var (index, container) in shifted)
        {
            _realized.Remove(index);
            _realized[index + delta] = container;
            ItemContainerGenerator!.ItemContainerIndexChanged(container, index, index + delta);
        }

        if (_scrollToIndex >= fromIndex)
        {
            _scrollToIndex += delta;
        }
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var viewport = e.EffectiveViewport.Intersect(new Rect(Bounds.Size));
        if (viewport == _viewport)
        {
            return;
        }

        _viewport = viewport;
        InvalidateMeasure();
    }
}

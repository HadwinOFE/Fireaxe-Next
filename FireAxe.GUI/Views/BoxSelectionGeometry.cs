using Avalonia;
using System;
using System.Collections.Generic;

namespace FireAxe.Views;

/// <summary>
/// Pure geometry / set logic for rubber-band (box) selection in
/// <see cref="AddonNodeExplorerView"/>. Kept free of controls so it can be
/// exercised without a GUI: the explorer view feeds it rectangles in items
/// panel ("content") coordinates and applies the resulting index sets to the
/// ListBox selection model.
/// Intersection is strict: a rectangle that only touches a cell edge, or has
/// zero area, selects nothing (matching Explorer's intersect-to-select).
/// </summary>
internal static class BoxSelectionGeometry
{
    /// <summary>Drag distance (DIP) before a blank-area press becomes a box selection.</summary>
    internal const double DragThreshold = 4;

    /// <summary>Distance from the ListBox top/bottom edge that triggers auto-scroll.</summary>
    internal const double AutoScrollEdge = 24;

    private const double AutoScrollMaxStep = 48;

    internal static Rect Normalize(Point start, Point current)
    {
        return new Rect(
            Math.Min(start.X, current.X),
            Math.Min(start.Y, current.Y),
            Math.Abs(current.X - start.X),
            Math.Abs(current.Y - start.Y));
    }

    internal static bool ExceedsDragThreshold(Point start, Point current)
    {
        var dx = current.X - start.X;
        var dy = current.Y - start.Y;
        return dx * dx + dy * dy > DragThreshold * DragThreshold;
    }

    internal static bool Intersects(Rect rect, Rect other)
    {
        return rect.Left < other.Right
            && rect.Right > other.Left
            && rect.Top < other.Bottom
            && rect.Bottom > other.Top;
    }

    /// <summary>
    /// Indexes of uniform tile cells intersecting <paramref name="rect"/>
    /// (content coordinates, cell (0,0) at the origin). Computed from
    /// geometry alone, so cells outside the viewport / not yet realized are
    /// included when auto-scroll grows the rectangle over them.
    /// </summary>
    internal static HashSet<int> TileIndexes(
        Rect rect, int columns, double cellWidth, double cellHeight, int itemCount)
    {
        var result = new HashSet<int>();
        if (columns <= 0 || cellWidth <= 0 || cellHeight <= 0 || itemCount <= 0
            || rect.Width <= 0 || rect.Height <= 0)
        {
            return result;
        }

        var rows = (itemCount + columns - 1) / columns;
        var firstColumn = Math.Clamp((int)Math.Floor(rect.Left / cellWidth), 0, columns - 1);
        var lastColumn = Math.Clamp((int)Math.Ceiling(rect.Right / cellWidth) - 1, 0, columns - 1);
        var firstRow = Math.Clamp((int)Math.Floor(rect.Top / cellHeight), 0, rows - 1);
        var lastRow = Math.Clamp((int)Math.Ceiling(rect.Bottom / cellHeight) - 1, 0, rows - 1);
        if (rect.Right <= 0 || rect.Bottom <= 0
            || rect.Left >= columns * cellWidth || rect.Top >= rows * cellHeight)
        {
            return result;
        }

        for (var row = firstRow; row <= lastRow; ++row)
        {
            for (var column = firstColumn; column <= lastColumn; ++column)
            {
                var index = row * columns + column;
                if (index < itemCount)
                {
                    result.Add(index);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Indexes whose last known container bounds intersect
    /// <paramref name="rect"/>. Used for the grid view and the WrapPanel
    /// fallback, where row heights vary; only containers that have been
    /// realized (scrolled into the viewport) have known bounds.
    /// </summary>
    internal static HashSet<int> ContainerIndexes(
        Rect rect, IReadOnlyDictionary<int, Rect> boundsByIndex)
    {
        var result = new HashSet<int>();
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return result;
        }

        foreach (var (index, bounds) in boundsByIndex)
        {
            if (Intersects(rect, bounds))
            {
                result.Add(index);
            }
        }

        return result;
    }

    /// <summary>
    /// Target selection for the current rectangle: the hit set alone, or its
    /// union with the pre-drag snapshot when a union modifier (Ctrl/Shift)
    /// was held at press time.
    /// </summary>
    internal static HashSet<int> MergeTarget(
        IReadOnlyCollection<int> hitIndexes, IReadOnlyCollection<int>? unionSnapshot)
    {
        var result = new HashSet<int>(hitIndexes);
        if (unionSnapshot is not null)
        {
            result.UnionWith(unionSnapshot);
        }

        return result;
    }

    /// <summary>Indexes to select / deselect to move from current to target.</summary>
    internal static (List<int> ToSelect, List<int> ToDeselect) Diff(
        IReadOnlyCollection<int> current, IReadOnlyCollection<int> target)
    {
        var currentSet = current as HashSet<int> ?? new HashSet<int>(current);
        var targetSet = target as HashSet<int> ?? new HashSet<int>(target);
        var toSelect = new List<int>();
        var toDeselect = new List<int>();
        foreach (var index in targetSet)
        {
            if (!currentSet.Contains(index))
            {
                toSelect.Add(index);
            }
        }

        foreach (var index in currentSet)
        {
            if (!targetSet.Contains(index))
            {
                toDeselect.Add(index);
            }
        }

        return (toSelect, toDeselect);
    }

    /// <summary>
    /// Vertical auto-scroll step for one timer tick, proportional to how far
    /// the pointer has entered the edge band (or beyond the viewport).
    /// Negative scrolls up, positive down, zero outside the bands.
    /// </summary>
    internal static double AutoScrollDelta(double pointerY, double viewportHeight)
    {
        if (viewportHeight <= 0)
        {
            return 0;
        }

        if (pointerY < AutoScrollEdge)
        {
            var depth = AutoScrollEdge - pointerY;
            return -Math.Min(AutoScrollMaxStep, 6 + depth * 0.75);
        }

        if (pointerY > viewportHeight - AutoScrollEdge)
        {
            var depth = pointerY - (viewportHeight - AutoScrollEdge);
            return Math.Min(AutoScrollMaxStep, 6 + depth * 0.75);
        }

        return 0;
    }
}

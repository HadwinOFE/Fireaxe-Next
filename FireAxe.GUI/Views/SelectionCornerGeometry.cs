using Avalonia;
using System;
using System.Collections.Generic;

namespace FireAxe.Views;

/// <summary>
/// Pure neighbor logic for the selected-item background in
/// <see cref="AddonNodeExplorerView"/>. Tiles/rows are tight-packed, so the
/// straight edges of adjacent selected items already connect; only the
/// rounded corners leave gaps. A selected item therefore keeps a rounded
/// corner only where neither side meeting at that corner has a selected
/// neighbor, which makes a contiguous selection render as one union
/// outline (square inner/concave corners, rounded outer corners) while an
/// isolated selection keeps the full radius on every corner.
/// Kept free of controls so it can be exercised without a GUI.
/// </summary>
internal static class SelectionCornerGeometry
{
    /// <summary>
    /// Radius of a corner with no selected neighbor on either adjacent
    /// side. Must match the ListBoxItem CornerRadius style setter in
    /// AddonNodeExplorerView.axaml; the view clears the local value
    /// instead of setting it when every corner keeps this radius, so the
    /// style stays the single source for the isolated-selection look.
    /// </summary>
    internal const double FullRadius = 15;

    /// <summary>
    /// Per-corner radius for the selected item at <paramref name="index"/>
    /// in a row-major layout with <paramref name="columns"/> columns
    /// (1 for the grid view, where only the up/down neighbors exist).
    /// Neighbor checks are pure index arithmetic: left/right never wrap
    /// across rows, and the down neighbor must exist in the item count
    /// (incomplete last row).
    /// </summary>
    internal static CornerRadius ForSelectedIndex(
        int index, IReadOnlySet<int> selectedIndexes, int columns, int itemCount)
    {
        if (index < 0 || index >= itemCount)
        {
            return new CornerRadius(FullRadius);
        }

        columns = Math.Max(1, columns);
        var column = index % columns;
        var hasLeft = column > 0 && selectedIndexes.Contains(index - 1);
        var hasRight = column < columns - 1 && selectedIndexes.Contains(index + 1);
        var hasUp = index - columns >= 0 && selectedIndexes.Contains(index - columns);
        var hasDown = index + columns < itemCount && selectedIndexes.Contains(index + columns);

        return new CornerRadius(
            topLeft: hasLeft || hasUp ? 0 : FullRadius,
            topRight: hasRight || hasUp ? 0 : FullRadius,
            bottomRight: hasRight || hasDown ? 0 : FullRadius,
            bottomLeft: hasLeft || hasDown ? 0 : FullRadius);
    }

    /// <summary>
    /// Column count of a WrapPanel (the tile-virtualization fallback,
    /// which realizes every container) from the realized containers' Y
    /// positions: the first (topmost) row holds one container per column,
    /// or every item when there are fewer items than columns. Returns 1
    /// when nothing is realized yet; the next layout pass recomputes.
    /// </summary>
    internal static int ColumnsFromFirstRow(IEnumerable<double> realizedContainerYs)
    {
        var firstRowY = double.PositiveInfinity;
        var ys = realizedContainerYs as ICollection<double> ?? new List<double>(realizedContainerYs);
        foreach (var y in ys)
        {
            firstRowY = Math.Min(firstRowY, y);
        }

        if (double.IsPositiveInfinity(firstRowY))
        {
            return 1;
        }

        var columns = 0;
        foreach (var y in ys)
        {
            if (Math.Abs(y - firstRowY) <= 0.5)
            {
                ++columns;
            }
        }

        return Math.Max(1, columns);
    }
}

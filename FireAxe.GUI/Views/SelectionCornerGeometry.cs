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
/// isolated selection keeps the full radius on every corner. The concave
/// vertices of that outline (three selected quadrants around a grid
/// vertex) still meet at a sharp 90-degree point, because the fillet
/// belongs to the unselected/empty quadrant, which no selected presenter
/// covers; <see cref="ConcaveVertices"/> enumerates them so the view can
/// draw a patch there.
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
    /// One concave vertex of the selection outline: the grid vertex at
    /// (<see cref="VertexColumn"/>, <see cref="VertexRow"/>) in cell
    /// units, whose unselected ("notch") quadrant lies in the
    /// (<see cref="NotchDirectionX"/>, <see cref="NotchDirectionY"/>)
    /// direction (each -1 or +1). <see cref="NotchHasItem"/> tells an
    /// unselected item in the notch from an empty slot (incomplete last
    /// row).
    /// </summary>
    internal readonly record struct ConcaveVertex(
        int VertexColumn,
        int VertexRow,
        int NotchDirectionX,
        int NotchDirectionY,
        bool NotchHasItem);

    /// <summary>
    /// Every grid vertex with exactly three selected quadrants, in
    /// row-major vertex order. A diagonal pinch (two opposite quadrants)
    /// is not concave and gets no patch: filling it would visually join
    /// two disjoint selections. Boundary vertices have at most two
    /// quadrants, so they never qualify; the single-column grid view
    /// therefore yields none. Neighbor checks are pure index arithmetic,
    /// as in <see cref="ForSelectedIndex"/>: left/right never wrap across
    /// rows, and a quadrant past the item count (incomplete last row) is
    /// an empty notch, not a selected one.
    /// </summary>
    internal static List<ConcaveVertex> ConcaveVertices(
        IReadOnlySet<int> selectedIndexes, int columns, int itemCount)
    {
        var result = new List<ConcaveVertex>();
        if (columns <= 1 || itemCount <= 0 || selectedIndexes.Count < 3)
        {
            return result;
        }

        // Only vertices touching a selected cell can have three selected
        // quadrants, so enumerate those instead of the whole grid.
        var candidates = new HashSet<(int Column, int Row)>();
        foreach (var index in selectedIndexes)
        {
            if (index < 0 || index >= itemCount)
            {
                continue;
            }

            var column = index % columns;
            var row = index / columns;
            candidates.Add((column, row));
            candidates.Add((column + 1, row));
            candidates.Add((column, row + 1));
            candidates.Add((column + 1, row + 1));
        }

        foreach (var (vertexColumn, vertexRow) in candidates)
        {
            // Quadrants in NW, NE, SW, SE order; the notch direction is
            // the quadrant's offset from the vertex.
            var selectedCount = 0;
            var notchDirectionX = 0;
            var notchDirectionY = 0;
            var notchHasItem = false;
            foreach (var (directionX, directionY) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
            {
                var cellColumn = directionX < 0 ? vertexColumn - 1 : vertexColumn;
                var cellRow = directionY < 0 ? vertexRow - 1 : vertexRow;
                var cellIndex = cellRow * columns + cellColumn;
                var hasItem = cellColumn >= 0 && cellColumn < columns
                    && cellRow >= 0 && cellIndex < itemCount;
                if (hasItem && selectedIndexes.Contains(cellIndex))
                {
                    ++selectedCount;
                }
                else
                {
                    notchDirectionX = directionX;
                    notchDirectionY = directionY;
                    notchHasItem = hasItem;
                }
            }

            if (selectedCount == 3)
            {
                result.Add(new ConcaveVertex(
                    vertexColumn, vertexRow,
                    notchDirectionX, notchDirectionY, notchHasItem));
            }
        }

        result.Sort(static (a, b) => a.VertexRow != b.VertexRow
            ? a.VertexRow.CompareTo(b.VertexRow)
            : a.VertexColumn.CompareTo(b.VertexColumn));
        return result;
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

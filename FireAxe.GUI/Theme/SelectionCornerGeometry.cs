namespace FireAxe.AwAUIApp.Theme;

internal readonly record struct TileRadii(double TopLeft, double TopRight, double BottomRight, double BottomLeft)
{
    public bool IsFull => TopLeft == SelectionCornerGeometry.FullRadius
        && TopRight == SelectionCornerGeometry.FullRadius
        && BottomRight == SelectionCornerGeometry.FullRadius
        && BottomLeft == SelectionCornerGeometry.FullRadius;
}

internal static class SelectionCornerGeometry
{
    internal const double FullRadius = 15;

    internal static TileRadii ForSelectedIndex(
        int index, IReadOnlySet<int> selectedIndexes, int columns, int itemCount)
    {
        if (index < 0 || index >= itemCount)
        {
            return new TileRadii(FullRadius, FullRadius, FullRadius, FullRadius);
        }

        columns = Math.Max(1, columns);
        int column = index % columns;
        bool hasLeft = column > 0 && selectedIndexes.Contains(index - 1);
        bool hasRight = column < columns - 1 && selectedIndexes.Contains(index + 1);
        bool hasUp = index - columns >= 0 && selectedIndexes.Contains(index - columns);
        bool hasDown = index + columns < itemCount && selectedIndexes.Contains(index + columns);

        return new TileRadii(
            TopLeft: hasLeft || hasUp ? 0 : FullRadius,
            TopRight: hasRight || hasUp ? 0 : FullRadius,
            BottomRight: hasRight || hasDown ? 0 : FullRadius,
            BottomLeft: hasLeft || hasDown ? 0 : FullRadius);
    }

    internal readonly record struct ConcaveVertex(
        int VertexColumn,
        int VertexRow,
        int NotchDirectionX,
        int NotchDirectionY,
        bool NotchHasItem);

    internal static List<ConcaveVertex> ConcaveVertices(
        IReadOnlySet<int> selectedIndexes, int columns, int itemCount)
    {
        var result = new List<ConcaveVertex>();
        if (columns <= 1 || itemCount <= 0 || selectedIndexes.Count < 3)
        {
            return result;
        }

        var candidates = new HashSet<(int Column, int Row)>();
        foreach (int index in selectedIndexes)
        {
            if (index < 0 || index >= itemCount) continue;
            int col = index % columns;
            int row = index / columns;
            candidates.Add((col, row));
            candidates.Add((col + 1, row));
            candidates.Add((col, row + 1));
            candidates.Add((col + 1, row + 1));
        }

        foreach (var (vc, vr) in candidates)
        {
            int selectedCount = 0;
            int ndx = 0, ndy = 0;
            bool notchHasItem = false;
            foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
            {
                int cc = dx < 0 ? vc - 1 : vc;
                int cr = dy < 0 ? vr - 1 : vr;
                int ci = cr * columns + cc;
                bool hasItem = cc >= 0 && cc < columns && cr >= 0 && ci < itemCount;
                if (hasItem && selectedIndexes.Contains(ci))
                {
                    selectedCount++;
                }
                else
                {
                    ndx = dx;
                    ndy = dy;
                    notchHasItem = hasItem;
                }
            }

            if (selectedCount == 3)
            {
                result.Add(new ConcaveVertex(vc, vr, ndx, ndy, notchHasItem));
            }
        }

        result.Sort(static (a, b) => a.VertexRow != b.VertexRow
            ? a.VertexRow.CompareTo(b.VertexRow)
            : a.VertexColumn.CompareTo(b.VertexColumn));
        return result;
    }
}

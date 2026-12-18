using System;

namespace FireAxe;

// Positions and work areas use desktop pixels. Client sizes and frame insets use DIPs.
internal readonly record struct WindowBounds(int? X, int? Y, double? Width, double? Height);
internal readonly record struct WorkArea(int X, int Y, int Width, int Height, double Scale)
{
    public bool Contains(int x, int y) =>
        x >= X && y >= Y && (long)x - X < Width && (long)y - Y < Height;
}

internal readonly record struct WindowLayout(
    int X, int Y, double Width, double Height, double MinWidth, double MinHeight)
{
    public const double MinimumWidth = 900;
    public const double MinimumHeight = 560;

    public static WindowLayout Restore(WindowBounds saved, WorkArea area, double frameWidth, double frameHeight)
    {
        var scale = double.IsFinite(area.Scale) && area.Scale > 0 ? area.Scale : 1;
        var validPosition = saved.X is int x && saved.Y is int y && area.Contains(x, y);

        (int position, double size, double minimum) Fit(int? position, double? size,
            int origin, int pixels, double frame, double minimum, double fallback)
        {
            var max = Math.Max(1, Math.Floor(pixels / scale - frame));
            minimum = Math.Min(minimum, max);
            var value = size is double n && double.IsFinite(n) ? n : fallback;
            value = Math.Clamp(value, minimum, max);
            var spare = Math.Max(0, pixels - (int)Math.Ceiling((value + frame) * scale));
            return (validPosition ? Math.Clamp(position!.Value, origin, origin + spare) : origin + spare / 2,
                value, minimum);
        }

        var horizontal = Fit(saved.X, saved.Width, area.X, area.Width, frameWidth, MinimumWidth, 1145);
        var vertical = Fit(saved.Y, saved.Height, area.Y, area.Height, frameHeight, MinimumHeight, 700);
        return new(horizontal.position, vertical.position, horizontal.size, vertical.size,
            horizontal.minimum, vertical.minimum);
    }

    public static WindowBounds Remember(WindowBounds previous, WindowBounds current, bool normal) =>
        normal && current.Width > 0 && current.Height > 0 ? current : previous;
}

internal static class ExplorerLayout
{
    public const double ListMinimum = 520;
    public const double DetailsMinimum = 320;
    public const double SplitterWidth = 4;
    public const double ToolbarWidth = 704;
    public const double FilterOverlayWidth = 600;

    public static double DetailsMaximum(double width) => Math.Max(DetailsMinimum, width - ListMinimum - SplitterWidth);
    public static bool UseMore(double listWidth) => listWidth < ToolbarWidth;
}

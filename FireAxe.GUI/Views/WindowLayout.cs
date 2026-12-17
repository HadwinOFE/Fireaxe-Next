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
    public const double MinimumWidth = 704;
    public const double MinimumHeight = 500;
    public const double HeaderWidth = 856;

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

internal enum DetailsPlacement { Hidden, Side, Below }

internal readonly record struct ExplorerLayout(bool Compact, bool PreferDetails, bool OpenBelow = false)
{
    // Leave space for the 250-DIP filter and a grid row with its enable action.
    public const double ListMinimum = 660;
    public const double DetailsMinimum = 360;
    public const double SplitterWidth = 6;
    public const double SplitWidth = ListMinimum + SplitterWidth + DetailsMinimum;
    // Longest English sort/view combination (468) + search (160 + 10) + options (56).
    public const double ToolbarWidth = 704;

    public DetailsPlacement Placement => (Compact, PreferDetails, OpenBelow) switch
    {
        (true, _, true) => DetailsPlacement.Below,
        (false, true, _) => DetailsPlacement.Side,
        _ => DetailsPlacement.Hidden,
    };

    public static bool UseMore(double explorerWidth, double listWidth) =>
        explorerWidth < SplitWidth || listWidth < ToolbarWidth;

    public ExplorerLayout Resize(double width) =>
        new(width < SplitWidth, PreferDetails, Compact && width < SplitWidth && OpenBelow);

    public ExplorerLayout Toggle() => Compact
        ? this with { OpenBelow = !OpenBelow }
        : this with { PreferDetails = !PreferDetails };
}

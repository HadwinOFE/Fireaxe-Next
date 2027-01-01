using AwAUI.UI;

namespace FireAxe.AwAUIApp.Views;

// The first exit owns the typed result until the final frame. Unmount cancels it.
internal sealed class DialogAnimation(UIClock clock, Element surface) : IDisposable
{
    private IDisposable? _frame;
    private Action? _finish;
    private TimeSpan _start;
    private float _opacity, _scale;
    private bool _disposed;
    internal bool Closing { get; private set; }

    internal void Enter()
    {
        _start = clock.Now;
        Tick();
    }

    internal void Exit(Action finish)
    {
        if (Closing || _disposed) return;
        Closing = true;
        _finish = finish;
        _frame?.Dispose();
        _start = clock.Now;
        var visual = surface.HasVisualOverride ? surface.VisualOverride : new VisualProps();
        _opacity = visual.Opacity;
        _scale = visual.ScaleX;
        surface.SetStyleOverride("pointer-events", "none");
        Tick();
    }

    // Invert the cubic's x coordinate before evaluating y (CSS cubic-bezier).
    private static float Ease(double time, double x1, double y1, double x2, double y2)
    {
        static double Curve(double u, double a, double b) =>
            u * (3 * (1 - u) * ((1 - u) * a + u * b) + u * u);

        if (time is 0 or 1) return (float)time;
        double low = 0, high = 1;
        for (int i = 0; i < 20; i++)
        {
            double u = (low + high) / 2;
            if (Curve(u, x1, x2) < time) low = u;
            else high = u;
        }
        return (float)Curve((low + high) / 2, y1, y2);
    }

    private void Tick()
    {
        _frame = null;
        if (_disposed) return;
        double elapsed = (clock.Now - _start).TotalMilliseconds;
        double t = Math.Clamp(elapsed / (Closing ? 130 : 190), 0, 1);
        float eased = Closing ? Ease(t, .3, 0, .8, .15) : Ease(t, .215, .61, .355, 1);
        float scale = Closing ? _scale + (.99f - _scale) * eased : .98f + .02f * eased;
        surface.SetVisualOverride(new VisualProps
        {
            Opacity = Closing ? _opacity * (1 - eased) : eased,
            ScaleX = scale, ScaleY = scale, OriginX = .5f, OriginY = .5f
        });
        if (t < 1) _frame = clock.ScheduleFrame(Tick);
        else if (!Closing) surface.ClearVisualOverride();
        else
        {
            var finish = _finish;
            _finish = null;
            finish?.Invoke();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _frame?.Dispose();
        _frame = null;
        _finish = null;
    }
}

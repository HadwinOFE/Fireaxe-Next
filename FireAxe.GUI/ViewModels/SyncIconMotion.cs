namespace FireAxe.ViewModels;

internal sealed class SyncIconMotion(TimeProvider clock)
{
    private const double Idle = 45, Busy = 360;
    private long? _last;
    private double _acceleration;
    public bool IsRunning => _last.HasValue;
    public bool IsPushing { get; private set; }
    public double Angle { get; private set; }
    public double Speed { get; private set; } = Idle;

    public void Stop() => _last = null;

    public void Start(bool pushing)
    {
        if (IsRunning && pushing == IsPushing) return;
        // Finish the previous interval even if a short push fits between two frames.
        if (IsRunning) Advance();
        else _last = clock.GetTimestamp();
        IsPushing = pushing;
    }

    public void Advance()
    {
        if (_last is not { } last) return;
        long now = clock.GetTimestamp();
        double dt = clock.GetElapsedTime(last, now).TotalSeconds;
        _last = now;
        if (dt <= 0) return;

        double target = IsPushing ? Busy : Idle;
        double offset = Speed - target;
        double degrees = target * dt;
        if (offset != 0 || _acceleration != 0)
        {
            // Exact damped spring on angular speed. Equal decay and oscillation rates
            // give a small (~4.3%) overshoot, keeping the arrows clockwise on slowdown.
            const double rate = 16;
            var (sin, cos) = Math.SinCos(rate * dt);
            double decay = Math.Exp(-rate * dt);
            double slope = _acceleration / rate;
            double next = decay * (offset * cos + (slope + offset) * sin);
            double nextSlope = decay * (slope * cos - (slope + 2 * offset) * sin);
            // Integrate the same curve over the frame, independent of refresh rate.
            degrees += (offset - next + (slope - nextSlope) / 2) / rate;
            if (Math.Abs(next) + Math.Abs(nextSlope) < 0.001) next = nextSlope = 0;
            Speed = target + next;
            _acceleration = rate * nextSlope;
        }
        Angle = (Angle + degrees) % 360;
    }
}

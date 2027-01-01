using AwAUI.UI;
using FireAxe.Views;

namespace FireAxe.AwAUIApp.Platform;

internal enum NoticeActionStyle { Primary, Ghost }

// Lifetime belongs to the queue. A mounted card can retain its slot while it animates out.
internal sealed class NoticeService(UIClock clock) : INoticeSink, IDisposable
{
    private readonly List<Notice> _active = new(ResultNoticeQueue.Limit);
    private readonly LinkedList<Notice> _pending = new();
    private int _slots = ResultNoticeQueue.Limit;
    private Notice? _autoPushSuccess;
    private bool _disposed;

    public IReadOnlyList<Notice> Active => _active;
    public event Action? Changed;

    public void Show(string text, Action? undo = null, bool statusBarFallback = false,
        NoticeKind kind = NoticeKind.Success, TimeSpan? duration = null, string? details = null,
        bool canDismiss = true, Action? onExpire = null) =>
        Enqueue(new Notice(this, clock, text, undo, statusBarFallback, kind, duration, onExpire)
            { Details = details, CanDismiss = canDismiss });

    internal void ShowAutoPushSuccess(string text, bool fallback)
    {
        if (_autoPushSuccess is { Closing: false } current) current.Renew(text);
        else Enqueue(_autoPushSuccess = new Notice(this, clock, text, null, fallback, NoticeKind.Success));
    }

    internal Notice ShowAction(string text, string label, Action action, bool fallback,
        NoticeKind kind = NoticeKind.Success, NoticeActionStyle style = NoticeActionStyle.Ghost,
        string? details = null, double? progress = null, TimeSpan? duration = null, bool canDismiss = true)
    {
        var notice = new Notice(this, clock, text, action, fallback, kind, duration)
        {
            ActionLabel = label, ActionStyle = style, Details = details, CanDismiss = canDismiss
        };
        notice.SetProgress(progress);
        Enqueue(notice);
        return notice;
    }

    internal void SetAvailableHeight(double height)
    {
        int slots = ResultNoticeQueue.Slots(height);
        if (_slots == slots || _disposed) return;
        _slots = slots;
        while (_active.Count > slots)
        {
            var last = _active[^1];
            _active.RemoveAt(_active.Count - 1);
            last.Suspend();
            if (!last.Closing) _pending.AddFirst(last);
        }
        FillSlots();
    }

    private void Enqueue(Notice notice)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pending.AddLast(notice);
        if (_active.Count < _slots) FillSlots();
    }

    private void FillSlots()
    {
        while (_active.Count < _slots && _pending.First is { } first)
        {
            _pending.RemoveFirst();
            _active.Add(first.Value);
            first.Value.Start();
        }
        Changed?.Invoke();
    }

    private void Remove(Notice notice)
    {
        if (_autoPushSuccess == notice) _autoPushSuccess = null;
        if (_active.Remove(notice)) FillSlots();
        else _pending.Remove(notice);
    }

    public void Dispose()
    {
        _disposed = true;
        Changed = null;
        _autoPushSuccess = null;
        foreach (var notice in _active) notice.Stop();
        foreach (var notice in _pending) notice.Stop();
        _active.Clear();
        _pending.Clear();
    }

    internal sealed class Notice(NoticeService owner, UIClock clock, string text, Action? undo, bool fallback,
        NoticeKind kind, TimeSpan? duration = null, Action? expire = null)
    {
        private IDisposable? _timer;
        private TimeSpan _deadline;
        private TimeSpan? _remaining;
        private bool _hovered, _focused, _visible;
        private Action? _undo = undo;
        private Action? _expire = expire;
        internal event Action? ClockChanged;
        internal event Action? Dismissing;

        public string? ActionLabel { get; init; }
        public NoticeActionStyle ActionStyle { get; init; } = NoticeActionStyle.Primary;
        public string Text { get; private set; } = text;
        public string? Details { get; init; }
        public bool CanDismiss { get; init; } = true;
        public bool Closing { get; private set; }
        public NoticeKind Kind => kind;
        public double? Progress { get; private set; }
        public bool StatusBarFallback => fallback;
        public bool CanUndo => _undo != null;
        public bool Paused => _hovered || _focused;
        public TimeSpan Duration { get; } = duration ?? TimeSpan.FromMilliseconds(
            undo == null ? ResultNoticeQueue.Lifetime : ResultNoticeQueue.UndoLifetime);
        public TimeSpan Remaining => _timer == null ? _remaining ?? Duration
            : TimeSpan.FromTicks(Math.Max(0, (_deadline - clock.Now).Ticks));

        internal void SetProgress(double? value)
        {
            if (Closing) return;
            Progress = value is double ratio && double.IsFinite(ratio) ? Math.Clamp(ratio, 0, 1) : null;
            ClockChanged?.Invoke();
        }

        internal void Renew(string message)
        {
            if (Closing) return;
            Text = message;
            _remaining = Duration;
            _timer?.Dispose();
            _timer = null;
            if (_visible) Start();
            ClockChanged?.Invoke();
            owner.Changed?.Invoke();
        }

        internal void Start()
        {
            _visible = true;
            if (Paused || Closing) return;
            var delay = Remaining;
            _deadline = clock.Now + delay;
            _timer = clock.Schedule(delay, Dismiss);
        }

        private void Pause()
        {
            _remaining = Remaining;
            _timer?.Dispose();
            _timer = null;
        }

        internal void Suspend()
        {
            _visible = false;
            Pause();
            _hovered = _focused = false;
            ClockChanged?.Invoke();
        }

        public void SetHovered(bool value) => SetPause(ref _hovered, value);
        public void SetFocused(bool value) => SetPause(ref _focused, value);

        private void SetPause(ref bool reason, bool value)
        {
            if (!_visible || Closing || reason == value) return;
            bool paused = Paused;
            reason = value;
            if (paused == Paused) return;
            if (Paused) Pause();
            else Start();
            ClockChanged?.Invoke();
        }

        public void Dismiss()
        {
            if (Closing) return;
            var commit = _expire;
            var exit = Dismissing;
            Stop();
            if (exit != null && _visible) exit();
            else CompleteExit();
            commit?.Invoke();
        }

        internal void CompleteExit()
        {
            if (Closing) owner.Remove(this);
        }

        public void Undo()
        {
            if (!_visible || _undo is not { } callback || Remaining <= TimeSpan.Zero) return;
            _expire = null;
            Dismiss();
            callback();
        }

        internal void Stop()
        {
            Closing = true;
            _undo = null;
            _expire = null;
            Dismissing = null;
            _timer?.Dispose();
            _timer = null;
            _remaining = TimeSpan.Zero;
            ClockChanged?.Invoke();
            ClockChanged = null;
        }
    }
}

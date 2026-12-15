using System;
using System.Collections.Generic;

namespace FireAxe.Views;

internal enum NoticeKind { Success, Info, Warning }
internal enum NoticeOperation { Update, Import, Export, ScanAll, ScanSelection, ScanAddon, Convert }

// Measured in DIP and monotonic milliseconds. No UI timers or controls in the queue.
internal sealed class ResultNoticeQueue
{
    internal const int Width = 336, Height = 80, Pitch = Height + 10, Inset = 16;
    internal const int Lifetime = 5000, UndoLifetime = 8000, FeedbackLifetime = 4000;
    internal const int Limit = 3;

    internal static int Slots(double width, double clearHeight)
    {
        if (width < Width + 2 * Inset) return 0;
        return Math.Clamp((int)Math.Floor((clearHeight - 2 * Inset + Pitch - Height) / Pitch), 0, Limit);
    }

    // The incomplete last row only occupies the notification column if it reaches it.
    internal static double TileBottom(int count, int columns, double cellWidth, double cellHeight,
        double left, double top, double columnLeft)
    {
        int last = count - 1;
        int rows = last / columns;
        if (left + (last % columns + 1) * cellWidth > columnLeft) rows++;
        return top + rows * cellHeight;
    }

    internal sealed class Entry(string text, int duration, Action? undo = null)
    {
        public string Text { get; } = text;
        public int Duration { get; } = duration;
        public double Remaining { get; internal set; } = duration;
        public bool Paused { get; set; }
        public bool Closing { get; private set; }
        public Action? Undo { get; private set; } = undo;
        public Action? Retry { get; internal set; }
        public NoticeOperation? Operation { get; init; }
        public NoticeKind Kind { get; init; }
        public string? Details { get; init; }
        public string? ActionLabel { get; init; }
        public Action? Open { get; internal set; }
        internal Action? Commit { get; set; }
        internal double ExitElapsed;

        public void Dismiss()
        {
            Closing = true;
            Undo = null;
            Retry = null;
            Open = null;
            var commit = Commit;
            Commit = null;
            commit?.Invoke();
        }
    }

    private readonly List<Entry> _items = new();
    private Entry? _recursive;
    private double _reflowRemaining;
    public int Count => _items.Count;
    public int Shown { get; private set; }
    public bool NeedsFrame
    {
        get
        {
            if (_reflowRemaining > 0) return true;
            for (int i = 0; i < Shown; i++)
                if (!_items[i].Paused || _items[i].Closing) return true;
            return false;
        }
    }
    public Entry this[int index] => _items[index];
    public bool IsShown(Entry entry) => _items.IndexOf(entry, 0, Shown) >= 0;
    public void Enqueue(string text, NoticeKind kind = NoticeKind.Success, string? details = null,
        string? actionLabel = null, Action? open = null)
    {
        // Only collapse consecutive, identical informational messages. Separate
        // operations may have identical summaries but different paths or reports.
        if (kind == NoticeKind.Info && details == null && open == null && _items.Count > 0
            && _items[^1] is { Kind: NoticeKind.Info, Closing: false, Details: null, Open: null } last
            && last.Text == text)
        {
            last.Remaining = last.Duration;
            return;
        }
        _items.Add(new Entry(text, Lifetime) { Kind = kind, Details = details, ActionLabel = actionLabel, Open = open });
    }

    public void SetOperation(NoticeOperation operation, string text, string? details = null, Action? retry = null)
    {
        ClearOperation(operation);
        _items.Add(new Entry(text, Lifetime)
        {
            Operation = operation,
            Kind = details is null ? NoticeKind.Success : NoticeKind.Warning,
            Details = details,
            Retry = retry
        });
    }

    // A new attempt supersedes its previous warning, even while queued.
    public bool ClearOperation(NoticeOperation operation)
    {
        int index = _items.FindIndex(item => item.Operation == operation);
        if (index < 0) return false;
        return Remove(_items[index]);
    }

    // Keep the explanation available when its original target is no longer current.
    public bool DisableRetry(NoticeOperation operation)
    {
        foreach (var item in _items)
        {
            if (item.Operation != operation || item.Retry is null) continue;
            item.Retry = null;
            return true;
        }
        return false;
    }

    public Action? TakeRetry(Entry entry)
    {
        if (entry.Closing || !IsShown(entry) || entry.Retry is not { } retry) return null;
        entry.Dismiss();
        return retry;
    }

    // Keep independent deletion batches ahead of passive results, without
    // replacing an existing undo or charging time to a queued batch.
    public Entry AddDeletion(string text, Action undo, Action commit, NoticeKind kind = NoticeKind.Success)
    {
        var entry = new Entry(text, UndoLifetime, undo) { Commit = commit, Kind = kind };
        int index = 0;
        while (index < Count && _items[index].Undo != null) index++;
        _items.Insert(index, entry);
        if (index < Shown) Shown++;
        _reflowRemaining = 0;
        return entry;
    }

    public bool Remove(Entry entry)
    {
        int index = _items.IndexOf(entry);
        if (index < 0) return false;
        entry.Dismiss();
        _items.RemoveAt(index);
        if (index < Shown) Shown--;
        if (entry == _recursive) _recursive = null;
        return true;
    }

    // Keep just the latest recursive undo.
    public void SetRecursive(string text, Action? undo, bool unchanged = false)
    {
        if (unchanged && _recursive?.Undo != null) return;
        ClearRecursive();
        _recursive = new Entry(text, undo == null ? FeedbackLifetime : UndoLifetime, undo);
        _items.Insert(0, _recursive);
        _reflowRemaining = 0;
        Shown++;
    }

    public void ClearRecursive()
    {
        if (_recursive != null) Remove(_recursive);
    }

    public void Undo(Entry entry)
    {
        if (!IsShown(entry) || entry.Undo is not { } undo) return;
        entry.Commit = null;
        Remove(entry);
        undo();
    }

    // The view owns interpolation. Only track when a closing slot or moving row
    // is free for the next message. No queued message spends its lifetime waiting.
    public bool Advance(double elapsed, int slots, bool active, bool motion,
        double enterMs = 200, double exitMs = 150)
    {
        bool changed = false;
        int capacity = Math.Max(1, Math.Min(slots, Limit));
        bool animate = motion && slots > 0;
        _reflowRemaining = animate && capacity >= Shown ? Math.Max(0, _reflowRemaining - elapsed) : 0;
        for (int i = Shown - 1; i >= 0; i--)
        {
            var item = _items[i];
            if (item.Closing)
                item.ExitElapsed += elapsed;
            else if (active && !item.Paused)
            {
                item.Remaining = Math.Max(0, item.Remaining - elapsed);
                if (item.Remaining == 0)
                {
                    item.Dismiss();
                    changed = true;
                }
            }

            if (!item.Closing || (animate && i < slots && item.ExitElapsed < exitMs)) continue;
            _items.RemoveAt(i);
            if (_recursive == item) _recursive = null;
            Shown--;
            changed = true;
            if (animate && i < Shown) _reflowRemaining = enterMs;
        }

        if (Shown == 0) _reflowRemaining = 0;
        int next = Math.Min(capacity, _reflowRemaining > 0 ? Shown : Count);
        changed |= Shown != next;
        Shown = next;
        return changed;
    }
}

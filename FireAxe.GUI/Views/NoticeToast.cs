using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.Resources;
using FireAxe.Views;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class NoticeToast : Component
{
    public required NoticeService.Notice Notice { get; set; }
    public required string UndoLabel { get; set; }
    public bool Animations { get; set; } = true;
    public int Row { get; set; }

    private readonly Ref<Element> _toast = new(), _fill = new();
    private IDisposable? _frame;
    private TimeSpan _start, _moveStart;
    private float? _top;
    private float _offset, _translation, _exitOpacity;
    private bool _entering, _exiting, _hadAction;
    private UIHost? _waitingForWindow;
    private string? _message;
    private UIClock Clock => Root!.Clock!;

    protected override void OnMount()
    {
        Notice.ClockChanged += RefreshClock;
        Notice.Dismissing += Exit;
        Root!.Host!.WindowStateChanged += WindowChanged;
        Root.Host.WindowActivated += Activated;
        _start = Clock.Now;
        _entering = Animations;
        Place();
    }

    private void WindowChanged(WindowState state) => RefreshClock();
    private void Activated(bool active) => RefreshClock();

    private void ResumeWhenVisible(UIHost host)
    {
        if (!host.Window.IsVisible || host.Window.WindowState == WindowState.Minimized) return;
        RefreshClock();
    }

    private void StopWaiting()
    {
        if (_waitingForWindow == null) return;
        _waitingForWindow.FrameCompleted -= ResumeWhenVisible;
        _waitingForWindow = null;
    }

    // Use untransformed positions after layout. The previous visual offset can be
    // nonzero when a second card closes before the first reflow has settled.
    private void Place()
    {
        if (!IsMounted || _toast.Current is not { } card) return;
        float top = card.BoundingRect.Top;
        if (_top is float previous && previous != top && Animations)
        {
            _offset = previous - top + _translation;
            _moveStart = Clock.Now;
        }
        _top = top;
        RefreshClock();
    }

    private void Exit()
    {
        if (!Animations || !IsMounted || _toast.Current is not { } card)
        {
            Notice.CompleteExit();
            return;
        }
        _exitOpacity = card.HasVisualOverride ? card.VisualOverride.Opacity : 1;
        _exiting = true;
        _entering = false;
        _start = Clock.Now;
        Invalidate();
        RefreshClock();
    }

    private void RefreshClock()
    {
        _frame?.Dispose();
        _frame = null;
        StopWaiting();
        if (!IsMounted || Notice.Closing && !_exiting) return;
        if (_message != Notice.Text) Invalidate();
        Tick();
    }

    private void Tick()
    {
        _frame = null;
        if (!IsMounted || _toast.Current is not { } card) return;
        var window = Root!.Host!.Window;
        if (!window.IsVisible || window.WindowState == WindowState.Minimized)
        {
            // Show without activation may produce a frame without an activation event.
            _waitingForWindow = Root.Host;
            _waitingForWindow.FrameCompleted += ResumeWhenVisible;
            return;
        }
        var now = Clock.Now;
        if (!_exiting)
        {
            double ratio = Notice.Progress ?? Notice.Remaining.TotalMilliseconds / Math.Max(1, Notice.Duration.TotalMilliseconds);
            _fill.Current?.SetVisualOverride(new VisualProps { ScaleX = (float)Math.Clamp(ratio, 0, 1), OriginX = 1 });
        }

        if (!Animations)
        {
            _entering = false;
            _offset = _translation = 0;
            card.ClearVisualOverride();
            if (_exiting) { Notice.CompleteExit(); return; }
        }
        else if (_entering || _exiting || _offset != 0)
        {
            float opacity = 1;
            if (_exiting)
            {
                float t = (float)(now - _start).TotalMilliseconds / 150;
                if (t >= 1) { Notice.CompleteExit(); return; }
                opacity = _exitOpacity * (1 - t * t * t);
            }
            else if (_entering)
            {
                opacity = 1 - EaseRemaining(now - _start);
                _entering = opacity < 1;
            }
            _translation = _offset * EaseRemaining(now - _moveStart);
            if (_translation == 0) _offset = 0;
            card.SetVisualOverride(new VisualProps
            {
                TranslateX = 20 * (1 - opacity), TranslateY = _translation, Opacity = opacity
            });
        }
        if (_entering || _exiting || _offset != 0 || !Notice.Paused && Notice.Progress == null)
            _frame = Clock.ScheduleFrame(Tick);
    }

    private static float EaseRemaining(TimeSpan elapsed)
    {
        float t = Math.Clamp(1 - (float)elapsed.TotalMilliseconds / 200, 0, 1);
        return t * t * t;
    }

    protected override void OnUnmount()
    {
        StopWaiting();
        _frame?.Dispose();
        _frame = null;
        if (Root?.Host is { } host)
        {
            host.WindowStateChanged -= WindowChanged;
            host.WindowActivated -= Activated;
        }
        Notice.ClockChanged -= RefreshClock;
        Notice.Dismissing -= Exit;
        Notice.SetHovered(false);
        Notice.SetFocused(false);
        if (_exiting) Notice.CompleteExit();
    }

    private Div Button(string css, string label, Action action, Node child) => new()
    {
        Class = css, Role = Role.Button, AriaLabel = label, TabIndex = _exiting ? -1 : 0,
        AriaDisabled = _exiting,
        OnClick = e => { e.StopPropagation(); if (!Notice.Closing) action(); },
        OnKeyDown = e =>
        {
            if (e.Key is not ("Enter" or " ")) return;
            e.PreventDefault();
            e.StopPropagation();
            if (!Notice.Closing) action();
        },
        Children = { child }
    };

    protected override Node Build()
    {
        var (kind, icon) = Notice.Kind switch
        {
            NoticeKind.Success => ("success", Icons.Checkmark),
            NoticeKind.Warning => ("warning", Icons.Warning),
            _ => ("info", Icons.Info)
        };
        _message = Notice.Text;
        var row = new Div
        {
            Class = "fa-toast-row",
            Children =
            {
                new Div { Class = "fa-toast-badge", Children = { Icons.Make(icon, 16) } },
                new C.ToolTip
                {
                    Content = Notice.Details ?? Notice.Text,
                    Children = new NodeList([new Div
                    {
                        Class = "fa-toast-message",
                        Children = { new TextBlock(Notice.Text) { Class = "fa-toast-text" } }
                    }])
                }
            }
        };
        if (Notice.CanUndo || _exiting && _hadAction)
        {
            _hadAction = true;
            var label = Notice.ActionLabel ?? UndoLabel;
            row.Children.Add(Button(Notice.ActionStyle == NoticeActionStyle.Primary
                ? "fa-toast-action primary" : "fa-toast-action ghost", label, Notice.Undo, new TextBlock(label)));
        }
        if (Notice.CanDismiss)
            row.Children.Add(Button("fa-toast-dismiss", Texts.Dismiss, Notice.Dismiss, Icons.Make(Icons.Dismiss, 14)));

        Root?.RequestAfterLayout(Place);
        return new Div
        {
            Class = "fa-toast fa-toast-" + kind + (_exiting ? " exiting" : ""), Ref = _toast,
            TabIndex = _exiting ? -1 : 0, AriaLabel = Notice.Text,
            OnPointerEnter = _ => Notice.SetHovered(true),
            OnPointerLeave = _ => Notice.SetHovered(false),
            OnFocusIn = _ => Notice.SetFocused(true),
            OnFocusOut = _ => Notice.SetFocused(false),
            OnKeyDown = e =>
            {
                if (e.Key is not ("Escape" or "Enter")) return;
                e.StopPropagation();
                e.PreventDefault();
                if (e.Key == "Escape" && Notice.CanDismiss) Notice.Dismiss();
                if (e.Key == "Enter") Notice.Undo();
            },
            Children =
            {
                row,
                new Div { Class = "fa-toast-track", Children = { new Div { Ref = _fill, Class = "fa-toast-fill" } } }
            }
        };
    }
}

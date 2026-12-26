using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;

namespace FireAxe.Views;

public sealed class HeaderMenuButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);
    internal Action? PinOpen { get; set; }

    protected override void OnClick()
    {
        // Button.OnClick toggles the flyout before raising Click. Promote a
        // hover popup in place so it never closes and reopens on the first click.
        if (Flyout is Flyout { IsOpen: true, ShowMode: FlyoutShowMode.Transient } && PinOpen != null)
        {
            PinOpen();
            return;
        }
        base.OnClick();
    }
}

// One pending action across all four menus. Native popups are separate visual
// roots, so include the presenter padding when crossing the gap from the bar.
internal sealed class HeaderMenuHover(Window owner, Control bar, Func<bool> available)
{
    private IDisposable? _pending;
    private PopupFlyoutBase? _open;
    private Func<bool>? _focusFirst;
    private bool _switching;
    private bool _keyboard;
    private bool _closed;

    public void Attach(HeaderMenuButton button, Flyout flyout, Func<bool> focusFirst, Func<bool> launched)
    {
        flyout.OverlayInputPassThroughElement = bar;
        button.PinOpen = () =>
        {
            CancelPending();
            flyout.ShowMode = FlyoutShowMode.Standard;
            focusFirst();
        };
        button.PointerEntered += (_, e) =>
        {
            if (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
                Enter(button, flyout);
        };
        button.PointerExited += (_, e) =>
        {
            if (e.Pointer.Type == PointerType.Mouse) Leave();
        };
        button.AddHandler(InputElement.PointerPressedEvent, (_, _) => CancelPending(), RoutingStrategies.Tunnel);
        FlyoutPresenter? presenter = null;
        flyout.Opening += (_, _) =>
        {
            CancelPending();
            if (_open != null && _open != flyout)
            {
                _switching = true;
                try { _open.Hide(); }
                finally { _switching = false; }
            }
        };
        flyout.Opened += (_, _) =>
        {
            _open = flyout;
            _focusFirst = focusFirst;
            _keyboard = false;
            presenter = (flyout.Content as Control)?.FindAncestorOfType<FlyoutPresenter>();
            if (presenter != null)
            {
                presenter.PointerEntered += PanelEntered;
                presenter.PointerExited += PanelExited;
                presenter.AddHandler(InputElement.KeyDownEvent, PanelKeyDown, RoutingStrategies.Tunnel);
            }
            if (flyout.ShowMode == FlyoutShowMode.Standard)
                Dispatcher.UIThread.Post(() => { if (flyout.IsOpen) focusFirst(); }, DispatcherPriority.Input);
        };
        flyout.Closed += (_, _) =>
        {
            if (presenter != null)
            {
                presenter.PointerEntered -= PanelEntered;
                presenter.PointerExited -= PanelExited;
                presenter.RemoveHandler(InputElement.KeyDownEvent, PanelKeyDown);
                presenter = null;
            }
            if (_open == flyout)
            {
                CancelPending();
                _open = null;
                _focusFirst = null;
            }
            if (!_switching && !_closed && !launched() && owner.IsVisible
                && (_keyboard || flyout.ShowMode == FlyoutShowMode.Standard)) button.Focus();
            flyout.ShowMode = FlyoutShowMode.Standard;
            _keyboard = false;
        };
    }

    private void PanelKeyDown(object? sender, KeyEventArgs e)
    {
        CancelPending();
        _keyboard = true;
    }

    private void PanelEntered(object? sender, PointerEventArgs e)
    {
        CancelPending();
        _keyboard = false;
    }

    private void PanelExited(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse) Leave();
    }

    private void Enter(Button button, Flyout flyout)
    {
        CancelPending();
        if (_open?.ShowMode == FlyoutShowMode.Standard) return;
        _keyboard = false;
        if (!available() || flyout.IsOpen || _closed) return;
        _pending = DispatcherTimer.RunOnce(() =>
        {
            _pending = null;
            if (_closed || !available() || !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) return;
            flyout.ShowMode = FlyoutShowMode.Transient;
            flyout.ShowAt(button);
        }, TimeSpan.FromMilliseconds(_open == null ? 180 : 80));
    }

    private void Leave()
    {
        CancelPending();
        if (_open?.ShowMode != FlyoutShowMode.Transient || _keyboard || _closed) return;
        _pending = DispatcherTimer.RunOnce(Dismiss, TimeSpan.FromMilliseconds(160));
    }

    public void WindowKeyDown(KeyEventArgs e)
    {
        CancelPending();
        if (e.Handled || _open?.ShowMode != FlyoutShowMode.Transient || _keyboard) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Down or Key.Tab)
        {
            _keyboard = e.Handled = _focusFirst?.Invoke() == true;
        }
    }

    public void CancelPending()
    {
        _pending?.Dispose();
        _pending = null;
    }

    public void Dismiss()
    {
        CancelPending();
        _open?.Hide();
    }

    public void Close()
    {
        _closed = true;
        Dismiss();
    }
}

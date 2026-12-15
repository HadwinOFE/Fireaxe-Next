using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FireAxe.Views;

public partial class SettingsHelpLabel : UserControl
{
    public static readonly StyledProperty<string?> CaptionProperty =
        AvaloniaProperty.Register<SettingsHelpLabel, string?>(nameof(Caption));
    public static readonly StyledProperty<string?> HelpTitleProperty =
        AvaloniaProperty.Register<SettingsHelpLabel, string?>(nameof(HelpTitle));
    public static readonly StyledProperty<string?> HelpTextProperty =
        AvaloniaProperty.Register<SettingsHelpLabel, string?>(nameof(HelpText));

    public string? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public string? HelpTitle
    {
        get => GetValue(HelpTitleProperty);
        set => SetValue(HelpTitleProperty, value);
    }

    public string? HelpText
    {
        get => GetValue(HelpTextProperty);
        set => SetValue(HelpTextProperty, value);
    }

    // Re-entering during the fade cancels the pending close without a second hover delay.
    private readonly DispatcherTimer _show = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _close = new();
    private bool _keyboardFocus;

    public SettingsHelpLabel()
    {
        InitializeComponent();
        // Keep the hover target in the same input root. The overlay's own
        // presenter (including its transparent margin) must also pass input through.
        card.AttachedToVisualTree += (_, _) =>
        {
            if (card.FindAncestorOfType<OverlayPopupHost>() is { } host)
                host.IsHitTestVisible = false;
        };
        _show.Tick += (_, _) => ShowTip();
        _close.Tick += CloseTip;
        // Don't let the form label forward help clicks to the setting itself.
        target.PointerPressed += (_, e) => e.Handled = true;
        target.PointerEntered += (_, _) =>
        {
            if (tip.IsOpen)
                ShowTip();
            else
                _show.Start();
        };
        target.PointerExited += (_, _) =>
        {
            if (!_keyboardFocus)
                HideTip();
        };
        target.GotFocus += (_, e) =>
        {
            _keyboardFocus = e.NavigationMethod != NavigationMethod.Pointer;
            if (_keyboardFocus)
                ShowTip();
        };
        target.LostFocus += (_, _) =>
        {
            _keyboardFocus = false;
            if (!target.IsPointerOver)
                HideTip();
        };
        target.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && (tip.IsOpen || _show.IsEnabled))
            {
                HideTip();
                e.Handled = true;
            }
        };
        AttachedToVisualTree += (_, e) =>
        {
            if (e.RootVisual is Window window)
                window.Deactivated += CloseTip;
        };
        DetachedFromVisualTree += (_, e) =>
        {
            if (e.RootVisual is Window window)
                window.Deactivated -= CloseTip;
            CloseTip(this, e);
        };
    }

    private void ShowTip()
    {
        _show.Stop();
        _close.Stop();
        tip.IsOpen = true;
        card.Opacity = 1;
    }

    private void HideTip()
    {
        _show.Stop();
        if (!tip.IsOpen)
            return;

        card.Opacity = 0;
        if (Motion.IsEnabled && this.FindResource("duration_normal") is TimeSpan duration)
        {
            _close.Interval = duration;
            _close.Start();
        }
        else
            tip.IsOpen = false;
    }

    private void CloseTip(object? sender, EventArgs e)
    {
        _show.Stop();
        _close.Stop();
        card.Opacity = 0;
        tip.IsOpen = false;
    }
}

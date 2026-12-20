using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FireAxe.Views;

public partial class ToolWindowHeader : UserControl
{
    public static readonly StyledProperty<Geometry?> IconDataProperty =
        AvaloniaProperty.Register<ToolWindowHeader, Geometry?>(nameof(IconData));
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<ToolWindowHeader, string?>(nameof(Title));
    public static readonly StyledProperty<string?> HelpTitleProperty =
        AvaloniaProperty.Register<ToolWindowHeader, string?>(nameof(HelpTitle));
    public static readonly StyledProperty<string?> HelpTextProperty =
        AvaloniaProperty.Register<ToolWindowHeader, string?>(nameof(HelpText));
    public static readonly StyledProperty<object?> RightContentProperty =
        AvaloniaProperty.Register<ToolWindowHeader, object?>(nameof(RightContent));

    public Geometry? IconData
    {
        get => GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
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

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    private readonly DispatcherTimer _show = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _close = new();
    private bool _keyboardFocus;
    private Window? _window;

    public ToolWindowHeader()
    {
        InitializeComponent();
        card.AttachedToVisualTree += (_, _) =>
        {
            if (card.FindAncestorOfType<OverlayPopupHost>() is { } host)
                host.IsHitTestVisible = false;
        };
        _show.Tick += (_, _) => ShowTip();
        _close.Tick += CloseTip;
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
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                _window = window;
                window.Deactivated += CloseTip;
                // Hover does not move focus, so Escape can originate elsewhere.
                window.AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
            }
        };
        DetachedFromVisualTree += (_, e) =>
        {
            if (_window is { } window)
            {
                window.Deactivated -= CloseTip;
                window.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
                _window = null;
            }
            _keyboardFocus = false;
            CloseTip(this, e);
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty || change.Property == HelpTitleProperty)
        {
            tipTitle.Text = string.IsNullOrWhiteSpace(HelpTitle) ? Title : HelpTitle;
            AutomationProperties.SetName(target, tipTitle.Text);
        }
        if (change.Property == HelpTextProperty)
        {
            target.IsVisible = !string.IsNullOrWhiteSpace(HelpText);
            if (!target.IsVisible)
                CloseTip(this, EventArgs.Empty);
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (tip.IsOpen || _show.IsEnabled))
        {
            HideTip();
            e.Handled = true;
        }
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

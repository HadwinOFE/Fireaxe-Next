using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Metadata;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.Views;

public class HeaderMenuPanel : UserControl
{
    public const double PresenterChromeDip = 26;

    private readonly StackPanel _itemsHost;
    private readonly ScrollViewer _scrollViewer;

    [Content]
    public Controls Items => _itemsHost.Children;

    public bool LaunchedAction { get; private set; }
    public Action? RequestClose { get; set; }
    public Action? ResetTransientState { get; set; }

    public HeaderMenuPanel()
    {
        _itemsHost = new StackPanel { Spacing = 2 };
        _scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _itemsHost
        };
        Content = _scrollViewer;
        AddHandler(Button.ClickEvent, OnEntryClicked, RoutingStrategies.Bubble);
    }

    public void PrepareOpen(double availableDipWidth, double availableDipHeight)
    {
        LaunchedAction = false;
        ResetTransientState?.Invoke();
        ApplyResponsiveLayout(availableDipWidth, availableDipHeight);
    }

    public void ApplyResponsiveLayout(double availableDipWidth, double availableDipHeight)
    {
        if (!double.IsFinite(availableDipWidth) || availableDipWidth <= 0) availableDipWidth = 800;
        if (!double.IsFinite(availableDipHeight) || availableDipHeight <= 0) availableDipHeight = 600;

        double maxOuterW = Math.Clamp(availableDipWidth - 24, 200, 360);
        MinWidth = Math.Min(210, Math.Max(140, maxOuterW - PresenterChromeDip));
        MaxWidth = Math.Max(MinWidth, maxOuterW - PresenterChromeDip);
        double maxAllowedHeight = Math.Max(64, availableDipHeight - 40 - PresenterChromeDip);

        _itemsHost.Margin = default;
        _itemsHost.Measure(new Size(MaxWidth, double.PositiveInfinity));
        bool needsScroll = Math.Ceiling(_itemsHost.DesiredSize.Height) > maxAllowedHeight;
        _scrollViewer.VerticalScrollBarVisibility = needsScroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
        _scrollViewer.MaxHeight = needsScroll ? maxAllowedHeight : double.PositiveInfinity;
        if (needsScroll)
        {
            _itemsHost.Margin = new Thickness(0, 0, 10, 0);
        }
    }

    public bool FocusFirstEnabled()
    {
        var first = GetEntries().FirstOrDefault(CanFocusButton);
        return first?.Focus() == true;
    }

    private List<Button> GetEntries() =>
        _itemsHost.Children.OfType<Button>().ToList();

    private static bool CanFocusButton(Button button) =>
        button.IsEffectivelyVisible && button.IsEffectivelyEnabled;

    private void OnEntryClicked(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Control source) return;
        var button = source as Button ?? source.FindAncestorOfType<Button>();
        if (button is null || !button.Classes.Contains("HeaderMenuEntry")) return;
        if (button.Classes.Contains("SubmenuTrigger")) return;

        var command = button.Command;
        var parameter = button.CommandParameter;
        e.Handled = true;
        if (command is null || !command.CanExecute(parameter)) return;

        LaunchedAction = true;
        RequestClose?.Invoke();
        Dispatcher.UIThread.Post(() =>
        {
            if (command.CanExecute(parameter))
            {
                command.Execute(parameter);
            }
        }, DispatcherPriority.Input);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            RequestClose?.Invoke();
            return;
        }

        var entries = GetEntries();
        if (entries.Count == 0) return;

        if (e.Key == Key.Home)
        {
            var first = entries.FirstOrDefault(CanFocusButton);
            if (first?.Focus() == true) e.Handled = true;
            return;
        }

        if (e.Key == Key.End)
        {
            var last = entries.LastOrDefault(CanFocusButton);
            if (last?.Focus() == true) e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Up or Key.Down)) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button;
        int currentIndex = focused is not null ? entries.IndexOf(focused) : -1;
        int step = e.Key == Key.Down ? 1 : -1;
        int start = currentIndex >= 0 ? currentIndex : (step > 0 ? -1 : 0);
        for (int offset = 1; offset <= entries.Count; offset++)
        {
            int next = (start + step * offset + entries.Count) % entries.Count;
            if (CanFocusButton(entries[next]))
            {
                entries[next].Focus();
                e.Handled = true;
                return;
            }
        }
    }
}

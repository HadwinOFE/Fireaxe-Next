using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.Views;

public partial class ToolsPanel : UserControl
{
    public const double TwoColumnBreakpointDip = 560;
    public const double PresenterChromeDip = 34;
    public const double TargetOuterTwoColumnWidthDip = 600;

    public bool IsTwoColumnMode { get; private set; } = true;
    public bool LaunchedTool { get; private set; }
    public Action? RequestClose { get; set; }

    public ToolsPanel()
    {
        InitializeComponent();
        AddHandler(Button.ClickEvent, OnEntryClicked, RoutingStrategies.Bubble);
    }

    public void PrepareOpen(double availableDipWidth, double availableDipHeight)
    {
        LaunchedTool = false;
        ApplyResponsiveLayout(availableDipWidth, availableDipHeight);
    }

    public void ApplyResponsiveLayout(double availableDipWidth, double availableDipHeight)
    {
        if (!double.IsFinite(availableDipWidth) || availableDipWidth <= 0) availableDipWidth = TwoColumnBreakpointDip;
        if (!double.IsFinite(availableDipHeight) || availableDipHeight <= 0) availableDipHeight = 600;

        bool twoColumn = availableDipWidth >= TwoColumnBreakpointDip;
        IsTwoColumnMode = twoColumn;
        double maxAllowedHeight = Math.Max(64, availableDipHeight - 40 - PresenterChromeDip);

        ColumnsGrid.Width = double.NaN;
        ColumnsGrid.Margin = default;

        if (twoColumn)
        {
            double outerWidth = Math.Min(TargetOuterTwoColumnWidthDip, Math.Max(446, availableDipWidth - 24));
            Width = outerWidth - PresenterChromeDip;
            ColumnsGrid.ColumnSpacing = 16;
            ColumnsGrid.ColumnDefinitions = new ColumnDefinitions("*,*");
            RightColumn.IsVisible = true;
            Grid.SetColumn(RightColumn, 1);

            MoveSections(LeftColumn, [CommonSection, LeftDivider, WorkshopSection]);
            MoveSections(RightColumn, [AnalysisSection, RightDivider, MaintenanceSection]);
            SingleDividerAnalysis.IsVisible = false;
            SingleDividerMaintenance.IsVisible = false;
            LeftDivider.IsVisible = true;
            RightDivider.IsVisible = true;
        }
        else
        {
            double outerWidth = Math.Clamp(availableDipWidth - 24, 226, 360);
            Width = outerWidth - PresenterChromeDip;
            ColumnsGrid.ColumnSpacing = 0;
            ColumnsGrid.ColumnDefinitions = new ColumnDefinitions("*");
            RightColumn.IsVisible = false;

            MoveSections(LeftColumn,
            [
                CommonSection,
                LeftDivider,
                WorkshopSection,
                SingleDividerAnalysis,
                AnalysisSection,
                SingleDividerMaintenance,
                MaintenanceSection
            ]);
            RightColumn.Children.Clear();
            LeftDivider.IsVisible = true;
            SingleDividerAnalysis.IsVisible = true;
            SingleDividerMaintenance.IsVisible = true;
            RightDivider.IsVisible = false;
        }

        ColumnsGrid.Measure(new Size(Width, double.PositiveInfinity));
        double naturalHeight = Math.Ceiling(ColumnsGrid.DesiredSize.Height);
        bool needsScroll = naturalHeight > maxAllowedHeight;
        PanelScrollViewer.VerticalScrollBarVisibility = needsScroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
        PanelScrollViewer.MaxHeight = needsScroll ? maxAllowedHeight : double.PositiveInfinity;
        if (needsScroll)
        {
            ColumnsGrid.Margin = new Thickness(0, 0, 12, 0);
        }
    }

    private static void MoveSections(StackPanel target, IReadOnlyList<Control> items)
    {
        bool sameOrder = target.Children.Count == items.Count;
        if (sameOrder)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (!ReferenceEquals(target.Children[i], items[i]))
                {
                    sameOrder = false;
                    break;
                }
            }
        }
        if (sameOrder) return;

        foreach (var item in items)
        {
            if (item.Parent is Panel parent && !ReferenceEquals(parent, target))
            {
                parent.Children.Remove(item);
            }
        }
        target.Children.Clear();
        foreach (var item in items)
        {
            target.Children.Add(item);
        }
    }

    public bool FocusFirstEnabled()
    {
        var first = GetAllButtons().FirstOrDefault(CanFocusButton);
        return first?.Focus() == true;
    }

    private static bool CanFocusButton(Button button) => button.IsEffectivelyVisible && button.IsEffectivelyEnabled;

    private List<Button> GetColumnButtons(bool right)
    {
        var sections = IsTwoColumnMode
            ? (right ? new[] { AnalysisSection, MaintenanceSection } : [CommonSection, WorkshopSection])
            : [CommonSection, WorkshopSection, AnalysisSection, MaintenanceSection];
        return sections.SelectMany(s => s.Children.OfType<Button>()).ToList();
    }

    private List<Button> GetAllButtons() =>
        new[] { CommonSection, WorkshopSection, AnalysisSection, MaintenanceSection }
            .SelectMany(s => s.Children.OfType<Button>()).ToList();

    private void OnEntryClicked(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Control source) return;
        var button = source as Button ?? source.FindAncestorOfType<Button>();
        if (button is null || !button.Classes.Contains("ToolEntryButton")) return;

        var command = button.Command;
        var parameter = button.CommandParameter;
        e.Handled = true;
        if (command is null || !command.CanExecute(parameter)) return;

        LaunchedTool = true;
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

        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button;
        var leftButtons = GetColumnButtons(right: false);
        var rightButtons = IsTwoColumnMode ? GetColumnButtons(right: true) : [];
        bool inRight = IsTwoColumnMode && focused is not null && rightButtons.Contains(focused);
        var active = inRight ? rightButtons : leftButtons;
        int currentIndex = focused is not null ? active.IndexOf(focused) : -1;

        if (e.Key is Key.Up or Key.Down)
        {
            if (active.Count == 0) return;
            int step = e.Key == Key.Down ? 1 : -1;
            int start = currentIndex >= 0 ? currentIndex : (step > 0 ? -1 : 0);
            for (int offset = 1; offset <= active.Count; offset++)
            {
                int next = (start + step * offset + active.Count) % active.Count;
                if (CanFocusButton(active[next]))
                {
                    active[next].Focus();
                    e.Handled = true;
                    return;
                }
            }
        }
        else if (IsTwoColumnMode)
        {
            bool targetRight = e.Key == Key.Right;
            if (targetRight == inRight && currentIndex >= 0) return;
            var target = targetRight ? rightButtons : leftButtons;
            if (target.Count == 0) return;
            int desired = Math.Clamp(currentIndex >= 0 ? currentIndex : 0, 0, target.Count - 1);
            for (int dist = 0; dist < target.Count; dist++)
            {
                int down = desired + dist;
                if (down < target.Count && CanFocusButton(target[down]))
                {
                    target[down].Focus();
                    e.Handled = true;
                    return;
                }
                int up = desired - dist;
                if (dist > 0 && up >= 0 && CanFocusButton(target[up]))
                {
                    target[up].Focus();
                    e.Handled = true;
                    return;
                }
            }
        }
    }
}

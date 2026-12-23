using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;

namespace FireAxe.Views;

public sealed class SegmentedBarPanel : Panel
{
    public static readonly AttachedProperty<double> WeightProperty =
        AvaloniaProperty.RegisterAttached<SegmentedBarPanel, Control, double>("Weight", 0d);

    public static readonly StyledProperty<double> GapProperty =
        AvaloniaProperty.Register<SegmentedBarPanel, double>(nameof(Gap), 1d);

    public static readonly StyledProperty<double> MinSegmentWidthProperty =
        AvaloniaProperty.Register<SegmentedBarPanel, double>(nameof(MinSegmentWidth), 3d);

    static SegmentedBarPanel()
    {
        WeightProperty.Changed.AddClassHandler<Control>((control, _) =>
        {
            if (control.Parent is SegmentedBarPanel panel)
                panel.InvalidateArrange();
        });
        AffectsArrange<SegmentedBarPanel>(GapProperty, MinSegmentWidthProperty);
    }

    public static double GetWeight(Control element) => element.GetValue(WeightProperty);
    public static void SetWeight(Control element, double value) => element.SetValue(WeightProperty, value);

    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public double MinSegmentWidth
    {
        get => GetValue(MinSegmentWidthProperty);
        set => SetValue(MinSegmentWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxHeight = 0;
        foreach (var child in Children)
        {
            child.Measure(availableSize);
            if (child.IsVisible && double.IsFinite(child.DesiredSize.Height))
                maxHeight = Math.Max(maxHeight, child.DesiredSize.Height);
        }
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        double height = double.IsFinite(availableSize.Height) ? availableSize.Height : maxHeight;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var active = new List<(Control Child, double Weight)>(Children.Count);
        double totalWeight = 0;
        foreach (var child in Children)
        {
            double weight = child is Control control ? GetWeight(control) : 0;
            if (!child.IsVisible || !double.IsFinite(weight) || weight <= 0)
            {
                child.Arrange(new Rect(0, 0, 0, 0));
                continue;
            }
            active.Add((child, weight));
            totalWeight += weight;
        }

        if (active.Count == 0 || finalSize.Width <= 0 || totalWeight <= 0)
            return finalSize;

        double gap = Math.Max(0, Gap);
        double totalGap = gap * (active.Count - 1);
        double usable = Math.Max(0, finalSize.Width - totalGap);
        if (usable <= 0)
        {
            gap = active.Count > 1 ? finalSize.Width / (active.Count - 1) : 0;
            usable = 0;
        }

        double minW = active.Count > 0 ? Math.Min(Math.Max(0, MinSegmentWidth), usable / active.Count) : 0;
        var widths = new double[active.Count];
        var fixedMask = new bool[active.Count];
        double remainingUsable = usable;
        double remainingWeight = totalWeight;

        // Iteratively clamp tiny positive segments to minW and re-scale the rest so sum(widths) == usable.
        bool clamped;
        do
        {
            clamped = false;
            if (remainingWeight <= 0) break;
            for (int i = 0; i < active.Count; i++)
            {
                if (fixedMask[i]) continue;
                double share = remainingUsable * (active[i].Weight / remainingWeight);
                if (share < minW)
                {
                    widths[i] = minW;
                    fixedMask[i] = true;
                    remainingUsable -= minW;
                    remainingWeight -= active[i].Weight;
                    clamped = true;
                }
            }
        } while (clamped);

        for (int i = 0; i < active.Count; i++)
        {
            if (fixedMask[i]) continue;
            widths[i] = remainingWeight > 0 ? Math.Max(0, remainingUsable * (active[i].Weight / remainingWeight)) : 0;
        }

        double x = 0;
        for (int i = 0; i < active.Count; i++)
        {
            double width = i == active.Count - 1
                ? Math.Max(0, finalSize.Width - x)
                : Math.Min(widths[i], Math.Max(0, finalSize.Width - x));
            active[i].Child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width + gap;
        }

        return finalSize;
    }
}

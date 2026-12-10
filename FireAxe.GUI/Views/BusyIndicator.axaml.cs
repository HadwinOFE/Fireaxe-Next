using Avalonia;
using Avalonia.Controls;

namespace FireAxe.Views;

/// <summary>
/// Unified busy indicator (animation batch 2): a small breathing dot
/// next to the status text, replacing the static Checking / Searching /
/// Preparing / Opening / Refreshing texts so it is visible that work is
/// in progress. FontSize and Foreground inherit from wherever it is
/// placed, like the TextBlock it replaces.
///
/// The dot animation is gated by the "motion-on" class: applied only
/// while this control is visible, attached to the visual tree, and the
/// interface-animation setting is on. Hidden or switched off, the dot
/// is a static accent dot and nothing animates.
/// </summary>
public partial class BusyIndicator : UserControl, Motion.IMotionAware
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<BusyIndicator, string?>(nameof(Text));

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public BusyIndicator()
    {
        InitializeComponent();
        Motion.TrackMotionAware(this);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == TextProperty)
            {
                textBlock.Text = Text;
            }
            else if (e.Property == IsVisibleProperty)
            {
                UpdateMotionClass();
            }
        };
        AttachedToVisualTree += (_, _) => UpdateMotionClass();
        DetachedFromVisualTree += (_, _) => dot.Classes.Set("motion-on", false);
    }

    public void OnMotionSettingChanged(bool enabled) => UpdateMotionClass();

    private void UpdateMotionClass()
    {
        dot.Classes.Set("motion-on", IsVisible && Motion.IsEnabled);
    }
}

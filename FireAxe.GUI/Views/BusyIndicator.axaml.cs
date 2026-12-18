using Avalonia;
using Avalonia.Controls;

namespace FireAxe.Views;

public partial class BusyIndicator : UserControl, Motion.IMotionAware
{
    private bool _attached;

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
        AttachedToVisualTree += (_, _) => { _attached = true; UpdateMotionClass(); };
        DetachedFromVisualTree += (_, _) => { _attached = false; UpdateMotionClass(); };
    }

    public void OnMotionSettingChanged(bool enabled) => UpdateMotionClass();

    private void UpdateMotionClass()
    {
        spinner.IsVisible = Motion.IsEnabled;
        spinner.Classes.Set("motion-on", _attached && IsVisible && Motion.IsEnabled);
    }
}

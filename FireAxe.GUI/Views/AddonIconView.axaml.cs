using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FireAxe.ViewModels;
using ReactiveUI;
using ReactiveUI.Avalonia;

namespace FireAxe.Views;

public partial class AddonIconView : ReactiveUserControl<AddonNodeSimpleViewModel>
{
    public static readonly StyledProperty<double> ImageSizeProperty =
        AvaloniaProperty.Register<AddonIconView, double>(nameof(ImageSize), defaultValue: 50);

    public static readonly StyledProperty<double> SpecialIconSizeProperty =
        AvaloniaProperty.Register<AddonIconView, double>(nameof(SpecialIconSize), defaultValue: 50);

    public AddonIconView()
    {
        InitializeComponent();

        this.WhenActivated((CompositeDisposable disposables) =>
        {

        });

        ApplySizes();
    }

    // Direct property-change handling instead of six Rx BindTo subscriptions
    // per icon instance; tile view realizes hundreds of these.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ImageSizeProperty || change.Property == SpecialIconSizeProperty)
        {
            ApplySizes();
        }
    }

    private void ApplySizes()
    {
        if (image is null)
        {
            return;
        }
        image.Width = ImageSize;
        image.Height = ImageSize;
        unknownIcon.Width = SpecialIconSize;
        unknownIcon.Height = SpecialIconSize;
        folderIcon.Width = SpecialIconSize;
        folderIcon.Height = SpecialIconSize;
    }

    public double ImageSize
    {
        get => GetValue(ImageSizeProperty);
        set => SetValue(ImageSizeProperty, value);
    }

    public double SpecialIconSize
    {
        get => GetValue(SpecialIconSizeProperty);
        set => SetValue(SpecialIconSizeProperty, value);
    }
}
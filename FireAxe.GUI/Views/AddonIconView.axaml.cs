using System;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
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

    public static readonly StyledProperty<bool> AnimateOnLoadProperty =
        AvaloniaProperty.Register<AddonIconView, bool>(nameof(AnimateOnLoad), defaultValue: false);

    public AddonIconView()
    {
        InitializeComponent();

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            bool hasObservedLoading = false;
            Observable.Switch(
                this.WhenAnyValue(x => x.AnimateOnLoad, x => x.ViewModel)
                    .Select(pair =>
                    {
                        var (animateOnLoad, vm) = pair;
                        if (!animateOnLoad || vm is null)
                        {
                            hasObservedLoading = false;
                            loadingPlaceholder.IsVisible = false;
                            return Observable.Empty<(bool Loading, bool HasContent)>();
                        }
                        return vm.WhenAnyValue(
                            v => v.IsImageLoading,
                            v => v.ShouldShowImage,
                            v => v.ShouldShowUnknownIcon,
                            v => v.ShouldShowFolderIcon,
                            (isLoading, showImg, showUnknown, showFolder) =>
                                (Loading: isLoading && !showImg && !showUnknown && !showFolder,
                                 HasContent: showImg || showUnknown || showFolder));
                    }))
                .Subscribe(state =>
                {
                    loadingPlaceholder.IsVisible = state.Loading;
                    if (state.Loading)
                    {
                        hasObservedLoading = true;
                    }
                    else if (state.HasContent && hasObservedLoading)
                    {
                        hasObservedLoading = false;
                        Motion.RunPropertyPanelElementFade(contentPanel, 170d);
                    }
                })
                .DisposeWith(disposables);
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
        rootPanel.Width = ImageSize;
        rootPanel.Height = ImageSize;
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

    public bool AnimateOnLoad
    {
        get => GetValue(AnimateOnLoadProperty);
        set => SetValue(AnimateOnLoadProperty, value);
    }
}
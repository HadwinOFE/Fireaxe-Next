using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Media;
using FireAxe.ViewModels;
using ReactiveUI;
using System;
using System.Reactive.Disposables;
using ReactiveUI.Avalonia;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class AddonNodeEnableButton : ReactiveUserControl<AddonNodeSimpleViewModel>
{
    public AddonNodeEnableButton()
    {
        InitializeComponent();

        DoubleTapped += AddonNodeEnableButton_DoubleTapped;

        var app = Application.Current!;
        var iconEnabled = (Geometry?)app.FindResource("icon_enabled");
        var iconEnabledSuppressed = (Geometry?)app.FindResource("icon_enabled_suppressed");
        var iconDisabled = (Geometry?)app.FindResource("icon_disabled");
        this.WhenActivated((CompositeDisposable disposables) =>
        {
            this.WhenAnyValue(x => x.ViewModel!.EnableState)
                .Subscribe(enableState =>
                {
                    Geometry? iconData;
                    string colorKey;
                    if (enableState == AddonNodeEnableState.Enabled)
                    {
                        iconData = iconEnabled;
                        colorKey = "color_success";
                    }
                    else if (enableState == AddonNodeEnableState.EnabledSuppressed)
                    {
                        iconData = iconEnabledSuppressed;
                        colorKey = "color_warning";
                    }
                    else
                    {
                        iconData = iconDisabled;
                        colorKey = "color_danger";
                    }
                    if (iconData != null)
                    {
                        icon.Data = iconData;
                    }
                    if (app.FindResource(colorKey) is SolidColorBrush resourceBrush)
                    {
                        icon.Fill = resourceBrush;
                    }
                })
                .DisposeWith(disposables);
        });
    }

    private void AddonNodeEnableButton_DoubleTapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
    }
}

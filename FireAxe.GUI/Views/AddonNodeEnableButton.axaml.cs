using Avalonia;
using Avalonia.Input;
using Avalonia.Automation;
using FireAxe.Resources;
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
        this.WhenActivated((MultipleDisposable disposables) =>
        {
            this.WhenAnyValue(x => x.ViewModel!.EnableState)
                .Subscribe(enableState =>
                {
                    var (iconData, label) = enableState switch
                    {
                        AddonNodeEnableState.Enabled => (iconEnabled, Texts.AddonEnabled),
                        AddonNodeEnableState.EnabledSuppressed => (iconEnabledSuppressed, Texts.AddonEnabledSuppressed),
                        _ => (iconDisabled, Texts.AddonDisabled)
                    };
                    AutomationProperties.SetName(button, label);
                    ToolTip.SetTip(button, label);
                    if (iconData != null)
                    {
                        icon.Data = iconData;
                    }
                    // Fill color comes from the state-* styles in XAML (DynamicResource),
                    // so it resolves against the theme dictionaries and follows theme switches.
                    icon.Classes.Set("state-enabled", enableState == AddonNodeEnableState.Enabled);
                    icon.Classes.Set("state-suppressed", enableState == AddonNodeEnableState.EnabledSuppressed);
                    icon.Classes.Set("state-disabled", enableState == AddonNodeEnableState.Disabled);
                })
                .DisposeWith(disposables);
        });
    }

    private void AddonNodeEnableButton_DoubleTapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
    }
}

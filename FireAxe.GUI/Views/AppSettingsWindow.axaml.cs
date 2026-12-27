using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FireAxe.ViewModels;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Reactive;
using System.Reactive.Disposables;
using ReactiveUI.Avalonia;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class AppSettingsWindow : ReactiveWindow<AppSettingsViewModel> 
{
    public AppSettingsWindow()
    {
        InitializeComponent();
        autoPushDelay.AddHandler(KeyDownEvent, AutoPushDelayKeyDown, RoutingStrategies.Tunnel);
        autoPushDelay.PropertyChanged += (_, e) =>
        {
            if (e.Property == NumericUpDown.TextProperty)
                applyAutoPushDelay.IsEnabled = ViewModel?.IsAutoPushDelayChanged(autoPushDelay.Text) == true;
        };
        // A failed save leaves the binding source unchanged. Reconcile even on repeated failures.
        autoPushToggle.IsCheckedChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel is not { } vm) return;
            if (autoPushToggle.IsChecked != vm.AutoPushEnabled)
                autoPushToggle.SetCurrentValue(ToggleSwitch.IsCheckedProperty, vm.AutoPushEnabled);
            if (!vm.AutoPushEnabled) RestoreDelay(vm);
        });
        Closed += (_, _) => ViewModel?.Proxy.CancelTests();

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            
        });

        this.RegisterViewModelConnection(ConnectViewModel);
    }

    private void ApplyAutoPushDelay(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        vm.ApplyAutoPushDelay(autoPushDelay.Text);
        RestoreDelay(vm);
    }

    private void RestoreDelay(AppSettingsViewModel vm)
    {
        autoPushDelay.SetCurrentValue(NumericUpDown.ValueProperty, vm.SavedDelay);
        autoPushDelay.SetCurrentValue(NumericUpDown.TextProperty, vm.SavedDelay.ToString(System.Globalization.CultureInfo.InvariantCulture));
        applyAutoPushDelay.IsEnabled = false;
    }

    private void AutoPushDelayKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyAutoPushDelay(sender, e);
        else if (e.Key == Key.Escape && ViewModel is { } vm)
            RestoreDelay(vm);
        else return;
        e.Handled = true;
    }

    public void FocusSteamApiKey()
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateLayout();
            if (settingsScrollViewer.Content is Visual content
                && steamApiKeyTextBox.TranslatePoint(new Point(0, steamApiKeyTextBox.Bounds.Height / 2), content) is { } center
                && settingsScrollViewer.Viewport.Height > 0)
            {
                double maxOffset = Math.Max(0, settingsScrollViewer.Extent.Height - settingsScrollViewer.Viewport.Height);
                double targetY = Math.Clamp(center.Y - settingsScrollViewer.Viewport.Height / 2, 0, maxOffset);
                settingsScrollViewer.Offset = new Vector(settingsScrollViewer.Offset.X, targetY);
            }
            else
            {
                steamApiKeyTextBox.BringIntoView();
            }
            steamApiKeyTextBox.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void SteamApiKeyTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.KeyTest.Start.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel?.CancelSteamApiKeyInput();
            e.Handled = true;
        }
    }

    private void ReorderSourceCards(int priorityIndex)
    {
        Control[] ordered = (WorkshopMetadataSourcePriority)priorityIndex switch
        {
            WorkshopMetadataSourcePriority.ThirdPartyFirst =>
                [ThirdPartySourceCard, ApiKeySourceCard, OfficialSourceCard, AnonymousSourceCard],
            WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp =>
                [ApiKeySourceCard, AnonymousSourceCard, OfficialSourceCard, ThirdPartySourceCard],
            _ =>
                [ApiKeySourceCard, OfficialSourceCard, AnonymousSourceCard, ThirdPartySourceCard]
        };
        SourceCardsHost.Children.Clear();
        foreach (var card in ordered)
            SourceCardsHost.Children.Add(card);
    }

    private void WebProxyPasswordTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ViewModel?.Proxy.ResetPassword();
        e.Handled = true;
    }

    private void ConnectViewModel(AppSettingsViewModel viewModel, CompositeDisposable disposables)
    {
        viewModel.WhenAnyValue(x => x.PriorityIndex)
            .Subscribe(ReorderSourceCards)
            .DisposeWith(disposables);
        viewModel.ChooseGamePathDirectoryInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await CommonMessageBoxes.ChooseDirectory(this, new ChooseDirectoryOptions { Title = Texts.SelectGamePath }));
        }).DisposeWith(disposables);
        viewModel.ConfirmFoundGamePathInteraction.RegisterHandler(async context =>
        {
            bool confirm = await CommonMessageBoxes.Confirm(this, Texts.ConfirmFoundGamePathMessage.FormatNoThrow(context.Input));
            context.SetOutput(confirm);
        }).DisposeWith(disposables);
        viewModel.ReportGamePathNotFoundInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowInfo(this, Texts.GamePathNotFoundMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
    }
}

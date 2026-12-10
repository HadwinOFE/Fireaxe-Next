using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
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

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            
        });

        this.RegisterViewModelConnection(ConnectViewModel);
    }

    private void SteamApiKeyTextBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        ViewModel?.CommitSteamApiKeyInput();
    }

    private void SteamApiKeyTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.CommitSteamApiKeyInput();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel?.CancelSteamApiKeyInput();
            e.Handled = true;
        }
    }

    private void WebProxyPasswordTextBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        ViewModel?.CommitWebProxyCredentialPasswordInput();
    }

    private void WebProxyPasswordTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.CommitWebProxyCredentialPasswordInput();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel?.CancelWebProxyCredentialPasswordInput();
            e.Handled = true;
        }
    }

    private void ConnectViewModel(AppSettingsViewModel viewModel, CompositeDisposable disposables)
    {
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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FireAxe.Resources;
using FireAxe.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.Views;

public partial class WorkshopDependencyWindow : Window
{
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _imageCts;
    private WorkshopReview? _review;
    private bool _isRetrying;

    public WorkshopDependencyWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            _closed.Cancel();
            _imageCts?.Cancel();
            _imageCts?.Dispose();
            if (DataContext is WorkshopDependencyViewModel model)
                foreach (var row in model.Rows) row.Image?.Dispose();
            _closed.Dispose();
        };
    }

    public static async Task<WorkshopChoice> ReviewAsync(Window owner, WorkshopReview review)
    {
        var window = new WorkshopDependencyWindow { _review = review };
        using var cancellation = review.Cancellation.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (window.IsVisible) window.Close(WorkshopChoice.Cancel);
        }));
        window.Opened += async (_, _) =>
        {
            try
            {
                var action = await review.Ready;
                if (!window.IsVisible) return;
                if (action is { } choice)
                {
                    window.Close(choice);
                    return;
                }
                await window.ShowModelAsync(review.Model!);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!window.IsVisible) return;
                await CommonMessageBoxes.ShowException(window, ex);
                window.Close(WorkshopChoice.Cancel);
            }
        };
        return await window.ShowDialog<WorkshopChoice>(owner);
    }

    private async Task ShowModelAsync(WorkshopDependencyViewModel model)
    {
        if (DataContext is WorkshopDependencyViewModel previous && !ReferenceEquals(previous, model))
            foreach (var row in previous.Rows) row.Image?.Dispose();
        _imageCts?.Cancel();
        _imageCts?.Dispose();
        _imageCts = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        DataContext = model;
        Loading.IsVisible = false;
        ContentGrid.IsVisible = true;
        await model.LoadImagesAsync(_imageCts.Token);
    }

    private async Task RunInPlaceRetryAsync()
    {
        if (_isRetrying || _review?.ReloadAsync is not { } reload) return;
        _isRetrying = true;
        try
        {
            _imageCts?.Cancel();
            ContentGrid.IsVisible = false;
            Loading.IsVisible = true;
            var action = await reload(true, _closed.Token);
            if (!IsVisible) return;
            if (action is { } choice)
            {
                Close(choice);
                return;
            }
            await ShowModelAsync(_review.Model!);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsVisible) return;
            await CommonMessageBoxes.ShowException(this, ex);
            Loading.IsVisible = false;
            ContentGrid.IsVisible = true;
        }
        finally
        {
            _isRetrying = false;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close(WorkshopChoice.Cancel);
    }

    private void SizeHint_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control control && ToolTip.GetTip(control) is not null)
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (control.IsPointerOver && ToolTip.GetTip(control) is not null)
                    ToolTip.SetIsOpen(control, true);
            }, DispatcherPriority.Input);
        }
    }

    private void SelectAll(object? sender, RoutedEventArgs e) => (DataContext as WorkshopDependencyViewModel)?.Select(true);
    private void SelectNone(object? sender, RoutedEventArgs e) => (DataContext as WorkshopDependencyViewModel)?.Select(false);
    private void Cancel(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Cancel);
    private async void Retry(object? sender, RoutedEventArgs e)
    {
        if (_review?.ReloadAsync is not null)
            await RunInPlaceRetryAsync();
        else
            Close(WorkshopChoice.Retry);
    }
    private async void AnonymousOrRetry(object? sender, RoutedEventArgs e) => await EnableAndRetryAsync(true);
    private async void EnableThirdPartyAndRetry(object? sender, RoutedEventArgs e) => await EnableAndRetryAsync(false);

    private async Task EnableAndRetryAsync(bool anonymous)
    {
        if (_isRetrying || DataContext is not WorkshopDependencyViewModel model) return;
        try
        {
            void Enable()
            {
                var settings = ((App)Application.Current!).Services.GetRequiredService<AppSettings>();
                settings.SaveWorkshopMetadata(anonymous || settings.IsSteamAnonymousWorkshopMetadataEnabled,
                    !anonymous || settings.IsThirdPartyWorkshopMetadataEnabled, settings.WorkshopMetadataSourcePriority);
            }
            if (anonymous)
                await model.TryAnonymousAndRetryAsync(
                    () => CommonMessageBoxes.Confirm(this, Texts.MetadataConfirm, Texts.MetadataAnonymous), Enable, RunInPlaceRetryAsync);
            else
                await model.TryEnableThirdPartyAndRetryAsync(
                    () => CommonMessageBoxes.Confirm(this, Texts.RequiredConfirmEnableThirdParty, Texts.ThirdPartyWorkshopMetadata),
                    Enable, RunInPlaceRetryAsync);
        }
        catch (Exception) { if (IsVisible) await CommonMessageBoxes.ShowError(this, Texts.MetadataSaveFailed); }
    }

    private async void ShowErrors(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WorkshopDependencyViewModel model)
            await CommonMessageBoxes.ShowInfo(this, model.ErrorDetails, Texts.MetadataErrors);
    }
    private async void OpenApiKeySettings(object? sender, RoutedEventArgs e)
    {
        if ((Application.Current as App)?.Services.GetService<IAppWindowManager>() is { } windowManager)
            await windowManager.OpenSettingsWindowForSteamApiKeyAsync(this);
        (DataContext as WorkshopDependencyViewModel)?.RefreshSources();
    }
    private void Single(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Single);
    private void Apply(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Apply);
}

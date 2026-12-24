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

public partial class WorkshopDependencyWindow : Window, Motion.IMotionAware
{
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _imageCts;
    private WorkshopReview? _review;
    private bool _isRetrying;

    public WorkshopDependencyWindow()
    {
        InitializeComponent();
        Motion.TrackMotionAware(this);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty) RefreshBusy();
        };
        Loading.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) RefreshBusy();
        };
        Closed += (_, _) =>
        {
            Checking.IsVisible = false;
            _review?.Progress.Dispose();
            _closed.Cancel();
            _imageCts?.Cancel();
            _imageCts?.Dispose();
            if (DataContext is WorkshopDependencyViewModel model)
                foreach (var row in model.Rows) row.Image?.Dispose();
            _closed.Dispose();
        };
    }

    public void OnMotionSettingChanged(bool enabled) => RefreshBusy();

    private void RefreshBusy() =>
        Checking.IsVisible = Loading.IsVisible && IsVisible && WindowState != WindowState.Minimized;

    private void ToggleBranch(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: WorkshopDependencyProgressRow row }) _review?.Progress.Toggle(row);
    }

    private void RowChanged(object? sender, EventArgs e)
    {
        if (sender is Grid { IsLoaded: true } grid) PresentRow(grid);
    }

    private void RowLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Grid grid) PresentRow(grid);
    }

    private void PresentRow(Grid grid)
    {
        if (grid.DataContext is not WorkshopDependencyProgressRow row || _review is null) return;
        if (row.Animate && Motion.IsEnabled && Checking.IsVisible)
        {
            row.Animate = false;
            Motion.SetFadeOnShow(grid, true);
            grid.IsVisible = false;
            grid.IsVisible = true;
            Motion.SetFadeOnShow(grid, false);
        }
    }

    public static async Task<WorkshopChoice> ReviewAsync(Window owner, WorkshopReview review)
    {
        var window = new WorkshopDependencyWindow { _review = review };
        review.Progress.Flush();
        window.Loading.DataContext = review.Progress;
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
    private async void EnableThirdPartyAndRetry(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WorkshopDependencyViewModel model) return;
        await model.TryEnableThirdPartyAndRetryAsync(
            () => CommonMessageBoxes.Confirm(this, Texts.RequiredConfirmEnableThirdParty, Texts.ThirdPartyWorkshopMetadata),
            () =>
            {
                if ((Application.Current as App)?.Services.GetService<AppSettings>() is { } settings)
                    settings.IsThirdPartyWorkshopMetadataEnabled = true;
            },
            RunInPlaceRetryAsync);
    }
    private async void OpenApiKeySettings(object? sender, RoutedEventArgs e)
    {
        if ((Application.Current as App)?.Services.GetService<IAppWindowManager>() is { } windowManager)
            await windowManager.OpenSettingsWindowForSteamApiKeyAsync(this);
    }
    private void Single(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Single);
    private void Apply(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Apply);
}

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FireAxe.ViewModels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.Views;

public partial class WorkshopDependencyWindow : Window
{
    private readonly CancellationTokenSource _closed = new();

    public WorkshopDependencyWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            _closed.Cancel();
            if (DataContext is WorkshopDependencyViewModel model)
                foreach (var row in model.Rows) row.Image?.Dispose();
            _closed.Dispose();
        };
    }

    public static async Task<WorkshopChoice> ReviewAsync(Window owner, WorkshopReview review)
    {
        var window = new WorkshopDependencyWindow();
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
                window.DataContext = review.Model;
                window.Loading.IsVisible = false;
                window.ContentGrid.IsVisible = true;
                await review.Model!.LoadImagesAsync(window._closed.Token);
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

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close(WorkshopChoice.Cancel);
    }

    private void SelectAll(object? sender, RoutedEventArgs e) => (DataContext as WorkshopDependencyViewModel)?.Select(true);
    private void SelectNone(object? sender, RoutedEventArgs e) => (DataContext as WorkshopDependencyViewModel)?.Select(false);
    private void Cancel(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Cancel);
    private void Retry(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Retry);
    private void Single(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Single);
    private void Apply(object? sender, RoutedEventArgs e) => Close(WorkshopChoice.Apply);
}

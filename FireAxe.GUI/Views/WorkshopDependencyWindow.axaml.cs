using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FireAxe.Resources;
using FireAxe.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.Views;

public partial class WorkshopDependencyWindow : Window, Motion.IMotionAware
{
    private static readonly Easing SmoothEasing = new SplineEasing(0.16, 1, 0.3, 1);
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _imageCts;
    private CancellationTokenSource? _transitionCts;
    private CancellationTokenSource? _countdownCts;
    private TaskCompletionSource? _skipCountdown;
    private WorkshopReview? _review;
    private bool _isRetrying;

    public WorkshopDependencyWindow()
    {
        InitializeComponent();
        Motion.TrackMotionAware(this);
        ProgressTrack.SizeChanged += OnProgressTrackSizeChanged;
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
            IndeterminateBar.IsIndeterminate = false;
            ActiveBar.Classes.Remove("motion-on");
            _countdownCts?.Cancel();
            _countdownCts?.Dispose();
            _countdownCts = null;
            _skipCountdown?.TrySetResult();
            _transitionCts?.Cancel();
            _transitionCts?.Dispose();
            _transitionCts = null;
            ProgressTrack.SizeChanged -= OnProgressTrackSizeChanged;
            if (_review is not null) _review.Progress.PropertyChanged -= OnProgressPropertyChanged;
            _review?.Progress.Dispose();
            _closed.Cancel();
            _imageCts?.Cancel();
            _imageCts?.Dispose();
            if (DataContext is WorkshopDependencyViewModel model)
                foreach (var row in model.Rows) row.Image?.Dispose();
            _closed.Dispose();
        };
    }

    public void OnMotionSettingChanged(bool enabled)
    {
        if (!enabled)
        {
            _transitionCts?.Cancel();
            ProcessedBar.Transitions = null;
            ActiveBar.Transitions = null;
        }
        RefreshBusy();
        UpdateProgressBars();
    }

    private void RefreshBusy()
    {
        bool active = Loading.IsVisible && IsVisible && WindowState != WindowState.Minimized;
        Checking.IsVisible = active;
        IndeterminateBar.IsIndeterminate = active && Motion.IsEnabled;
        bool pulse = active && Motion.IsEnabled && (_review?.Progress.HasActiveItems == true);
        if (pulse) ActiveBar.Classes.Add("motion-on");
        else ActiveBar.Classes.Remove("motion-on");
    }

    private void OnProgressTrackSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateProgressBars();

    private void OnProgressPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateProgressBars();
        RefreshBusy();
    }

    private void UpdateProgressBars()
    {
        if (_review is null) return;
        double trackWidth = ProgressTrack.Bounds.Width;
        if (trackWidth <= 0) return;

        if (Motion.IsEnabled)
        {
            ProcessedBar.Transitions ??=
            [
                new DoubleTransition
                {
                    Property = Layoutable.WidthProperty,
                    Duration = TimeSpan.FromMilliseconds(180),
                    Easing = SmoothEasing
                }
            ];
            ActiveBar.Transitions ??=
            [
                new DoubleTransition
                {
                    Property = Layoutable.WidthProperty,
                    Duration = TimeSpan.FromMilliseconds(180),
                    Easing = SmoothEasing
                }
            ];
        }
        else
        {
            ProcessedBar.Transitions = null;
            ActiveBar.Transitions = null;
        }

        ProcessedBar.Width = Math.Clamp(trackWidth * _review.Progress.ProcessedRatio, 0d, trackWidth);
        ActiveBar.Width = Math.Clamp(trackWidth * _review.Progress.ActiveEndRatio, 0d, trackWidth);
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
            var translate = new TranslateTransform(0, 8);
            grid.RenderTransform = translate;
            grid.Opacity = 0;
            var entrance = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(190),
                Easing = SmoothEasing,
                FillMode = FillMode.None,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0d),
                        Setters =
                        {
                            new Setter(OpacityProperty, 0d),
                            new Setter(TranslateTransform.YProperty, 8d)
                        }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1d),
                        Setters =
                        {
                            new Setter(OpacityProperty, 1d),
                            new Setter(TranslateTransform.YProperty, 0d)
                        }
                    }
                }
            };
            _ = RunRowEntranceAsync(grid, entrance);
        }
    }

    private async Task RunRowEntranceAsync(Grid grid, Animation animation)
    {
        try
        {
            await animation.RunAsync(grid, _closed.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            grid.Opacity = 1;
            grid.RenderTransform = null;
        }
    }

    private async Task TransitionViewAsync(Control from, Control to)
    {
        _transitionCts?.Cancel();
        _transitionCts?.Dispose();
        _transitionCts = null;

        if (!Motion.IsEnabled || !IsVisible)
        {
            from.IsVisible = false;
            from.Opacity = 1;
            from.RenderTransform = null;
            to.Opacity = 1;
            to.RenderTransform = null;
            to.IsVisible = true;
            return;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _transitionCts = cts;
        from.RenderTransform = new TranslateTransform(0, 0);
        to.RenderTransform = new TranslateTransform(0, 10);
        to.Opacity = 0;
        to.IsVisible = true;

        var exit = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(150),
            Easing = SmoothEasing,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters =
                    {
                        new Setter(OpacityProperty, 1d),
                        new Setter(TranslateTransform.YProperty, 0d)
                    }
                },
                new KeyFrame
                {
                    Cue = new Cue(1d),
                    Setters =
                    {
                        new Setter(OpacityProperty, 0d),
                        new Setter(TranslateTransform.YProperty, -6d)
                    }
                }
            }
        };
        var enter = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(210),
            Easing = SmoothEasing,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0d),
                    Setters =
                    {
                        new Setter(OpacityProperty, 0d),
                        new Setter(TranslateTransform.YProperty, 10d)
                    }
                },
                new KeyFrame
                {
                    Cue = new Cue(1d),
                    Setters =
                    {
                        new Setter(OpacityProperty, 1d),
                        new Setter(TranslateTransform.YProperty, 0d)
                    }
                }
            }
        };

        try
        {
            await Task.WhenAll(exit.RunAsync(from, cts.Token), enter.RunAsync(to, cts.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            from.IsVisible = false;
            from.Opacity = 1;
            from.RenderTransform = null;
            to.Opacity = 1;
            to.RenderTransform = null;
            if (ReferenceEquals(_transitionCts, cts))
            {
                _transitionCts.Dispose();
                _transitionCts = null;
            }
        }
    }

    public static async Task<WorkshopChoice> ReviewAsync(Window owner, WorkshopReview review)
    {
        var window = new WorkshopDependencyWindow { _review = review };
        review.Progress.Flush();
        window.Loading.DataContext = review.Progress;
        review.Progress.PropertyChanged += window.OnProgressPropertyChanged;
        window.UpdateProgressBars();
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

    private void ProceedNext(object? sender, RoutedEventArgs e) => _skipCountdown?.TrySetResult();

    private async Task RunCountdownIfNeededAsync(int dependencyCount)
    {
        if (!Loading.IsVisible || dependencyCount < 2 || !IsVisible) return;
        _countdownCts?.Cancel();
        _countdownCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _countdownCts = cts;
        var skip = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _skipCountdown = skip;
        ProceedNextButton.IsVisible = true;
        try
        {
            for (int remaining = 3; remaining >= 1; remaining--)
            {
                ProceedNextButton.Content = Texts.DiscoveryNextCountdown.FormatNoThrow(remaining);
                var finished = await Task.WhenAny(Task.Delay(1000, cts.Token), skip.Task);
                if (finished == skip.Task || cts.IsCancellationRequested || !IsVisible) break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            ProceedNextButton.IsVisible = false;
            if (ReferenceEquals(_skipCountdown, skip)) _skipCountdown = null;
            if (ReferenceEquals(_countdownCts, cts))
            {
                _countdownCts.Dispose();
                _countdownCts = null;
            }
        }
    }

    private async Task ShowModelAsync(WorkshopDependencyViewModel model)
    {
        if (DataContext is WorkshopDependencyViewModel previous && !ReferenceEquals(previous, model))
            foreach (var row in previous.Rows) row.Image?.Dispose();
        _imageCts?.Cancel();
        _imageCts?.Dispose();
        _imageCts = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _review?.Progress.Flush();
        UpdateProgressBars();
        int dependencyCount = Math.Max(0, model.Rows.Length - 1);
        if (Loading.IsVisible && dependencyCount >= 2)
        {
            await RunCountdownIfNeededAsync(dependencyCount);
            if (!IsVisible || _closed.IsCancellationRequested) return;
        }
        DataContext = model;
        await TransitionViewAsync(Loading, ContentGrid);
        await model.LoadImagesAsync(_imageCts.Token);
    }

    private async Task RunInPlaceRetryAsync()
    {
        if (_isRetrying || _review?.ReloadAsync is not { } reload) return;
        _isRetrying = true;
        try
        {
            _countdownCts?.Cancel();
            _skipCountdown?.TrySetResult();
            _imageCts?.Cancel();
            await TransitionViewAsync(ContentGrid, Loading);
            UpdateProgressBars();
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
            await TransitionViewAsync(Loading, ContentGrid);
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

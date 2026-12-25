using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FireAxe.Resources;
using FireAxe.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.Views;

public partial class WorkshopDependencyWindow : Window, Motion.IMotionAware
{
    private static readonly Easing SmoothEasing = new SplineEasing(0.16, 1, 0.3, 1);
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _transitionCts;
    private int _transitionVersion;
    private readonly Dictionary<Grid, CancellationTokenSource> _rowAnimations = [];
    private bool _followLogs = true, _autoScrollingLogs;
    private bool _viewingCompletedTree;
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
            StopAnimations();
            Checking.IsVisible = false;
            IndeterminateBar.IsIndeterminate = false;
            ActiveBar.Classes.Remove("motion-on");
            StagePipeline.Classes.Remove("motion-on");
            ProgressTrack.SizeChanged -= OnProgressTrackSizeChanged;
            if (_review is not null) _review.Progress.PropertyChanged -= OnProgressPropertyChanged;
            _review?.Progress.Dispose();
            _closed.Cancel();
            (DataContext as WorkshopDependencyViewModel)?.Dispose();
            _closed.Dispose();
        };
    }

    public void OnMotionSettingChanged(bool enabled)
    {
        if (!enabled)
        {
            StopAnimations();
            ProcessedBar.Transitions = null;
            ActiveBar.Transitions = null;
        }
        RefreshBusy();
        UpdateProgressBars();
    }

    private void RefreshBusy()
    {
        bool selecting = ContentGrid.IsVisible && !_viewingCompletedTree && !_isRetrying;
        SelectionActions.IsVisible = selecting;
        ViewDiscoveryTreeButton.IsVisible = selecting && _review is not null;
        BackToSelectionButton.IsVisible = _viewingCompletedTree;
        bool active = !_viewingCompletedTree && Loading.IsHitTestVisible && Loading.IsVisible && IsVisible && WindowState != WindowState.Minimized;
        StagePipeline.Classes.Set("motion-on", Motion.IsEnabled && !_viewingCompletedTree);
        Checking.IsVisible = active;
        IndeterminateBar.IsIndeterminate = active && Motion.IsEnabled;
        bool pulse = active && Motion.IsEnabled && (_review?.Progress.HasActiveItems == true);
        if (pulse) ActiveBar.Classes.Add("motion-on");
        else ActiveBar.Classes.Remove("motion-on");
    }

    private void OnProgressTrackSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateProgressBars();

    private void OnProgressPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_review?.Progress.HasLogs != true) _followLogs = true;
        else if (_followLogs) FollowLogs();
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

    private void LogScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (!_autoScrollingLogs && Math.Abs(e.OffsetDelta.Y) > 0.5 && Math.Abs(e.ExtentDelta.Y) < 0.5)
            _followLogs = LogScrollViewer.Offset.Y >= LogScrollViewer.ScrollBarMaximum.Y - 4;
        if (_followLogs && (e.ExtentDelta.Y > 0 || e.ViewportDelta.Y != 0)) FollowLogs();
    }

    private void FollowLogs()
    {
        if (_autoScrollingLogs) return;
        _autoScrollingLogs = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_followLogs && IsVisible) LogScrollViewer.ScrollToEnd();
            _autoScrollingLogs = false;
        }, DispatcherPriority.Loaded);
    }

    private void RowChanged(object? sender, EventArgs e)
    {
        if (sender is not Grid grid) return;
        StopRow(grid);
        if (grid.IsLoaded) PresentRow(grid);
    }

    private void RowLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Grid grid) PresentRow(grid);
    }

    private void RowUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Grid grid) StopRow(grid);
    }

    private static void ResetVisual(Control control)
    {
        control.Opacity = 1;
        control.RenderTransform = null;
    }

    private void StopRow(Grid grid)
    {
        if (_rowAnimations.Remove(grid, out var source)) source.Cancel();
        ResetVisual(grid);
    }

    private async void PresentRow(Grid grid)
    {
        if (grid.DataContext is not WorkshopDependencyProgressRow { Animate: true } row ||
            _review is null || !Motion.IsEnabled || !Checking.IsVisible) return;
        row.Animate = false;
        using var source = new CancellationTokenSource();
        _rowAnimations.Add(grid, source);
        grid.RenderTransform = new TranslateTransform(0, 8);
        grid.Opacity = 0;
        try
        {
            await Fade(0, 1, 8, 0, 190).RunAsync(grid, source.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_rowAnimations.TryGetValue(grid, out var current) && current == source)
            {
                _rowAnimations.Remove(grid);
                ResetVisual(grid);
            }
        }
    }

    private static Animation Fade(double start, double end, double fromY, double toY, int milliseconds) => new()
    {
        Duration = TimeSpan.FromMilliseconds(milliseconds),
        Easing = SmoothEasing,
        FillMode = FillMode.Forward,
        Children =
        {
            new KeyFrame
            {
                Cue = new Cue(0d),
                Setters = { new Setter(OpacityProperty, start), new Setter(TranslateTransform.YProperty, fromY) }
            },
            new KeyFrame
            {
                Cue = new Cue(1d),
                Setters = { new Setter(OpacityProperty, end), new Setter(TranslateTransform.YProperty, toY) }
            }
        }
    };

    private void StopAnimations()
    {
        foreach (var grid in _rowAnimations.Keys.ToArray()) StopRow(grid);
        if (_transitionCts is null) return;
        _transitionVersion++;
        _transitionCts.Cancel();
        _transitionCts = null;
        if (Loading.IsHitTestVisible) FinishTransition(ContentGrid, Loading);
        else FinishTransition(Loading, ContentGrid);
    }

    private void FinishTransition(Control from, Control to)
    {
        from.IsVisible = false;
        to.IsVisible = true;
        ResetVisual(from);
        ResetVisual(to);
        RefreshBusy();
    }

    private async Task TransitionViewAsync(Control from, Control to)
    {
        int version = ++_transitionVersion;
        _transitionCts?.Cancel();
        _transitionCts = null;
        from.IsHitTestVisible = false;
        to.IsHitTestVisible = true;
        if (!Motion.IsEnabled || !IsVisible)
        {
            FinishTransition(from, to);
            return;
        }

        using var source = new CancellationTokenSource();
        _transitionCts = source;
        from.RenderTransform = new TranslateTransform();
        from.Opacity = 1;
        to.RenderTransform = new TranslateTransform(0, 5);
        to.Opacity = 0;
        from.IsVisible = to.IsVisible = true;
        RefreshBusy();
        var exit = Fade(1, 0, 0, -5, 200);
        var enter = Fade(0, 1, 5, 0, 200);
        try
        {
            await Task.WhenAll(exit.RunAsync(from, source.Token), enter.RunAsync(to, source.Token));
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (version == _transitionVersion)
            {
                _transitionCts = null;
                FinishTransition(from, to);
            }
        }
    }

    internal WorkshopDependencyWindow(WorkshopReview review) : this()
    {
        _review = review;
        review.Progress.Flush();
        Loading.DataContext = review.Progress;
        review.Progress.PropertyChanged += OnProgressPropertyChanged;
        UpdateProgressBars();
    }

    public static async Task<WorkshopChoice> ReviewAsync(Window owner, WorkshopReview review)
    {
        var window = new WorkshopDependencyWindow(review);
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

    private async void ViewDiscoveryTree(object? sender, RoutedEventArgs e) => await SetTreeViewAsync(true);
    private async void BackToSelection(object? sender, RoutedEventArgs e) => await SetTreeViewAsync(false);

    internal async Task SetTreeViewAsync(bool viewing)
    {
        if (_review is null || _isRetrying || _viewingCompletedTree == viewing || DataContext is not WorkshopDependencyViewModel) return;
        _viewingCompletedTree = viewing;
        RefreshBusy();
        if (viewing) await TransitionViewAsync(ContentGrid, Loading);
        else await TransitionViewAsync(Loading, ContentGrid);
    }

    internal async Task ShowModelAsync(WorkshopDependencyViewModel model)
    {
        _viewingCompletedTree = false;
        var previous = DataContext as WorkshopDependencyViewModel;
        _review?.Progress.Flush();
        UpdateProgressBars();
        DataContext = model;
        if (!ReferenceEquals(previous, model)) previous?.Dispose();
        await TransitionViewAsync(Loading, ContentGrid);
    }

    internal async Task RunInPlaceRetryAsync()
    {
        if (_isRetrying || _review?.ReloadAsync is not { } reload) return;
        if (DataContext is not WorkshopDependencyViewModel previousModel) return;
        _isRetrying = true;
        _followLogs = true;
        try
        {
            _viewingCompletedTree = false;
            RefreshBusy();
            previousModel.CancelImages();
            await TransitionViewAsync(ContentGrid, Loading);
            UpdateProgressBars();
            if (!IsVisible) return;
            var action = await reload(true, _closed.Token);
            if (!IsVisible) return;
            if (action is { } choice)
            {
                Close(choice);
                return;
            }
            if (_review.Model is not { } next || ReferenceEquals(previousModel, next))
                throw new InvalidOperationException(Texts.RequiredStale);
            await ShowModelAsync(next);
        }
        catch (Exception ex)
        {
            if (!IsVisible) return;
            previousModel.IsStale = true;
            await TransitionViewAsync(Loading, ContentGrid);
            if (ex is not OperationCanceledException && IsVisible) await CommonMessageBoxes.ShowException(this, ex);
        }
        finally
        {
            _isRetrying = false;
            RefreshBusy();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        if (_viewingCompletedTree) BackToSelection(this, e);
        else Close(WorkshopChoice.Cancel);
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
    private async void CopyDiagnostics(object? sender, RoutedEventArgs e)
    {
        if (_review is null || Clipboard is not { } clipboard) return;
        try
        {
            await clipboard.SetTextAsync(_review.Progress.Diagnostics);
            if (sender is Button button)
            {
                button.Content = Texts.LicenseCopied;
                DispatcherTimer.RunOnce(() =>
                {
                    if (!_closed.IsCancellationRequested && IsVisible)
                        button.Content = Texts.DiscoveryCopyDiagnostics;
                }, TimeSpan.FromMilliseconds(1500));
            }
        }
        catch (Exception) { Serilog.Log.Warning("Unable to copy workshop diagnostics"); }
    }

    private void Commit(WorkshopChoice choice)
    {
        if (!_isRetrying && DataContext is WorkshopDependencyViewModel { IsStale: false }) Close(choice);
    }

    private void SingleDownload(object? sender, RoutedEventArgs e) => Commit(WorkshopChoice.SingleDownload);
    private void Single(object? sender, RoutedEventArgs e) => Commit(WorkshopChoice.Single);
    private void Apply(object? sender, RoutedEventArgs e) => Commit(WorkshopChoice.Apply);
}

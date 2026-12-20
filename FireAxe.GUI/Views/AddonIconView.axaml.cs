using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using FireAxe.ViewModels;
using ReactiveUI;
using ReactiveUI.Avalonia;

namespace FireAxe.Views;

public partial class AddonIconView : ReactiveUserControl<AddonNodeSimpleViewModel>
{
    public static readonly StyledProperty<bool> EnableAnimationProperty =
        AvaloniaProperty.Register<AddonIconView, bool>(nameof(EnableAnimation), false);

    public bool EnableAnimation
    {
        get => GetValue(EnableAnimationProperty);
        set => SetValue(EnableAnimationProperty, value);
    }

    private Window? _window;
    private Visual[] _ancestors = [];
    private AddonNodeSimpleViewModel? _model;
    private CancellationTokenSource? _playback;
    private WriteableBitmap? _bitmap;

    public static readonly StyledProperty<double> ImageSizeProperty =
        AvaloniaProperty.Register<AddonIconView, double>(nameof(ImageSize), defaultValue: 50);

    public static readonly StyledProperty<double> SpecialIconSizeProperty =
        AvaloniaProperty.Register<AddonIconView, double>(nameof(SpecialIconSize), defaultValue: 50);

    public static readonly StyledProperty<bool> AnimateOnLoadProperty =
        AvaloniaProperty.Register<AddonIconView, bool>(nameof(AnimateOnLoad), defaultValue: false);

    public AddonIconView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => BindAnimation();
        DetachedFromVisualTree += (_, _) => UnbindAnimation();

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
        else if (change.Property == EnableAnimationProperty ||
                 (change.Property == DataContextProperty && EnableAnimation))
        {
            BindAnimation();
        }
    }

    private void BindAnimation()
    {
        UnbindAnimation();
        if (!EnableAnimation || TopLevel.GetTopLevel(this) is not Window window ||
            DataContext is not AddonNodeSimpleViewModel model) return;
        _window = window;
        _model = model;
        model.PropertyChanged += ModelChanged;
        _ancestors = this.GetSelfAndVisualAncestors().ToArray();
        foreach (var visual in _ancestors)
            visual.PropertyChanged += VisibilityChanged;
        RestartAnimation();
    }

    private void UnbindAnimation()
    {
        if (_model is null) return;
        _model.PropertyChanged -= ModelChanged;
        _model = null;
        _window = null;
        foreach (var visual in _ancestors)
            visual.PropertyChanged -= VisibilityChanged;
        _ancestors = [];
        StopAnimation();
    }

    private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.IsActiveProperty ||
            e.Property == Window.WindowStateProperty)
            RestartAnimation();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The VM also refreshes Image on custom path, reference and cache changes.
        if (e.PropertyName is nameof(AddonNodeSimpleViewModel.Addon) or nameof(AddonNodeSimpleViewModel.Image)
            or nameof(AddonNodeSimpleViewModel.IsImageLoading))
            RestartAnimation();
    }

    private static string? ResolvePath(AddonNode addon)
    {
        var actual = addon is RefAddonNode r ? r.ActualSourceAddon : addon;
        var path = addon.ActualImageFilePath;
        if (File.Exists(path)) return path;
        return actual switch
        {
            WorkshopVpkAddon w => w.GetImageCacheFilePath(),
            LocalVpkAddon { FormerPublishedFileId: { } fid } =>
                Path.Join(addon.Root.CacheDirectoryPath, $"workshop_image_{fid}"),
            _ => null
        };
    }

    private void StopAnimation()
    {
        _playback?.Cancel();
        _playback = null;
        animatedImage.IsVisible = false;
        animatedImage.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        image.IsVisible = true;
    }

    private static readonly SemaphoreSlim s_animationSlot = new(1, 1);

    private async void RestartAnimation()
    {
        StopAnimation();
        if (_ancestors.Any(v => !v.IsVisible) ||
            _window is not { IsActive: true, WindowState: not WindowState.Minimized } ||
            _model is not { IsImageLoading: false, Addon: { } addon } model) return;

        using var session = new CancellationTokenSource();
        _playback = session;
        var token = session.Token;
        bool acquired = false;
        try
        {
            if (ResolvePath(addon) is not { } path) return;
            int edge = model.ImageDecodingWidth;
            await s_animationSlot.WaitAsync(token);
            acquired = true;
            using var decoder = await Task.Run(() =>
            {
                var opened = AnimatedImageDecoder.TryOpen(path, edge);
                if (!token.IsCancellationRequested) return opened;
                opened?.Dispose();
                return null;
            }, token);
            if (decoder is null || token.IsCancellationRequested) return;
            while (!token.IsCancellationRequested)
            {
                int delay = await Task.Run(() => decoder.TryAdvance(out int ms) ? ms : 0, token);
                if (delay == 0 || token.IsCancellationRequested) return;
                var frame = decoder.Frame;
                _bitmap ??= new WriteableBitmap(new PixelSize(frame.Width, frame.Height),
                    new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                using (var buffer = _bitmap.Lock())
                {
                    using var pixels = frame.PeekPixels();
                    if (!pixels.ReadPixels(frame.Info, buffer.Address, buffer.RowBytes, 0, 0)) return;
                }
                image.IsVisible = false;
                animatedImage.Source = _bitmap;
                animatedImage.IsVisible = true;
                animatedImage.InvalidateVisual();
                await Task.Delay(delay, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { /* Keep the static preview if the source disappears or rendering fails. */ }
        finally
        {
            if (acquired) s_animationSlot.Release();
            if (_playback == session) StopAnimation();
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
        animatedImage.Width = ImageSize;
        animatedImage.Height = ImageSize;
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

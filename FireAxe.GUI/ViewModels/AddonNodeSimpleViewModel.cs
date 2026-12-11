using Avalonia.Media.Imaging;
using ReactiveUI;
using Serilog;
using System;
using System.IO;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public class AddonNodeSimpleViewModel : ViewModelBase, IActivatableViewModel
{
    private bool _isActive = false;

    private readonly AddonRoot _addonRoot;

    private readonly ValidRef<AddonNode> _addonRef = new();
    private bool _lastAddonPresent = false;
    private CompositeDisposable? _addonDisposables = null;

    private Bitmap? _image = null;
    private bool _isImageLoading = false;

    private ObservableAsPropertyHelper<AddonNodeEnableState>? _enableState = null;

    private ObservableAsPropertyHelper<bool>? _shouldShowFolderIcon = null;
    private ObservableAsPropertyHelper<bool>? _shouldShowUnknownIcon = null; 
    private ObservableAsPropertyHelper<bool>? _shouldShowImage = null;
    private ObservableAsPropertyHelper<bool>? _showGroupBadge = null;

    private static readonly SemaphoreSlim s_imageLoadGate = new(4);
    private static readonly SemaphoreSlim s_thumbLoadGate = new(8);

    private object? _currentRefreshId = null;
    private CancellationTokenSource? _refreshCts = null;

    public AddonNodeSimpleViewModel(AddonNode addon)
        : this(addon ?? throw new ArgumentNullException(nameof(addon)), null, default)
    {

    }

    public AddonNodeSimpleViewModel(AddonRoot addonRoot, Guid addonId)
        : this(null, addonRoot, addonId)
    {

    }

    public AddonNodeSimpleViewModel(AddonNode? addon, AddonRoot? addonRoot, Guid addonId)
    {
        if (addon is null)
        {
            ArgumentNullException.ThrowIfNull(addonRoot);
            _addonRoot = addonRoot;
            AddonId = addonId;
            if (_addonRoot.TryGetNodeById(addonId, out var node))
            {
                Addon = node;
            }
        }
        else
        {
            _addonRoot = addon.Root;
            AddonId = addon.Id;
            Addon = addon;
        }

        ToggleEnabledCommand = ReactiveCommand.Create(() =>
        {
            if (Addon is { } addon)
            {
                addon.IsEnabled = !addon.IsEnabled;
            }
        });

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            _isActive = true;

            {
                var addon = Addon;
                if (addon == null)
                {
                    if (_addonRoot.TryGetNodeById(AddonId, out addon))
                    {
                        Addon = addon;
                    }
                }
            }

            Action<AddonNode> addonRootNewNodeIdRegisteredListener = addon =>
            {
                if (Addon != null)
                {
                    return;
                }

                if (addon.Id == AddonId)
                {
                    Addon = addon;
                }
            };
            _addonRoot.NewNodeIdRegistered += addonRootNewNodeIdRegisteredListener;

            var addonObservable = this.WhenAnyValue(x => x.Addon);

            addonObservable.Subscribe(addon =>
            {
                _addonDisposables?.Dispose();

                if (addon == null)
                {
                    _addonDisposables = null;
                    OnNullAddon();
                }
                else
                {
                    _addonDisposables = new();
                    OnNewAddon(addon, _addonDisposables);
                }
            }).DisposeWith(disposables);


            bool IsAddonDefaultIconFolder(AddonNode addon) => addon is AddonGroup || (addon is RefAddonNode refAddon && refAddon.ActualSourceAddon is AddonGroup);
            var hasImageObservable = this.WhenAnyValue(x => x.Image).Select(img => img != null);
            var isImageLoadingObservable = this.WhenAnyValue(x => x.IsImageLoading);
            _shouldShowUnknownIcon = addonObservable.CombineLatest(hasImageObservable, isImageLoadingObservable,
                    (addon, hasImage, isLoading) => addon is not null && !hasImage && !isLoading && !IsAddonDefaultIconFolder(addon))
                .ToProperty(this, nameof(ShouldShowUnknownIcon));
            this.RaisePropertyChanged(nameof(ShouldShowUnknownIcon));
            _shouldShowImage = addonObservable.CombineLatest(hasImageObservable)
                .Select(((AddonNode? Addon, bool HasImage) args) => args.Addon is not null && args.HasImage)
                .ToProperty(this, nameof(ShouldShowImage));
            this.RaisePropertyChanged(nameof(ShouldShowImage));
            _shouldShowFolderIcon = addonObservable.CombineLatest(hasImageObservable)
                .Select(((AddonNode? Addon, bool HasImage) args) => args.Addon is not null && !args.HasImage && IsAddonDefaultIconFolder(args.Addon))
                .ToProperty(this, nameof(ShouldShowFolderIcon));
            this.RaisePropertyChanged(nameof(ShouldShowFolderIcon));
            // Groups with a custom preview image get a folder badge so they
            // remain distinguishable from mods; groups without one already
            // show the folder icon itself.
            _showGroupBadge = addonObservable.CombineLatest(hasImageObservable)
                .Select(((AddonNode? Addon, bool HasImage) args) => args.Addon is not null && args.HasImage && IsAddonDefaultIconFolder(args.Addon))
                .ToProperty(this, nameof(ShowGroupBadge));
            this.RaisePropertyChanged(nameof(ShowGroupBadge));

            Refresh();

            Disposable.Create(() =>
            {
                _isActive = false;

                _addonRoot.NewNodeIdRegistered -= addonRootNewNodeIdRegisteredListener;

                Utils.DisposeAndSetNull(ref _addonDisposables);
                Utils.DisposeAndSetNull(ref _shouldShowUnknownIcon);
                Utils.DisposeAndSetNull(ref _shouldShowImage);
                Utils.DisposeAndSetNull(ref _shouldShowFolderIcon);
                Utils.DisposeAndSetNull(ref _showGroupBadge);

                IsImageLoading = false;
                Image = null;

                CancelRefreshTasks();
            }).DisposeWith(disposables);
        });
    }

    public ViewModelActivator Activator { get; } = new();

    public AddonRoot AddonRoot => _addonRoot;

    public AddonNode? Addon
    {
        get 
        {
            var addon = _addonRef.TryGet();
            if (addon is null)
            {
                if (_lastAddonPresent)
                {
                    _lastAddonPresent = false;
                    this.RaisePropertyChanged(nameof(Addon));
                }
            }
            return addon;
        }
        private set
        {
            if (value is not null)
            {
                if (value.Root != _addonRoot)
                {
                    throw new ArgumentException("Different AddonRoot instance");
                }
                if (!value.IsValid || !value.GetType().IsAssignableTo(AddonType))
                {
                    value = null;
                }
            }
            if (value == Addon)
            {
                return;
            }

            _addonRef.Set(value);
            _lastAddonPresent = value is not null;
            this.RaisePropertyChanged();
        }
    }

    public virtual Type AddonType => typeof(AddonNode);

    public Guid AddonId { get; }

    public Bitmap? Image
    {
        get => _image;
        private set
        {
            if (value == _image)
            {
                return;
            }
            if (_image != null)
            {
                _image.Dispose();
            }
            _image = value;
            this.RaisePropertyChanged();
        }
    }

    public virtual int ImageDecodingWidth => 200;

    public bool IsImageLoading
    {
        get => _isImageLoading;
        private set => this.RaiseAndSetIfChanged(ref _isImageLoading, value);
    }

    public AddonNodeEnableState EnableState => _enableState?.Value ?? AddonNodeEnableState.Disabled;

    public bool ShouldShowFolderIcon => _shouldShowFolderIcon?.Value ?? false;

    public bool ShouldShowUnknownIcon => _shouldShowUnknownIcon?.Value ?? false;

    public bool ShouldShowImage => _shouldShowImage?.Value ?? false;

    public bool ShowGroupBadge => _showGroupBadge?.Value ?? false;

    public ReactiveCommand<RxVoid, RxVoid> ToggleEnabledCommand { get; }

    protected object? CurrentRefreshId => _currentRefreshId;

    public void Refresh()
    {
        if (_isActive)
        {
            CancelRefreshTasks();
            _refreshCts = new();
            var cancellationToken = _refreshCts.Token;
            _currentRefreshId = new();
            OnRefresh(cancellationToken);
        }
    }

    public void ClearCaches()
    {
        Addon?.ClearCaches();
        OnClearCaches();
        Refresh();
    }

    public void Check()
    {
        var addon = Addon;
        if (addon == null)
        {
            return;
        }

        if (addon is AddonGroup addonGroup)
        {
            addonGroup.CheckDescendants();
        }
        addon.Check();

        Refresh();
    }

    public void ShowInFileExplorer()
    {
        var addon = Addon;
        if (addon == null)
        {
            return;
        }

        Utils.ShowInFileExplorer(addon.FullFilePath);
    }

    protected virtual void OnNewAddon(AddonNode addon, CompositeDisposable disposables)
    {
        addon.WhenAnyValue(x => x.IsValid)
            .Subscribe(isValid =>
            {
                if (!isValid)
                {
                    Addon = null;
                }
            })
            .DisposeWith(disposables);
        addon.WhenAnyValue(x => x.Id)
            .Subscribe(id =>
            {
                if (id != AddonId)
                {
                    Addon = null;
                }
            })
            .DisposeWith(disposables);

        _enableState = addon.WhenAnyValue(x => x.IsEnabled, x => x.IsEnabledInHierarchy)
            .Select(enableState =>
            {
                if (enableState.Property1)
                {
                    if (enableState.Property2)
                    {
                        return AddonNodeEnableState.Enabled;
                    }
                    else
                    {
                        return AddonNodeEnableState.EnabledSuppressed;
                    }
                }
                else
                {
                    return AddonNodeEnableState.Disabled;
                }
            })
            .ToProperty(this, nameof(EnableState));
        this.RaisePropertyChanged(nameof(EnableState));
        
        addon.WhenAnyValue(x => x.CustomImagePath)
            .Skip(1)
            .Throttle(TimeSpan.FromSeconds(0.5), new System.Reactive.Concurrency.SynchronizationContextScheduler(System.Threading.SynchronizationContext.Current!))
            .Subscribe(_ => Refresh())
            .DisposeWith(disposables);
        void OnImageChanged()
        {
            Refresh();
        }
        addon.ImageChanged += OnImageChanged;
        Disposable.Create(() => addon.ImageChanged -= OnImageChanged)
            .DisposeWith(disposables);

        Disposable.Create(() =>
        {
            Utils.DisposeAndSetNull(ref _enableState);
        }).DisposeWith(disposables);
    }

    protected virtual void OnNullAddon()
    {

    }

    protected virtual void OnRefresh(CancellationToken cancellationToken)
    {
        var addon = Addon;
        var refreshId = CurrentRefreshId;

        RefreshImage();

        async void RefreshImage()
        {
            if (addon == null)
            {
                IsImageLoading = false;
                Image = null;
                return;
            }

            bool isPlainFolder = (addon is AddonGroup || (addon is RefAddonNode refNode && refNode.ActualSourceAddon is AddonGroup))
                && addon.ActualImageFilePath == null;
            if (isPlainFolder)
            {
                IsImageLoading = false;
                Image = null;
                return;
            }

            IsImageLoading = true;
            Image = null;

            byte[]? imageData = null;
            bool gateEntered = false;

            try
            {
                // Fast path: a cached thumbnail needs neither the decode gate
                // nor opening the VPK / reading the original image.
                string? thumbKey = ThumbnailCache.ComputeKey(
                    addon, addon.ActualImageFilePath, ImageDecodingWidth);
                if (thumbKey is not null)
                {
                    Bitmap? cached = null;
                    await s_thumbLoadGate.WaitAsync(cancellationToken);
                    try
                    {
                        if (refreshId != CurrentRefreshId)
                        {
                            return;
                        }
                        cached = await Task.Run(
                            () => ThumbnailCache.TryLoad(_addonRoot, thumbKey),
                            cancellationToken);
                    }
                    finally
                    {
                        s_thumbLoadGate.Release();
                    }

                    if (cached is not null)
                    {
                        if (refreshId != CurrentRefreshId)
                        {
                            cached.Dispose();
                            return;
                        }
                        Image = cached;
                        return;
                    }
                }

                await s_imageLoadGate.WaitAsync(cancellationToken);
                gateEntered = true;
                if (refreshId != CurrentRefreshId)
                {
                    return;
                }

                var customImagePath = addon.ActualImageFilePath;
                if (customImagePath != null)
                {
                    try
                    {
                        var customImageInfo = new FileInfo(customImagePath);
                        if (customImageInfo.Exists)
                        {
                            if (customImageInfo.Length > PublishedFileUtils.MaxImageDownloadBytes)
                            {
                                Log.Warning("Skipped reading oversized custom image ({Size} bytes): {FilePath}", customImageInfo.Length, customImagePath);
                            }
                            else
                            {
                                imageData = await File.ReadAllBytesAsync(customImagePath, cancellationToken);
                                if (refreshId != CurrentRefreshId)
                                {
                                    return;
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Exception occurred during reading custom image: {FilePath}", customImagePath);
                    }
                }

                if (imageData == null)
                {
                    imageData = await addon.GetImageAllowCacheAsync(cancellationToken);
                    if (refreshId != CurrentRefreshId)
                    {
                        return;
                    }
                }

                if (imageData != null)
                {
                    var data = imageData;
                    int decodingWidth = ImageDecodingWidth;
                    Bitmap? bitmap = null;
                    try
                    {
                        bitmap = await Task.Run(
                            () => Bitmap.DecodeToWidth(new MemoryStream(data), decodingWidth),
                            cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        bitmap?.Dispose();
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Exception occurred during Bitmap.DecodeToWidth at AddonNodeSimpleViewModel.OnRefresh.");
                    }

                    // Release the decode gate before encoding/writing the PNG thumbnail
                    // so queued cards do not wait behind disk persistence.
                    s_imageLoadGate.Release();
                    gateEntered = false;

                    if (bitmap != null)
                    {
                        if (refreshId != CurrentRefreshId)
                        {
                            bitmap.Dispose();
                            return;
                        }

                        // Recompute: a workshop original may only exist after the fetch above.
                        string? storeKey = ThumbnailCache.ComputeKey(
                            addon, addon.ActualImageFilePath, decodingWidth);
                        if (storeKey is not null)
                        {
                            await Task.Run(() => ThumbnailCache.Store(_addonRoot, storeKey, bitmap), cancellationToken);
                        }

                        if (refreshId != CurrentRefreshId)
                        {
                            bitmap.Dispose();
                            return;
                        }
                        Image = bitmap;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (gateEntered)
                {
                    s_imageLoadGate.Release();
                }
                if (refreshId == CurrentRefreshId)
                {
                    IsImageLoading = false;
                }
            }
        }
    }

    protected virtual void OnClearCaches()
    {
        Image = null;
    }

    private void CancelRefreshTasks()
    {
        if (_refreshCts != null)
        {
            _refreshCts.Cancel();
            _refreshCts.Dispose();
            _refreshCts = null;
        }
    }
}

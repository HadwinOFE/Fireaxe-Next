using Avalonia.Threading;
using ReactiveUI;
using Serilog;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using FireAxe.Resources;
using System.Reactive.Disposables.Fluent;
using Avalonia.Input.Platform;

namespace FireAxe.ViewModels;

public sealed class MainWindowViewModel : ViewModelBase, IActivatableViewModel, ISaveable, IDisposable
{
    private class AddonRootParentSettings : IAddonRootParentSettings
    {
        private readonly MainWindowViewModel _mainWindowViewModel;

        internal AddonRootParentSettings(MainWindowViewModel mainWindowViewModel)
        {
            _mainWindowViewModel = mainWindowViewModel;
        }

        public bool IsAutoUpdateWorkshopItem => _mainWindowViewModel._appSettings.IsAutoUpdateWorkshopItem;

        public bool IsAutoDownloadOnCheck => _mainWindowViewModel._appSettings.IsAutoDownloadOnCheck;

        public string SteamApiKey => _mainWindowViewModel._appSettings.EffectiveSteamApiKey;

        public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings => _mainWindowViewModel._vpkAddonConflictCheckSettings;
    }

    public HttpClient HttpClient => _httpClient;

    private static readonly TimeSpan CheckClipboardInterval = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan AutoRedownloadInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BackupInterval = TimeSpan.FromMinutes(1);

    private bool _disposed = false;

    private CompositeDisposable _disposables = new();
    private CompositeDisposable? _addonNodeExplorerViewModelDisposables = null;

    private bool _inited = false;

    private readonly SaveManager _saveManager;
    private readonly AppSettings _appSettings;
    private readonly IAppWindowManager _windowManager;
    private readonly IDownloadService _downloadService;
    private readonly HttpClient _httpClient;
    private readonly DownloadItemListViewModel _downloadItemListViewModel;

    private AddonRoot? _addonRoot = null;
    private readonly IObservable<bool> _addonRootNotNullObservable;

    private bool _isOpeningDirectory = false;
    private bool _leavingDirectory;
    private readonly ObservableAsPropertyHelper<bool> _isEmptyDirectory;
    private bool _isGamePathBannerDismissed = false;

    private readonly AddonRootParentSettings _addonRootParentSettings;
    private VpkAddonConflictCheckSettings _vpkAddonConflictCheckSettings = VpkAddonConflictCheckSettings.Default;

    private Task _pushTask = Task.CompletedTask;
    private DateTime? _lastPushDateTime = null;

    private AddonNodeExplorerViewModel? _addonNodeExplorerViewModel = null;

    private readonly ObservableAsPropertyHelper<string> _titleExtraInfo;

    private readonly ObservableAsPropertyHelper<bool> _hasSelection;

    private bool _isCheckingUpdate = false;

    // Guards the workshop update summary prompt against stacking when a
    // manual check finishes while the first-check prompt is still open.
    private bool _isWorkshopUpdatePromptShowing = false;
    private object? _checkUpdateActivity = null;
    private CancellationTokenSource? _checkUpdateCts = null;

    private IDisposable _checkClipboardTimer;
    private bool _isCheckingClipboard = false;
    private string? _lastClipboardText = null;

    private IDisposable _autoRedownloadTimer;

    // Per-addon retry state for AutoRedownload: consecutive failed attempts
    // push the next try further out instead of retrying every timer tick.
    private readonly Dictionary<WorkshopVpkAddon, (int Attempts, DateTimeOffset NextTryTime)> _autoRedownloadBackoff = new();

    private IDisposable _backupTimer;

    public MainWindowViewModel(SaveManager saveManager, AppSettings appSettings, IAppWindowManager windowManager, IDownloadService downloadService, HttpClient httpClient, DownloadItemListViewModel downloadItemListViewModel)
    {
        ArgumentNullException.ThrowIfNull(appSettings);
        ArgumentNullException.ThrowIfNull(windowManager);
        ArgumentNullException.ThrowIfNull(downloadService);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(downloadItemListViewModel);
        _saveManager = saveManager;
        _appSettings = appSettings;
        _windowManager = windowManager;
        _downloadService = downloadService;
        _httpClient = httpClient;
        _downloadItemListViewModel = downloadItemListViewModel;

        _addonRootNotNullObservable = this.WhenAnyValue(x => x.AddonRoot).Select(root => root != null);

        _isEmptyDirectory = this.WhenAnyValue(x => x.AddonRoot, x => x.IsOpeningDirectory, (addonRoot, isOpeningDirectory) => addonRoot is null && !isOpeningDirectory)
            .ToProperty(this, nameof(IsEmptyDirectory));

        _addonRootParentSettings = new(this);

        _titleExtraInfo = this.WhenAnyValue(x => x.AddonRoot)
            .Select((addonRoot) =>
            {
                if (addonRoot == null)
                {
                    return "";
                }
                return " - " + addonRoot.DirectoryPath;
            })
            .ToProperty(this, nameof(TitleExtraInfo));

        _hasSelection =
            this.WhenAnyValue(x => x.AddonNodeExplorerViewModel, x => x.AddonNodeExplorerViewModel!.HasSelection, (viewModel, _) => viewModel?.HasSelection ?? false)
            .ToProperty(this, nameof(HasSelection));

        OpenDirectoryCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var path = await ChooseOpenDirectoryInteraction.Handle(Unit.Default);
            if (path == null)
            {
                return;
            }
            if (GamePathUtils.IsAddonsPath(path))
            {
                await ShowDontOpenGameAddonsDirectoryInteraction.Handle(Unit.Default);
                return;
            }
            await OpenDirectoryAsync(path);
        });
        CloseDirectoryCommand = ReactiveCommand.CreateFromTask(CloseDirectoryAsync, _addonRootNotNullObservable);
        ImportCommand = ReactiveCommand.CreateFromTask(ImportAsync, _addonRootNotNullObservable);
        ImportAddonRootFileCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var filePath = await ChooseAddonRootFileToImportInteraction.Handle(Unit.Default);
            if (filePath is null)
            {
                return;
            }

            var explorerViewModel = AddonNodeExplorerViewModel;
            if (explorerViewModel is null)
            {
                return;
            }
            var addonRoot = explorerViewModel.AddonRoot;
            using var blockAutoCheck = addonRoot.BlockAutoCheck();

            IEnumerable<AddonNodeSave> nodeSaves;
            try
            {
                nodeSaves = AddonRoot.Deserialize(File.ReadAllText(filePath)).Nodes;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception ocurred during importing .addonroot file: {FilePath}", filePath);
                await ShowExceptionInteraction.Handle(ex);
                return;
            }

            var importedGroup = AddonNode.Create<AddonGroup>(addonRoot, explorerViewModel.CurrentGroup);
            importedGroup.Name = importedGroup.Parent.GetUniqueChildName(Texts.ImportedGroup);
            explorerViewModel.SelectNode(importedGroup);
            foreach (var nodeSave in nodeSaves)
            {
                AddonNode.LoadSave(nodeSave, addonRoot, importedGroup);
            }
            addonRoot.Check();
        }, _addonRootNotNullObservable);

        OpenSettingsWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenSettingsWindow());
        OpenProblemListWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenProblemListWindow(), _addonRootNotNullObservable);
        OpenDownloadListWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenDownloadListWindow());
        OpenIgnoredWorkshopUpdatesWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenIgnoredWorkshopUpdatesWindow(), _addonRootNotNullObservable);
        OpenTagManagerWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenTagManagerWindow(), _addonRootNotNullObservable);
        OpenVpkConflictListWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenVpkConflictListWindow(), _addonRootNotNullObservable);
        OpenWorkshopVpkFinderWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenWorkshopVpkFinderWindow());
        OpenFileCleanerWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenFileCleanerWindow(), _addonRootNotNullObservable);
        OpenAddonNameAutoSetterWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenAddonNameAutoSetterWindow(), _addonRootNotNullObservable);
        OpenFileNameFixerWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenFileNameFixerWindow(), _addonRootNotNullObservable);

        PushCommand = ReactiveCommand.CreateFromTask(PushAsync, _addonRootNotNullObservable);
        CheckCommand = ReactiveCommand.Create(Check, _addonRootNotNullObservable);
        ClearCachesCommand = ReactiveCommand.Create(ClearCaches, _addonRootNotNullObservable);
        RandomlySelectCommand = 
            ReactiveCommand.CreateFromTask(async () => await ShowItemsRandomSelectedInteraction.Handle(RandomlySelect()), _addonRootNotNullObservable);
        RandomlySelectForSelectedItemsCommand = 
            ReactiveCommand.CreateFromTask(async () => await ShowItemsRandomSelectedInteraction.Handle(RandomlySelect(true)), this.WhenAnyValue(x => x.HasSelection));
        DeleteRedundantVpkFilesCommand = ReactiveCommand.CreateFromTask(() => DeleteRedundantVpkFilesAsync(), _addonRootNotNullObservable);
        DeleteRedundantVpkFilesForSelectedItemsCommand = ReactiveCommand.CreateFromTask(() => DeleteRedundantVpkFilesAsync(true), this.WhenAnyValue(x => x.HasSelection));
        ExportSelectedItemsAsAddonRootFile = ReactiveCommand.CreateFromTask(async () =>
        {
            var filePath = await SaveAddonRootFileInteraction.Handle(Unit.Default);
            if (filePath is null)
            {
                return;
            }

            try
            {
                var explorerViewModel = AddonNodeExplorerViewModel;
                if (explorerViewModel is null)
                {
                    return;
                }

                var save = new AddonRootSave
                {
                    Nodes = [.. explorerViewModel.SelectedNodes.Select(node => node.CreateSave())]
                };
                await Task.Run(() => FileSystemUtils.AtomicWriteAllText(filePath, AddonRoot.Serialize(save)));

                await ShowSaveAddonRootFileSuccessInteraction.Handle(filePath);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during exporting .addonroot file: {FilePath}", filePath);
                await ShowExceptionInteraction.Handle(ex);
                return;
            }
        }, this.WhenAnyValue(x => x.HasSelection));
        DeleteAddonsWithMissingFilesCommand = ReactiveCommand.CreateFromTask(() => DeleteAddonsWithMissingFilesAsync(), _addonRootNotNullObservable);
        DeleteAddonsWithMissingFilesForSelectedItemsCommand = ReactiveCommand.CreateFromTask(() => DeleteAddonsWithMissingFilesAsync(true), this.WhenAnyValue(x => x.HasSelection));

        OpenAboutWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenAboutWindow());
        CheckUpdateCommand = ReactiveCommand.Create(() => CheckUpdate(false));
        OpenLogDirectoryCommand = ReactiveCommand.Create(Utils.OpenLogDirectory);
        DismissGamePathBannerCommand = ReactiveCommand.Create(() =>
        {
            _isGamePathBannerDismissed = true;
            this.RaisePropertyChanged(nameof(IsGamePathBannerVisible));
        });

        _appSettings.WhenAnyValue(x => x.GamePath)
            .Skip(1)
            .Subscribe(_ => _isGamePathBannerDismissed = false)
            .DisposeWith(_disposables);

        _appSettings.WhenAnyValue(x => x.GamePath)
            .CombineLatest(this.WhenAnyValue(x => x.AddonRoot))
            .Subscribe(args =>
            {
                var (gamePath, addonRoot) = args;
                if (addonRoot is not null)
                {
                    addonRoot.GamePath = gamePath;
                }
                this.RaisePropertyChanged(nameof(IsGamePathValid));
                this.RaisePropertyChanged(nameof(IsGamePathBannerVisible));
                this.RaisePropertyChanged(nameof(GamePathBannerMessage));
            })
            .DisposeWith(_disposables);
        _appSettings.WhenAnyValue(x => x.IgnoreHalfLife2FilesForVpkAddonConflicts)
            .Subscribe(_ =>
            {
                bool ignoreHl2 = _appSettings.IgnoreHalfLife2FilesForVpkAddonConflicts;
                _vpkAddonConflictCheckSettings = new()
                {
                    IgnoringFileSet = new VpkAddonConflictIgnoringFileSet([], [
                        () => _appSettings.WaitCustomVpkAddonConflictIgnoringFiles(),
                        () => ignoreHl2 ? CommonVpkAddonConflictIgnoringFiles.HalfLife2 : null
                    ])
                };
            })
            .DisposeWith(_disposables);

        this.WhenAnyValue(x => x.AddonNodeExplorerViewModel)
            .Subscribe(explorerViewModel =>
            {
                if (_addonNodeExplorerViewModelDisposables != null)
                {
                    _addonNodeExplorerViewModelDisposables.Dispose();
                    _addonNodeExplorerViewModelDisposables = null;
                }
                if (explorerViewModel == null)
                {
                    return;
                }
                _addonNodeExplorerViewModelDisposables = new();
                var disposables = _addonNodeExplorerViewModelDisposables;
                explorerViewModel.DisposeWith(disposables);
                explorerViewModel.SortMethod = _appSettings.AddonNodeSortMethod;
                explorerViewModel.IsAscendingOrder = _appSettings.IsAddonNodeAscendingOrder;
                explorerViewModel.ListItemViewKind = _appSettings.AddonNodeListItemViewKind;
                explorerViewModel.WhenAnyValue(x => x.SortMethod)
                    .BindTo(_appSettings, x => x.AddonNodeSortMethod)
                    .DisposeWith(disposables);
                explorerViewModel.WhenAnyValue(x => x.IsAscendingOrder)
                    .BindTo(_appSettings, x => x.IsAddonNodeAscendingOrder)
                    .DisposeWith(disposables);
                explorerViewModel.WhenAnyValue(x => x.ListItemViewKind)
                    .BindTo(_appSettings, x => x.AddonNodeListItemViewKind)
                    .DisposeWith(disposables);
                _appSettings.WhenAnyValue(x => x.AddonNodeSortMethod)
                    .BindTo(explorerViewModel, x => x.SortMethod)
                    .DisposeWith(disposables);
                _appSettings.WhenAnyValue(x => x.IsAddonNodeAscendingOrder)
                    .BindTo(explorerViewModel, x => x.IsAscendingOrder)
                    .DisposeWith(disposables);
                _appSettings.WhenAnyValue(x => x.AddonNodeListItemViewKind)
                    .BindTo(explorerViewModel, x => x.ListItemViewKind)
                    .DisposeWith(disposables);
            });

        this.WhenAnyValue(x => x.AddonRoot)
            .Subscribe(_ =>
            {
                LastPushDateTime = null;
                this.RaisePropertyChanged(nameof(IsGamePathBannerVisible));
            });

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            
        });

        _checkClipboardTimer = DispatcherTimer.Run(() =>
        {
            CheckClipboard();
            return true;
        }, CheckClipboardInterval);

        _autoRedownloadTimer = DispatcherTimer.Run(() =>
        {
            AutoRedownload();
            return true;
        }, AutoRedownloadInterval);

        _backupTimer = DispatcherTimer.Run(() =>
        {
            BackUpIfNeed();
            return true;
        }, BackupInterval);
        this.WhenAnyValue(x => x.AddonRoot)
            .Subscribe(_ => BackUpIfNeed());

        MessageBus.Current.Listen<AddonNodeJumpMessage>()
            .Subscribe(msg =>
            {
                var explorerViewModel = AddonNodeExplorerViewModel;
                if (explorerViewModel is null)
                {
                    return;
                }

                // Clear search/filter/flatten synchronously and scroll target into view.
                explorerViewModel.JumpToNode(msg.Target);
                _windowManager.MainWindow?.Activate();
            })
            .DisposeWith(_disposables);
    }

    public event Action? ShowCheckingUpdateWindow = null;

    public event Action? CloseCheckingUpdateWindow = null;

    public ViewModelActivator Activator { get; } = new();

    public AppSettings AppSettings => _appSettings; 

    public bool CanSave => _addonRoot?.CanSave == true;

    public bool RequestSave
    {
        get
        {
            if (_addonRoot == null)
            {
                return false;
            }
            return _addonRoot.RequestSave;
        }
        set
        {
            if (_addonRoot != null)
            {
                _addonRoot.RequestSave = value;
            }
        }
    }

    public AddonRoot? AddonRoot => _addonRoot;

    private void SetCurrentRoot(AddonRoot? root)
    {
        var previous = _addonRoot;
        if (previous == root)
        {
            return;
        }

        _addonRoot = root;
        AddonNodeExplorerViewModel = null;
        if (previous != null)
        {
            previous.NewDownloadItem -= OnAddonRootNewDownloadItem;
            previous.Pushed -= OnAddonRootPushed;
            _ = DisposeAddonRootSafelyAsync(previous);
        }
        if (root != null)
        {
            root.NewDownloadItem += OnAddonRootNewDownloadItem;
            root.Pushed += OnAddonRootPushed;
            AddonNodeExplorerViewModel = new(root);
        }
        this.RaisePropertyChanged(nameof(AddonRoot));
    }

    private void LoadDirectory(string path, bool higherVersion)
    {
        var root = new AddonRoot();
        var blockAutoCheck = root.BlockAutoCheck();
        try
        {
            root.DirectoryPath = path;
            root.ParentSettings = _addonRootParentSettings;
            root.TaskScheduler = TaskScheduler.FromCurrentSynchronizationContext();
            root.DownloadService = _downloadService;
            root.HttpClient = _httpClient;
            root.LoadFile(higherVersion);
        }
        catch
        {
            blockAutoCheck.Dispose();
            _ = DisposeAddonRootSafelyAsync(root);
            throw;
        }

        SetCurrentRoot(root);
        var firstRenderStopwatch = System.Diagnostics.Stopwatch.StartNew();
        Dispatcher.UIThread.Post(
            () => PerformanceLog.Record("first-render", firstRenderStopwatch.ElapsedMilliseconds),
            DispatcherPriority.Render);

        // Defer the initial check until the first frame is visible.
        Dispatcher.UIThread.Post(() =>
        {
            using (blockAutoCheck)
            {
                if (!ReferenceEquals(_addonRoot, root))
                {
                    return;
                }
                using (PerformanceLog.Measure("root-check-sync"))
                {
                    root.Check();
                }
                _ = PromptWorkshopUpdatesAfterCheckAsync(root);
            }
        }, DispatcherPriority.Background);
    }

    private static async Task DisposeAddonRootSafelyAsync(AddonRoot root)
    {
        try
        {
            await root.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during disposing AddonRoot.");
        }
    }

    public bool IsOpeningDirectory
    {
        get => _isOpeningDirectory;
        private set => this.RaiseAndSetIfChanged(ref _isOpeningDirectory, value);
    }

    public bool IsEmptyDirectory => _isEmptyDirectory.Value;

    public bool IsGamePathValid => GamePathUtils.CheckValidity(_appSettings.GamePath);

    public bool IsGamePathBannerVisible => _addonRoot is not null && !_isGamePathBannerDismissed && !IsGamePathValid;

    public string GamePathBannerMessage => string.IsNullOrWhiteSpace(_appSettings.GamePath)
        ? Texts.GamePathNotConfiguredBannerMessage
        : Texts.GamePathInvalidBannerMessage;

    public AddonNodeExplorerViewModel? AddonNodeExplorerViewModel
    {
        get => _addonNodeExplorerViewModel;
        private set => this.RaiseAndSetIfChanged(ref _addonNodeExplorerViewModel, value);
    }

    public string TitleExtraInfo => _titleExtraInfo.Value;

    public bool HasSelection => _hasSelection.Value;

    public DateTime? LastPushDateTime
    {
        get => _lastPushDateTime;
        private set => this.RaiseAndSetIfChanged(ref _lastPushDateTime, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> OpenDirectoryCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CloseDirectoryCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ImportCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ImportAddonRootFileCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenSettingsWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenDownloadListWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenIgnoredWorkshopUpdatesWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenProblemListWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenTagManagerWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenVpkConflictListWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenWorkshopVpkFinderWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenFileCleanerWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenAddonNameAutoSetterWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenFileNameFixerWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> PushCommand { get; } 

    public ReactiveCommand<RxVoid, RxVoid> CheckCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearCachesCommand { get; } 

    public ReactiveCommand<RxVoid, Unit> RandomlySelectCommand { get; }

    public ReactiveCommand<RxVoid, Unit> RandomlySelectForSelectedItemsCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DeleteRedundantVpkFilesCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DeleteRedundantVpkFilesForSelectedItemsCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ExportSelectedItemsAsAddonRootFile { get; }

    public ReactiveCommand<RxVoid, RxVoid> DeleteAddonsWithMissingFilesCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DeleteAddonsWithMissingFilesForSelectedItemsCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenAboutWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CheckUpdateCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenLogDirectoryCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DismissGamePathBannerCommand { get; }

    public Interaction<(bool Settings, Exception Error), SaveFailureChoice> SaveFailureInteraction { get; } = new();

    public Interaction<Exception, Unit> ShowExceptionInteraction { get; } = new();

    public Interaction<Unit, string?> ChooseOpenDirectoryInteraction { get; } = new();

    public Interaction<Unit, string?> ChooseAddonRootFileToImportInteraction { get; } = new();

    public Interaction<Unit, string?> SaveAddonRootFileInteraction { get; } = new();

    public Interaction<AddonRootDeserializationException, Unit> ShowAddonRootDeserializationExceptionInteraction { get; } = new();

    public Interaction<AddonRoot.ImportResult, Unit> ShowImportResultInteraction { get; } = new();

    public Interaction<Exception, Unit> ShowImportErrorInteraction { get; } = new();

    public Interaction<AddonRoot.PushResult, Unit> ShowPushSuccessInteraction { get; } = new();

    public Interaction<Exception, Unit> ShowPushErrorInteraction { get; } = new();

    public Interaction<string, bool> ShowInvalidGamePathInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowCheckUpdateFailedInteraction { get; } = new();

    public Interaction<string, UpdateRequestReply> ShowUpdateRequestInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowCurrentVersionLatestInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowDontOpenGameAddonsDirectoryInteraction { get; } = new();

    public Interaction<string, bool> ShowAutoDetectWorkshopItemLinkDialogInteraction { get; } = new();

    public Interaction<string, bool> ConfirmOpenHigherVersionFileInteraction { get; } = new();

    public Interaction<WorkshopVpkAddon.DeleteRedundantVpkFilesReport, bool> ConfirmDeleteRedundantVpkFilesInteraction { get; } = new();

    public Interaction<WorkshopVpkAddon.DeleteRedundantVpkFilesReport, Unit> ShowDeleteRedundantVpkFilesSuccessInteraction { get; } = new();

    public Interaction<string, Unit> ShowSaveAddonRootFileSuccessInteraction { get; } = new();

    public Interaction<int, Unit> ShowItemsRandomSelectedInteraction { get; } = new();

    public Interaction<int, bool> ConfirmDeleteAddonsWithMissingFilesInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowAddonsWithMissingFilesNotFoundInteraction { get; } = new();

    public Interaction<IReadOnlyList<string>, WorkshopUpdatePromptReply> ShowWorkshopUpdatePromptInteraction { get; } = new();

    public async void InitIfNot()
    {
        if (_inited)
        {
            return;
        }
        _inited = true;

        try
        {
            CheckUpdate(true);

            // Try to open the LastOpenDirectory.
            var lastOpenDir = _appSettings.LastOpenDirectory;
            if (lastOpenDir != null)
            {
                _appSettings.LastOpenDirectory = null;
                _appSettings.TrySave();
                if (Directory.Exists(lastOpenDir))
                {
                    await OpenDirectoryAsync(lastOpenDir);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during MainWindowViewModel.InitIfNot.");
        }
    }

    public async Task OpenDirectoryAsync(string dirPath)
    {
        ArgumentNullException.ThrowIfNull(dirPath);

        if (IsOpeningDirectory || _leavingDirectory)
        {
            return;
        }

        IsOpeningDirectory = true;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (GamePathUtils.IsAddonsPath(dirPath))
                {
                    return;
                }

                string versionFilePath = Path.Join(dirPath, AddonRoot.VersionFileName);
                string? versionText;
                try
                {
                    versionText = File.ReadAllText(versionFilePath);
                }
                catch (FileNotFoundException)
                {
                    versionText = null;
                }

                bool openedHigherVersion = Version.TryParse(versionText, out var version) && version > AppGlobal.Version;
                if (openedHigherVersion &&
                    !await ConfirmOpenHigherVersionFileInteraction.Handle($"{dirPath} v{version}"))
                {
                    return;
                }

                if (_addonRoot != null && !await PrepareToLeaveAsync(shutdown: false))
                {
                    return;
                }
                LoadDirectory(dirPath, openedHigherVersion);
                _appSettings.LastOpenDirectory = dirPath;
            }, DispatcherPriority.Default);
        }
        catch (AddonRootDeserializationException ex)
        {
            Log.Error(ex, "Exception occurred during the deserialization of the AddonRoot. Directory Path: {DirectoryPath}", dirPath);
            await ShowAddonRootDeserializationExceptionInteraction.Handle(ex);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open addon directory {DirectoryPath}.", dirPath);
            await ShowExceptionInteraction.Handle(ex);
        }
        finally
        {
            IsOpeningDirectory = false;
        }
    }

    internal async Task<bool> PrepareToLeaveAsync(bool shutdown)
    {
        if (_leavingDirectory || (shutdown && IsOpeningDirectory))
        {
            return false;
        }
        _leavingDirectory = true;
        try
        {
            // Keep the current library alive until links are committed or restored.
            if (!_pushTask.IsCompleted)
            {
                await _pushTask;
            }
            return await _saveManager.PrepareToLeaveAsync(
                async (item, ex) => await SaveFailureInteraction.Handle((item is AppSettings, ex)),
                shutdown ? null : this);
        }
        finally
        {
            _leavingDirectory = false;
        }
    }

    private async Task CloseDirectoryAsync()
    {
        if (!IsOpeningDirectory && await PrepareToLeaveAsync(shutdown: false))
        {
            SetCurrentRoot(null);
            _appSettings.LastOpenDirectory = null;
        }
    }

    public void Save()
    {
        _addonRoot?.Save();
    }

    public Func<CancellationToken, Task>? CaptureAsyncSaveAction()
        => ((ISaveable?)_addonRoot)?.CaptureAsyncSaveAction();

    private async Task ImportAsync()
    {
        if (_addonRoot is null)
        {
            return;
        }

        using var blockAutoCheck = _addonRoot.BlockAutoCheck();
        AddonRoot.ImportResult result;
        try
        {
            result = await _addonRoot.ImportAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during the import of the AddonRoot.");
            await ShowImportErrorInteraction.Handle(ex);
            return;
        }
        _addonRoot.Check();
        await ShowImportResultInteraction.Handle(result);
    }

    private Task PushAsync()
    {
        if (_addonRoot is null || IsOpeningDirectory || _leavingDirectory || !_pushTask.IsCompleted)
        {
            return Task.CompletedTask;
        }
        return _pushTask = PushAndReportAsync(_addonRoot);
    }

    private async Task PushAndReportAsync(AddonRoot root)
    {
        AddonRoot.PushResult result;
        try
        {
            root.Check();
            result = await Task.Run(root.Push);
        }
        catch (InvalidGamePathException)
        {
            bool openSettings = await ShowInvalidGamePathInteraction.Handle(root.GamePath);
            if (openSettings)
            {
                _windowManager.OpenSettingsWindow();
            }
            return;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during the push of the AddonRoot.");
            await ShowPushErrorInteraction.Handle(ex);
            return;
        }
        if (result.HasFailures || _appSettings.IsPushSuccessMessageVisible)
        {
            await ShowPushSuccessInteraction.Handle(result);
        }
    }

    public void Check()
    {
        // Manual check-all: the other update-prompt trigger (#52). Push,
        // import and refresh call AddonRoot.Check() directly and never
        // prompt.
        if (AddonRoot is { } root)
        {
            root.Check();
            _ = PromptWorkshopUpdatesAfterCheckAsync(root);
        }
    }

    // Waits for the just-started root check to finish, then offers the
    // workshop update summary prompt once. Abandons silently when the
    // setting is off, the directory was switched/closed meanwhile, or a
    // prompt is already showing.
    private async Task PromptWorkshopUpdatesAfterCheckAsync(AddonRoot root)
    {
        try
        {
            if (root.CheckTask is { } checkTask)
            {
                await checkTask;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred while waiting for the check before the workshop update prompt.");
            return;
        }

        if (!_appSettings.IsWorkshopUpdatePromptEnabled
            || _isWorkshopUpdatePromptShowing
            || !ReferenceEquals(_addonRoot, root)
            || !root.IsValid)
        {
            return;
        }

        var candidates = WorkshopUpdatePromptPlanner.GetPromptCandidates(
            root.GetDescendants().OfType<WorkshopVpkAddon>());
        if (candidates.Count == 0)
        {
            return;
        }

        WorkshopUpdatePromptReply reply;
        _isWorkshopUpdatePromptShowing = true;
        try
        {
            reply = await ShowWorkshopUpdatePromptInteraction.Handle(
                candidates.Select(addon => addon.Name).ToArray());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during the workshop update prompt.");
            return;
        }
        finally
        {
            _isWorkshopUpdatePromptShowing = false;
        }

        if (!ReferenceEquals(_addonRoot, root) || !root.IsValid)
        {
            return;
        }

        switch (reply)
        {
            case WorkshopUpdatePromptReply.UpdateAll:
                // Two-step manual download per item, started together;
                // DownloadService limits the actual downloads. Failures
                // only leave their problem marks, no second prompt.
                await Task.WhenAll(candidates.Select(UpdateWorkshopAddonAsync));
                break;
            case WorkshopUpdatePromptReply.IgnoreThisVersion:
                foreach (var addon in candidates)
                {
                    if (addon.IsValid
                        && WorkshopUpdatePromptPlanner.GetUpdateAvailableProblem(addon) is { } problem)
                    {
                        addon.IgnoredUpdateTimeUpdated = problem.TimeUpdated;
                    }
                }
                break;
            case WorkshopUpdatePromptReply.Later:
            default:
                break;
        }
    }

    private static async Task UpdateWorkshopAddonAsync(WorkshopVpkAddon addon)
    {
        // Re-verify at execution time: the item may have been removed,
        // updated or ignored while the prompt was open.
        if (!WorkshopUpdatePromptPlanner.IsPromptCandidate(addon))
        {
            return;
        }
        try
        {
            // Same two steps as the property panel's manual download: wait
            // out any running check first, then force the download.
            await addon.CheckDownloadAsync();
            if (addon.IsValid)
            {
                await addon.CheckDownloadAsync(forceDownload: true);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during updating a workshop addon from the update prompt.");
        }
    }

    public void ClearCaches()
    {
        if (_addonRoot != null)
        {
            foreach (var addonNode in _addonRoot.GetDescendants())
            {
                addonNode.ClearCaches();
            }
            ThumbnailCache.Clear(_addonRoot);
        }
    }

    public int RandomlySelect(bool forSelectedItems = false)
    {
        IEnumerable<AddonGroup>? targets = forSelectedItems ?
            AddonNodeExplorerViewModel?.SelectedNodes.SelectMany(node => node.GetSelfAndDescendants()).OfType<AddonGroup>() :
            AddonRoot?.GetDescendants().OfType<AddonGroup>();
        if (targets is null)
        {
            return 0;
        }
        int count = 0;
        foreach (var group in targets)
        {
            if (group.EnableOneChildRandomlyIfSingleRandom())
            {
                count++;
            }
        }
        return count;
    }

    public async void CheckUpdate(bool silenced)
    {
        if (!silenced)
        {
            ShowCheckingUpdateWindow?.Invoke();
        }
        if (_isCheckingUpdate)
        {
            return;
        }

        _isCheckingUpdate = true;
        var activity = new object();
        _checkUpdateActivity = activity;
        _checkUpdateCts = new();
        AppUpdateCheckResult? checkResult = null;
        bool cancelled = false;
        try
        {
            checkResult = await AppGlobal.CheckUpdateAsync(_httpClient, _appSettings.IsCheckPrereleaseUpdateEnabled, _checkUpdateCts.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during CheckUpdate.");
        }
        finally
        {
            if (activity == _checkUpdateActivity)
            {
                _isCheckingUpdate = false;
                _checkUpdateActivity = null;
                _checkUpdateCts?.Dispose();
                _checkUpdateCts = null;
            }
            CloseCheckingUpdateWindow?.Invoke();
        }
        if (cancelled || checkResult is null)
        {
            return;
        }

        switch (checkResult.Status)
        {
            case AppUpdateCheckStatus.Failed:
                if (!silenced)
                {
                    await ShowCheckUpdateFailedInteraction.Handle(Unit.Default);
                }
                break;
            case AppUpdateCheckStatus.UpToDate:
                if (!silenced)
                {
                    await ShowCurrentVersionLatestInteraction.Handle(Unit.Default);
                }
                break;
            case AppUpdateCheckStatus.UpdateAvailable:
                {
                    string latestTag = checkResult.LatestTagName!;
                    if (silenced && AppUpdateChecker.IsVersionSuppressed(latestTag, _appSettings.SuppressedUpdateRequestVersion))
                    {
                        break;
                    }
                    var reply = await ShowUpdateRequestInteraction.Handle(latestTag);
                    if (reply == UpdateRequestReply.GoToDownload)
                    {
                        Utils.OpenWebsite(checkResult.ReleaseHtmlUrl ?? AppGlobal.GithubReleasesUrl);
                    }
                    else if (reply == UpdateRequestReply.Ignore)
                    {
                        _appSettings.SuppressedUpdateRequestVersion = latestTag;
                    }
                    break;
                }
        }
    }

    public void CancelCheckUpdate()
    {
        if (!_isCheckingUpdate)
        {
            return;
        }

        _isCheckingUpdate = false;
        _checkUpdateActivity = null;
        _checkUpdateCts!.Cancel();
        _checkUpdateCts!.Dispose();
        _checkUpdateCts = null;
    }

    public async void CheckClipboard()
    {
        if (_isCheckingClipboard)
        {
            return;
        }
        _isCheckingClipboard = true;

        async Task Check()
        {
            string? clipboardText = await GetClipboardText();
            if (_disposed)
            {
                return;
            }
            if (clipboardText == _lastClipboardText)
            {
                return;
            }
            _lastClipboardText = clipboardText;

            var explorerViewModel = AddonNodeExplorerViewModel;

            if (explorerViewModel != null && _appSettings.IsAutoDetectWorkshopItemLinkInClipboard)
            {
                if (clipboardText != null)
                {
                    if (PublishedFileUtils.TryParsePublishedFileIdLink(clipboardText, out var id))
                    {
                        bool confirm = await ShowAutoDetectWorkshopItemLinkDialogInteraction.Handle(clipboardText);
                        if (confirm)
                        {
                            // A collection link looks like an item link;
                            // route it to the collection flow instead of
                            // creating a single node that would download
                            // a preview image as a fake VPK (#4).
                            bool isCollection = false;
                            if (_addonRoot is { } root)
                            {
                                try
                                {
                                    var details = await PublishedFileUtils.GetPublishedFileDetailsAsync(id, root.HttpClient, root.SteamApiKey, CancellationToken.None);
                                    isCollection = details.IsSucceeded && details.Content.IsCollection;
                                }
                                catch (Exception)
                                {
                                    // Detection failed: fall through to the
                                    // single-item path; the check-time
                                    // guard still prevents a fake download.
                                }
                            }
                            if (isCollection)
                            {
                                await explorerViewModel.OpenNewWorkshopCollectionAsync(id.ToString());
                            }
                            else
                            {
                                var addon = explorerViewModel.NewWorkshopAddon();
                                addon.PublishedFileId = id;
                            }
                        }
                    }
                }
            }
        }
        async Task<string?> GetClipboardText()
        {
            var clipboard = _windowManager.MainWindow?.Clipboard;
            if (clipboard == null)
            {
                return null;
            }
            try
            {
                return await clipboard.TryGetTextAsync();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during opening clipboard");
            }
            return null;
        }
        try
        {
            await Check();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during CheckClipboard.");
        }
        finally
        {
            _isCheckingClipboard = false;
        }
    }

    public void AutoRedownload()
    {
        if (_addonRoot == null)
        {
            return;
        }
        if (!_appSettings.IsAutoRedownload)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var seen = new HashSet<WorkshopVpkAddon>();
        foreach (var addonNode in _addonRoot.GetDescendants())
        {
            if (addonNode is not WorkshopVpkAddon workshopVpkAddon)
            {
                continue;
            }
            seen.Add(workshopVpkAddon);

            if (workshopVpkAddon.VpkFilePath != null)
            {
                // The file is back: forget the retry state.
                _autoRedownloadBackoff.Remove(workshopVpkAddon);
                continue;
            }

            int attempts = 1;
            if (_autoRedownloadBackoff.TryGetValue(workshopVpkAddon, out var state))
            {
                if (now < state.NextTryTime)
                {
                    continue;
                }
                attempts = state.Attempts + 1;
            }

            // Auto redownload is an explicit opt-in, so it downloads directly
            // instead of only marking the item as download-required.
            _ = workshopVpkAddon.CheckDownloadAsync(forceDownload: true);

            // Back off exponentially: a persistently failing item must not be
            // retried on every 5-second tick and saturate the connection.
            TimeSpan delay = attempts switch
            {
                1 => TimeSpan.FromSeconds(30),
                2 => TimeSpan.FromMinutes(2),
                3 => TimeSpan.FromMinutes(10),
                _ => TimeSpan.FromMinutes(30),
            };
            _autoRedownloadBackoff[workshopVpkAddon] = (attempts, now + delay);
        }

        // Prune state for addons that no longer exist.
        if (_autoRedownloadBackoff.Count > 0)
        {
            var stale = new List<WorkshopVpkAddon>();
            foreach (var addon in _autoRedownloadBackoff.Keys)
            {
                if (!seen.Contains(addon))
                {
                    stale.Add(addon);
                }
            }
            foreach (var addon in stale)
            {
                _autoRedownloadBackoff.Remove(addon);
            }
        }
    }

    public void BackUpIfNeed()
    {
        if (!_appSettings.IsFileBackupEnabled)
        {
            return;
        }
        try
        {
            AddonRoot?.BackUpIfNeed(_appSettings.MaxRetainedBackupFileCount, _appSettings.FileBackupIntervalMinutes);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during periodic backup.");
        }
    }

    public void DummyCrash()
    {
        throw new Exception("dummy crash");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        _disposables.Dispose();
        _addonNodeExplorerViewModelDisposables?.Dispose();
        SetCurrentRoot(null);
        _checkClipboardTimer.Dispose();
        _autoRedownloadTimer.Dispose();
        _backupTimer.Dispose();
    }

    private async Task DeleteRedundantVpkFilesAsync(bool selectedItems = false)
    {
        var addonRoot = AddonRoot;
        if (addonRoot is null)
        {
            return;
        }

        IEnumerable<AddonNode>? targetAddons = selectedItems ?
            AddonNodeExplorerViewModel?.SelectedNodes?.SelectMany(addon => addon.GetSelfAndDescendants()) :
            addonRoot.GetDescendants();
        if (targetAddons is null)
        {
            return;
        }

        try
        {
            var report = WorkshopVpkAddon.DeleteRedundantVpkFilesReport.Combine(
                targetAddons.OfType<WorkshopVpkAddon>().Select(addon => addon.RequestDeleteRedundantVpkFiles()));
            bool confirm = await ConfirmDeleteRedundantVpkFilesInteraction.Handle(report);
            if (!confirm)
            {
                return;
            }
            report.Execute();
            await ShowDeleteRedundantVpkFilesSuccessInteraction.Handle(report);
        }
        catch (Exception ex)
        {
            await ShowExceptionInteraction.Handle(ex);
        }
    }

    private async Task DeleteAddonsWithMissingFilesAsync(bool selectedItems = false)
    {
        var explorerViewModel = AddonNodeExplorerViewModel;
        if (explorerViewModel is null)
        {
            return;
        }

        IEnumerable<AddonNode> targetAddons = selectedItems ?
            explorerViewModel.SelectedNodes.SelectMany(addon => addon.GetSelfAndDescendants()) :
            explorerViewModel.AddonRoot.GetDescendants();
        var addonsToDelete = new List<AddonNode>();
        foreach (var addon in targetAddons)
        {
            if (addon.RequireFile)
            {
                bool filePresent = true;
                var filePath = addon.FullFilePath;
                try
                {
                    filePresent = FileSystemUtils.Exists(filePath);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Exception occurred during getting the existence of the file system entry: {Path}", filePath);
                }
                if (!filePresent)
                {
                    addonsToDelete.Add(addon);
                }
            }
        }
        int count = addonsToDelete.Count;
        if (count == 0)
        {
            await ShowAddonsWithMissingFilesNotFoundInteraction.Handle(Unit.Default);
            return;
        }
        bool confirm = await ConfirmDeleteAddonsWithMissingFilesInteraction.Handle(count);
        if (!confirm)
        {
            return;
        }
        var deletionTasks = new (Task, string)[count];
        for (int i = 0; i < count; i++)
        {
            var addon = addonsToDelete[i];
            var nodePath = addon.NodePath;
            deletionTasks[i] = (addon.DestroyAsync(), nodePath);
        }
        await explorerViewModel.ShowDeletionProgressInteraction.Handle(deletionTasks);
    }

    private void OnAddonRootNewDownloadItem(IDownloadItem downloadItem)
    {
        _downloadItemListViewModel.Add(downloadItem);
    }

    private void OnAddonRootPushed()
    {
        LastPushDateTime = DateTime.Now;
    }
}

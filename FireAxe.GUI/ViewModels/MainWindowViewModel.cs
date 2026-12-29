using Avalonia.Threading;
using ReactiveUI;
using Serilog;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using FireAxe.Resources;
using System.Reactive.Disposables.Fluent;
using Avalonia.Input.Platform;

namespace FireAxe.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IActivatableViewModel, ISaveable, IDisposable
{
    public string RandomlySelectSelectionHeader => $"{Texts.RandomlySelect} {Texts.HintSelectedItems}";
    public string DeleteRedundantVpkFilesSelectionHeader => $"{Texts.DeleteRedundantVpkFiles} {Texts.HintSelectedItems}";
    public string DeleteAddonsWithMissingFilesSelectionHeader => $"{Texts.DeleteAddonsWithMissingFiles} {Texts.HintSelectedItems}";

    private class AddonRootParentSettings : IAddonRootParentSettings
    {
        private readonly MainWindowViewModel _mainWindowViewModel;

        internal AddonRootParentSettings(MainWindowViewModel mainWindowViewModel)
        {
            _mainWindowViewModel = mainWindowViewModel;
        }

        public bool IsAutoEnableDependenciesOnCheck => _mainWindowViewModel._appSettings.IsAutoEnableDependenciesOnCheck;

        public bool IsAutoUpdateWorkshopItem => _mainWindowViewModel._appSettings.IsAutoUpdateWorkshopItem;

        public bool IsAutoDownloadOnCheck => _mainWindowViewModel._appSettings.IsAutoDownloadOnCheck;

        public string SteamApiKey => _mainWindowViewModel._appSettings.EffectiveSteamApiKey;

        public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings => _mainWindowViewModel._vpkAddonConflictCheckSettings;
    }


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
    private readonly IProxyGenerationProvider _routes;
    private readonly DownloadItemListViewModel _downloadItemListViewModel;

    private AddonRoot? _addonRoot = null;
    private readonly IObservable<bool> _addonRootNotNullObservable;

    private bool _isOpeningDirectory = false;
    private bool _leavingDirectory;
    private readonly ObservableAsPropertyHelper<bool> _isEmptyDirectory;
    private bool _isGamePathBannerDismissed = false;

    private readonly AddonRootParentSettings _addonRootParentSettings;
    private VpkAddonConflictCheckSettings _vpkAddonConflictCheckSettings = VpkAddonConflictCheckSettings.Default;

    private readonly DeploymentGate _deployments = new();
    private readonly AutoPushCoordinator _autoPush;
    private DateTime? _lastPushDateTime = null;

    private AddonNodeExplorerViewModel? _addonNodeExplorerViewModel = null;

    private readonly ObservableAsPropertyHelper<string> _titleExtraInfo;

    private readonly ObservableAsPropertyHelper<bool> _hasSelection;

    private readonly AppUpdateSession _appUpdate;
    private readonly CancellationTokenSource _announcementCancellation = new();
    private readonly Queue<AppAnnouncement> _announcements = new();
    private int _announcementRequestVersion;

    // Guards the workshop update summary prompt against stacking when a
    // manual check finishes while the first-check prompt is still open.
    private bool _isWorkshopUpdatePromptShowing = false;

    private IDisposable _checkClipboardTimer;
    private bool _isCheckingClipboard = false;
    private string? _lastClipboardText = null;

    private IDisposable _autoRedownloadTimer;

    // Per-addon retry state for AutoRedownload: consecutive failed attempts
    // push the next try further out instead of retrying every timer tick.
    private readonly Dictionary<WorkshopVpkAddon, (int Attempts, DateTimeOffset NextTryTime)> _autoRedownloadBackoff = new();

    private IDisposable _backupTimer;

    private static void BindQuickFilterBar(AppSettings settings, AddonNodeExplorerViewModel explorer, CompositeDisposable disposables)
    {
        explorer.IsQuickFilterBarVisible = settings.ShowQuickFilterBar;
        settings.WhenAnyValue(x => x.ShowQuickFilterBar)
            .BindTo(explorer, x => x.IsQuickFilterBarVisible)
            .DisposeWith(disposables);
        explorer.WhenAnyValue(x => x.IsQuickFilterBarVisible)
            .Subscribe(value =>
            {
                if (settings.ShowQuickFilterBar != value) settings.ShowQuickFilterBar = value;
            })
            .DisposeWith(disposables);
    }

    public MainWindowViewModel(SaveManager saveManager, AppSettings appSettings, IAppWindowManager windowManager, IDownloadService downloadService, IProxyGenerationProvider routes, DownloadItemListViewModel downloadItemListViewModel)
        : this(saveManager, appSettings, windowManager, downloadService, routes, downloadItemListViewModel, null)
    {
    }

    internal MainWindowViewModel(SaveManager saveManager, AppSettings appSettings, IAppWindowManager windowManager,
        IDownloadService downloadService, IProxyGenerationProvider routes, DownloadItemListViewModel downloadItemListViewModel,
        AutoPushDeployment? deployment)
    {
        ArgumentNullException.ThrowIfNull(appSettings);
        ArgumentNullException.ThrowIfNull(windowManager);
        ArgumentNullException.ThrowIfNull(downloadService);
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(downloadItemListViewModel);
        _saveManager = saveManager;
        _appSettings = appSettings;
        _appUpdate = new(visible => IsAppUpdateProgressVisible = visible);
        _windowManager = windowManager;
        _downloadService = downloadService;
        _routes = routes;
        _downloadItemListViewModel = downloadItemListViewModel;
        _deployments.Released += ApplyDeferredGamePath;
        _autoPush = new(_deployments, deployment);
        ConnectAutoPush();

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
            var explorerViewModel = AddonNodeExplorerViewModel;
            if (explorerViewModel is null || IsOpeningDirectory || _leavingDirectory) return;
            var group = explorerViewModel.CurrentGroup;
            var filePath = await ChooseAddonRootFileToImportInteraction.Handle(Unit.Default);
            if (filePath is null || _disposed || AddonNodeExplorerViewModel != explorerViewModel
                || !explorerViewModel.IsValid || explorerViewModel.CurrentGroup != group)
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
                Log.Error(ex, "Exception occurred during importing .addonroot file: {FilePath}", filePath);
                if (ex is IOException or UnauthorizedAccessException or AddonRootDeserializationException)
                    await ShowImportFileFailureInteraction.Handle((filePath, ex));
                else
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
            await ShowFileImportedInteraction.Handle(importedGroup.Children.Count);
        }, _addonRootNotNullObservable);

        OpenSettingsWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenSettingsWindow());
        OpenProblemListWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenProblemListWindow(), _addonRootNotNullObservable);
        OpenDownloadListWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenDownloadListWindow());
        OpenIgnoredWorkshopUpdatesWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenIgnoredWorkshopUpdatesWindow(), _addonRootNotNullObservable);
        OpenTagManagerWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenTagManagerWindow(), _addonRootNotNullObservable);
        OpenDeploymentWindowCommand = ReactiveCommand.Create(() =>
        {
            if (CanPreviewDeployment) _windowManager.OpenDeploymentWindow();
        }, this.WhenAnyValue(x => x.CanPreviewDeployment));
        OpenVpkResourceUsageWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenVpkResourceUsageWindow(), _addonRootNotNullObservable);
        OpenVpkDuplicateFinderWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenVpkDuplicateFinderWindow(), _addonRootNotNullObservable);
        OpenDependencyTreeWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenDependencyTreeWindow(), _addonRootNotNullObservable);
        OpenIgnoreManagerCommand = ReactiveCommand.Create(_windowManager.OpenVpkConflictIgnoreManager, _addonRootNotNullObservable);
        OpenVpkConflictListWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenVpkConflictListWindow(), _addonRootNotNullObservable);
        OpenWorkshopVpkFinderWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenWorkshopVpkFinderWindow());
        OpenFileCleanerWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenFileCleanerWindow(), _addonRootNotNullObservable);
        OpenAddonNameAutoSetterWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenAddonNameAutoSetterWindow(), _addonRootNotNullObservable);
        OpenFileNameFixerWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenFileNameFixerWindow(), _addonRootNotNullObservable);

        PushCommand = ReactiveCommand.CreateFromTask(PushAsync, _addonRootNotNullObservable);
        ToggleAutoPushPauseCommand = ReactiveCommand.Create(_autoPush.TogglePause,
            this.WhenAnyValue(x => x.CanToggleAutoPushPause));
        RollbackPushCommand = ReactiveCommand.CreateFromTask(RollbackPushAsync, this.WhenAnyValue(x => x.CanRollbackPush));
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
            var explorer = AddonNodeExplorerViewModel;
            if (explorer is null || IsOpeningDirectory || _leavingDirectory) return;
            var selection = explorer.SelectedNodes.ToArray();
            bool Current() => !_disposed && explorer == AddonNodeExplorerViewModel && explorer.IsValid
                && selection.Length > 0 && explorer.SelectedNodes.SequenceEqual(selection);
            var filePath = await SaveAddonRootFileInteraction.Handle(Unit.Default);
            if (filePath is null || !Current())
            {
                return;
            }

            try
            {
                var save = new AddonRootSave
                {
                    Nodes = [.. selection.Select(node => node.CreateSave())]
                };
                await Task.Run(() => FileSystemUtils.AtomicWriteAllText(filePath, AddonRoot.Serialize(save)));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during exporting .addonroot file: {FilePath}", filePath);
                if (_disposed) return;
                if (ex is IOException or UnauthorizedAccessException)
                    await ShowExportResultInteraction.Handle((filePath, ex, Current()));
                else
                    await ShowExceptionInteraction.Handle(ex);
                return;
            }

            if (!_disposed) await ShowExportResultInteraction.Handle((filePath, null, false));
        }, this.WhenAnyValue(x => x.HasSelection));
        DeleteAddonsWithMissingFilesCommand = ReactiveCommand.CreateFromTask(() => DeleteAddonsWithMissingFilesAsync(), _addonRootNotNullObservable);
        DeleteAddonsWithMissingFilesForSelectedItemsCommand = ReactiveCommand.CreateFromTask(() => DeleteAddonsWithMissingFilesAsync(true), this.WhenAnyValue(x => x.HasSelection));

        OpenAboutWindowCommand = ReactiveCommand.Create(() => _windowManager.OpenAboutWindow());
        CheckUpdateCommand = ReactiveCommand.Create(() => CheckUpdate(false));
        CheckAnnouncementsCommand = ReactiveCommand.CreateFromTask(() => FetchAnnouncementsAsync(manual: true),
            this.WhenAnyValue(x => x.IsCheckingAnnouncements, checking => !checking));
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
                    if (addonRoot.GamePath != gamePath)
                    {
                        if (IsPushing)
                        {
                            _deferGamePath = true;
                            _autoPush.Leave();
                            return;
                        }
                        ChangeGamePath(addonRoot, gamePath);
                    }
                }
                RefreshPushSnapshot();
                this.RaisePropertyChanged(nameof(IsGamePathValid));
                this.RaisePropertyChanged(nameof(IsGamePathBannerVisible));
                this.RaisePropertyChanged(nameof(GamePathBannerMessage));
            })
            .DisposeWith(_disposables);
        _appSettings.WhenAnyValue(x => x.IsSteamAnonymousWorkshopMetadataEnabled,
                x => x.IsThirdPartyWorkshopMetadataEnabled, x => x.WorkshopMetadataSourcePriority,
                x => x.SteamApiKey, x => x.SteamApiKeyVerifiedKeyHash)
            .Subscribe(_ => _addonRoot?.UpdateWorkshopSourceGeneration(_appSettings.WorkshopMetadataSourcePriority,
                _appSettings.IsSteamAnonymousWorkshopMetadataEnabled, _appSettings.IsThirdPartyWorkshopMetadataEnabled))
            .DisposeWith(_disposables);
        MessageBus.Current.Listen<ConflictChange>()
            .Subscribe(change =>
            {
                if (change.Root != AddonRoot) return;
                if (change.GlobalFile is { } file)
                    _appSettings.CustomVpkConflictIgnoreRules = [.. _appSettings.CustomVpkConflictIgnoreRules, file];
                else QueueConflictScan(change.Root);
            }).DisposeWith(_disposables);
        _appSettings.WhenAnyValue(x => x.IgnoreHalfLife2FilesForVpkAddonConflicts, x => x.CustomVpkConflictIgnoreRules)
            .Subscribe(_ =>
            {
                bool ignoreHl2 = _appSettings.IgnoreHalfLife2FilesForVpkAddonConflicts;
                _vpkAddonConflictCheckSettings = new()
                {
                    IgnoringFileSet = new VpkConflictIgnoreRules(_appSettings.CustomVpkConflictIgnoreRules,
                        new VpkAddonConflictIgnoringFileSet([], [
                            () => ignoreHl2 ? CommonVpkAddonConflictIgnoringFiles.HalfLife2 : null
                        ]))
                };
                if (AddonRoot is { } root) QueueConflictScan(root);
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
                BindQuickFilterBar(_appSettings, explorerViewModel, disposables);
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

        MessageBus.Current.Listen<OpenDependencyTreeMessage>()
            .Subscribe(msg => _windowManager.OpenDependencyTreeWindow(msg.FocusAddon))
            .DisposeWith(_disposables);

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

    internal Func<bool>? ResumeUpdate { get; set; }
    public event Action? ManualUpdateRequested;
    public event Action? ManualAnnouncementsRequested;

    public bool IsCheckingAnnouncements
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsAppUpdateProgressVisible
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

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

    private int _scanRevision;

    private async void QueueConflictScan(AddonRoot root)
    {
        var revision = ++_scanRevision;
        try
        {
            await Task.Delay(160);
            if (revision != _scanRevision || root != AddonRoot || !root.IsValid) return;
            if (root.CheckVpkAddonConflictsTask is { } pending)
            {
                await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }
            if (revision != _scanRevision || root != AddonRoot || !root.IsValid) return;
            var result = await root.CheckVpkAddonConflictsAsync();
            if (revision == _scanRevision && root == AddonRoot && root.IsValid)
                MessageBus.Current.SendMessage(new ConflictScan(root, result));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to refresh conflicts");
        }
    }

    private void SetCurrentRoot(AddonRoot? root)
    {
        var previous = _addonRoot;
        if (previous == root)
        {
            return;
        }

        StopWatchingPlan();
        _addonRoot = root;
        _pushedPlanSignature = null;
        _errorPlanSignature = null;
        SetPushState(PushState.Synced);
        AddonNodeExplorerViewModel = null;
        if (previous != null)
        {
            previous.NewDownloadItem -= OnAddonRootNewDownloadItem;
            _ = DisposeAddonRootSafelyAsync(previous);
        }
        if (root != null)
        {
            root.NewDownloadItem += OnAddonRootNewDownloadItem;
            AddonNodeExplorerViewModel = new(root);
            root.GamePath = _appSettings.GamePath;
            WatchPlan(root);
            var current = root.ComputeEffectivePushPlanSignature();
            _pushedPlanSignature = root.TryComputeInstalledGamePushPlanSignature() ?? current;
            ReconcilePlan(current);
        }
        _autoPush.Attach(root, AddonNodeExplorerViewModel?.Imports,
            _appSettings.IsAutoPushEnabled, _appSettings.AutoPushDebounceMilliseconds);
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
            root.SteamAnonymousMetadataClient = _appSettings.SteamAnonymousMetadataClient;
            root.UpdateWorkshopSourceGeneration(_appSettings.WorkshopMetadataSourcePriority,
                _appSettings.IsSteamAnonymousWorkshopMetadataEnabled, _appSettings.IsThirdPartyWorkshopMetadataEnabled);
            root.TaskScheduler = TaskScheduler.FromCurrentSynchronizationContext();
            root.DownloadService = _downloadService;
            root.ProxyGenerations = _routes;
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

    public AppAnnouncement? CurrentAnnouncement => _announcements.TryPeek(out var current) ? current : null;

    public void CheckAnnouncements()
    {
        if (!_disposed && !IsCheckingAnnouncements) _ = FetchAnnouncementsAsync(manual: true);
    }

    private async Task FetchAnnouncementsAsync(bool manual = false)
    {
        if (_disposed || IsCheckingAnnouncements) return;
        // A manual refresh supersedes a still-pending startup request.
        int version = ++_announcementRequestVersion;
        try
        {
            if (manual)
            {
                IsCheckingAnnouncements = true;
                ManualAnnouncementsRequested?.Invoke();
            }

            AppAnnouncementFetchResult result;
            try
            {
                result = await AppAnnouncementService.FetchDetailedAsync(_routes, AppGlobal.CurrentAppVersion,
                    AppGlobal.PreferChinese, _appSettings.GitHubMirrorMode, _appSettings.CustomGitHubMirrorPrefix,
                    _announcementCancellation.Token);
            }
            catch (OperationCanceledException) when (_disposed) { return; }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not retrieve announcements.");
                result = new(false, [], AppUpdateFailure.Unexpected);
            }
            if (_disposed || version != _announcementRequestVersion) return;

            if (!result.Succeeded)
            {
                if (manual) await ShowCheckAnnouncementsFailedInteraction.Handle(result);
                return;
            }
            if (result.Announcements.Count == 0)
            {
                if (manual) await ShowNoActiveAnnouncementsInteraction.Handle(Unit.Default);
                return;
            }

            // Manual checks replay the current feed without changing future startup dismissals.
            if (manual) _announcements.Clear();
            var queued = _announcements.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var item in result.Announcements)
                if ((manual || !_appSettings.DismissedAnnouncementIds.Contains(item.Id)) && queued.Add(item.Id))
                    _announcements.Enqueue(item);
            NotifyAnnouncementChanged();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not present announcements.");
        }
        finally
        {
            if (manual) IsCheckingAnnouncements = false;
        }
    }

    private void NotifyAnnouncementChanged()
    {
        this.RaisePropertyChanged(nameof(CurrentAnnouncement));
    }

    public void DismissCurrentAnnouncement()
    {
        if (!_announcements.TryDequeue(out var current)) return;
        _appSettings.DismissAnnouncement(current.Id);
        NotifyAnnouncementChanged();
    }

    public void OpenAnnouncementLink()
    {
        if (CurrentAnnouncement?.LinkUrl is { Length: > 0 } url) Utils.OpenWebsite(url);
    }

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

    public ReactiveCommand<RxVoid, RxVoid> OpenDeploymentWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenVpkResourceUsageWindowCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> OpenVpkDuplicateFinderWindowCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> OpenDependencyTreeWindowCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenIgnoreManagerCommand { get; }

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

    public ReactiveCommand<RxVoid, RxVoid> CheckAnnouncementsCommand { get; }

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

    public ReactiveCommand<RxVoid, RxVoid> RollbackPushCommand { get; }
    public Interaction<PushSnapshotSummary, bool> ConfirmRollbackInteraction { get; } = new();
    public Interaction<PushRollbackRefusedException, Unit> RollbackRefusedInteraction { get; } = new();
    public Interaction<Unit, Unit> RollbackSucceededInteraction { get; } = new();
    public Interaction<Exception, Unit> ShowPushErrorInteraction { get; } = new();

    public Interaction<Unit, bool> RequestPushElevationInteraction { get; } = new();

    public Interaction<string, bool> ShowInvalidGamePathInteraction { get; } = new();

    public Interaction<AppUpdateCheckResult, Unit> ShowCheckUpdateFailedInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowNoActiveAnnouncementsInteraction { get; } = new();

    public Interaction<AppAnnouncementFetchResult, Unit> ShowCheckAnnouncementsFailedInteraction { get; } = new();

    public Interaction<AppUpdateCheckResult, UpdateRequestReply> ShowUpdateRequestInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowCurrentVersionLatestInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowDontOpenGameAddonsDirectoryInteraction { get; } = new();

    public Interaction<string, bool> ShowAutoDetectWorkshopItemLinkDialogInteraction { get; } = new();

    public Interaction<WorkshopReview, WorkshopChoice> ReviewDependenciesInteraction { get; } = new();

    public Interaction<(string DirectoryPath, Version FileVersion), bool> ConfirmOpenHigherVersionFileInteraction { get; } = new();

    public Interaction<(WorkshopVpkAddon.DeleteRedundantVpkFilesReport Report, bool Selected), bool> ConfirmDeleteRedundantVpkFilesInteraction { get; } = new();

    public Interaction<(Exception Error, bool Selected), Unit> ShowScanFailureInteraction { get; } = new();

    public Interaction<WorkshopVpkAddon.DeleteRedundantVpkFilesReport, Unit> ShowDeleteRedundantVpkFilesSuccessInteraction { get; } = new();

    public Interaction<(string FilePath, Exception Error), Unit> ShowImportFileFailureInteraction { get; } = new();

    public Interaction<int, Unit> ShowFileImportedInteraction { get; } = new();

    public Interaction<(string FilePath, Exception? Error, bool CanRetry), Unit> ShowExportResultInteraction { get; } = new();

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
            if (_appSettings.IsAutoCheckAppUpdateEnabled)
            {
                CheckUpdate(true);
                _ = FetchAnnouncementsAsync(manual: false);
            }

            // Try to open the LastOpenDirectory.
            var lastOpenDir = Program.RestartDirectory ?? _appSettings.LastOpenDirectory;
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
        if (_addonRoot != null) _autoPush.Leave();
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
                    !await ConfirmOpenHigherVersionFileInteraction.Handle((dirPath, version!)))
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
            _autoPush.LeaveCancelled();
            ApplyDeferredGamePath();
        }
    }

    internal async Task<bool> PrepareToLeaveAsync(bool shutdown)
    {
        if (_leavingDirectory || (shutdown && IsOpeningDirectory))
        {
            return false;
        }
        _leavingDirectory = true;
        _autoPush.Leave();
        bool leaving = false;
        var imports = AddonNodeExplorerViewModel?.Imports;
        using var blockImports = imports?.BlockNew();
        using var blockDeletion = _addonRoot?.Deletions.BlockNew();
        try
        {
            if (imports != null) await imports.DrainAsync();
            // Keep the current library alive until links are committed or restored.
            if (!_deployments.Running.IsCompleted)
            {
                await _deployments.Running;
            }
            if (_addonRoot is { } root && !await root.Deletions.DrainAsync()) return false;
            return leaving = await _saveManager.PrepareToLeaveAsync(
                async (item, ex) => await SaveFailureInteraction.Handle((item is AppSettings, ex)),
                shutdown ? null : this);
        }
        finally
        {
            _leavingDirectory = false;
            if (!leaving)
            {
                _autoPush.LeaveCancelled();
                ApplyDeferredGamePath();
            }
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
        if (AddonNodeExplorerViewModel is not { } explorer)
        {
            return;
        }

        AddonRoot.ImportResult? result;
        try
        {
            result = await explorer.Imports.ScanAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during the import of the AddonRoot.");
            await ShowImportErrorInteraction.Handle(ex);
            return;
        }
        if (result == null || !explorer.IsValid) return;
        explorer.AddonRoot.Check();
        await ShowImportResultInteraction.Handle(result);
    }

    private enum PushState { Synced, Dirty, Pushing, Error }

    private PushState _pushState;
    private string? _pushedPlanSignature;
    private string? _errorPlanSignature;
    private readonly HashSet<AddonNode> _watchedNodes = [];
    private readonly HashSet<INotifyCollectionChanged> _watchedCollections = [];
    private bool _planRefreshQueued;
    private bool _treeChanged;

    public bool IsPushDirty => _pushState == PushState.Dirty;
    public bool IsPushing => _pushState == PushState.Pushing;
    public bool IsPushError => IsAutoPushMode ? IsAutoPushError : _pushState == PushState.Error;
    public bool HasPushSnapshot { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool CanRollbackPush => !IsAutoPushMode && HasPushSnapshot && !IsPushing && !_leavingDirectory && !_disposed;

    private void RefreshPushSnapshot()
    {
        HasPushSnapshot = _addonRoot?.TryGetLastPushSnapshot() != null;
        this.RaisePropertyChanged(nameof(CanRollbackPush));
    }

    private void SetPushState(PushState state)
    {
        if (_pushState == state) return;
        _pushState = state;
        this.RaisePropertyChanged(nameof(IsPushDirty));
        this.RaisePropertyChanged(nameof(IsPushing));
        this.RaisePropertyChanged(nameof(CanRollbackPush));
        this.RaisePropertyChanged(nameof(IsPushError));
    }

    private AddonRoot? _watchedRoot;

    private void WatchNode(AddonNode node)
    {
        if (_watchedNodes.Add(node))
        {
            node.PropertyChanged += OnPlanPropertyChanged;
        }
        if (node is IAddonNodeContainer group && group.Nodes is INotifyCollectionChanged nodes && _watchedCollections.Add(nodes))
        {
            nodes.CollectionChanged += OnPlanTreeChanged;
        }
    }

    private void WatchPlan(AddonRoot root)
    {
        _watchedRoot = root;
        root.DescendantNodeCreated += OnPlanNodeCreated;
        root.DescendantNodeDestroyed += OnPlanNodeChanged;
        if (root.Nodes is INotifyCollectionChanged rootNodes && _watchedCollections.Add(rootNodes))
            rootNodes.CollectionChanged += OnPlanTreeChanged;
        foreach (var node in root.GetDescendants()) WatchNode(node);
    }

    private void StopWatchingPlan()
    {
        if (_watchedRoot is { } root)
        {
            root.DescendantNodeCreated -= OnPlanNodeCreated;
            root.DescendantNodeDestroyed -= OnPlanNodeChanged;
            _watchedRoot = null;
        }
        foreach (var node in _watchedNodes) node.PropertyChanged -= OnPlanPropertyChanged;
        foreach (var nodes in _watchedCollections) nodes.CollectionChanged -= OnPlanTreeChanged;
        _watchedCollections.Clear();
        _watchedNodes.Clear();
        _treeChanged = false;
    }

    private void OnPlanTreeChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPlanNodeChanged(null);

    private void OnPlanNodeCreated(AddonNode node)
    {
        WatchNode(node);
        OnPlanNodeChanged(node);
    }

    private void OnPlanNodeChanged(AddonNode? node)
    {
        _autoPush.Observe(node, null);
        _treeChanged = true;
        QueuePlanRefresh();
    }

    private void OnPlanPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AddonNode.IsEnabled) or nameof(AddonNode.IsEnabledInHierarchy)
            or nameof(AddonNode.Priority) or nameof(AddonNode.FullFilePath)
            or nameof(AddonNode.PriorityInHierarchy) or nameof(AddonNode.IsPendingDeletion)
            or nameof(AddonNode.Name) or nameof(AddonNode.FileSize) or nameof(VpkAddon.VpkFilePath)
            or nameof(RefAddonNode.SourceAddonId) or nameof(RefAddonNode.ActualSourceAddon)
            or nameof(WorkshopVpkAddon.PublishedFileId))
        {
            _autoPush.Observe(sender as AddonNode, e.PropertyName);
            QueuePlanRefresh();
        }
    }

    // Coalesce cascading enable changes and collection moves into one traversal per UI batch.
    private void QueuePlanRefresh()
    {
        if (_planRefreshQueued) return;
        _planRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _planRefreshQueued = false;
            if (_addonRoot is not { } root) return;
            if (_treeChanged)
            {
                StopWatchingPlan();
                WatchPlan(root);
            }
            if (!IsPushing && !IsAutoPushMode) ReconcilePlan(root.ComputeEffectivePushPlanSignature());
        }, DispatcherPriority.Background);
    }

    private void ReconcilePlan(string current)
    {
        if (current != _errorPlanSignature) _errorPlanSignature = null;
        SetPushState(_errorPlanSignature != null ? PushState.Error :
            current == _pushedPlanSignature ? PushState.Synced : PushState.Dirty);
    }

    private Task RollbackPushAsync()
    {
        if (!CanRollbackPush || _addonRoot == null || IsOpeningDirectory || _leavingDirectory || _disposed)
            return Task.CompletedTask;
        return _deployments.RunAsync(() => RollbackAndReportAsync(_addonRoot));
    }

    private async Task RollbackAndReportAsync(AddonRoot root)
    {
        using var hold = _appSettings.HoldManualDecision();
        var game = root.GamePath;
        try
        {
            var snapshot = root.TryGetLastPushSnapshot();
            if (snapshot == null)
                throw new PushRollbackRefusedException(PushRollbackRefusalReason.SnapshotChanged);
            if (!await ConfirmRollbackInteraction.Handle(snapshot) || root != _addonRoot ||
                _leavingDirectory || _disposed || IsAutoPushMode || game != root.GamePath) return;
            SetPushState(PushState.Pushing);
            await root.RollbackPushAsync(snapshot);
            if (root != _addonRoot) return;
            _pushedPlanSignature = root.TryComputeInstalledGamePushPlanSignature();
            _errorPlanSignature = null;
            LastPushDateTime = DateTime.Now;
            await RollbackSucceededInteraction.Handle(Unit.Default);
        }
        catch (PushPermissionException ex) when (OperatingSystem.IsWindows() && !Program.IsElevated())
        {
            Log.Warning(ex, "Link permission check failed before rollback.");
            if (await RequestPushElevationInteraction.Handle(Unit.Default))
                _appSettings.HostApp.Restart(elevate: true);
        }
        catch (PushRollbackRefusedException ex)
        {
            await RollbackRefusedInteraction.Handle(ex);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Push rollback failed.");
            await ShowPushErrorInteraction.Handle(ex);
        }
        finally
        {
            if (root == _addonRoot)
            {
                RefreshPushSnapshot();
                if (IsPushing) ReconcilePlan(root.ComputeEffectivePushPlanSignature());
            }
        }
    }

    private Task PushAsync()
    {
        if (_addonRoot is null || IsOpeningDirectory || _leavingDirectory || _disposed)
        {
            return Task.CompletedTask;
        }
        if (IsAutoPushMode && !_autoPush.NeedsManualSync)
        {
            return _autoPush.PushNowAsync();
        }
        return _deployments.RunAsync(() => PushAndReportAsync(_addonRoot, fromAutoPushPause: IsAutoPushMode));
    }

    private async Task<AddonRoot.PushResult> PushAndReconcileAsync(AddonRoot root)
    {
        SetPushState(PushState.Pushing);
        string? published = null;
        try
        {
            root.Check();
            var (result, signature) = await root.PushAsync();
            if (!result.HasFailures)
            {
                published = signature;
                LastPushDateTime = DateTime.Now;
            }
            return result;
        }
        finally
        {
            if (root == _addonRoot)
            {
                var current = root.ComputeEffectivePushPlanSignature();
                RefreshPushSnapshot();
                if (published != null) _pushedPlanSignature = published;
                _errorPlanSignature = published == null ? current : null;
                ReconcilePlan(current);
            }
        }
    }

    private async Task PushAndReportAsync(AddonRoot root, bool fromAutoPushPause = false)
    {
        using var hold = _appSettings.HoldManualDecision();
        var game = root.GamePath;
        if (_appSettings.ShowPushPreview)
        {
            var decision = await _windowManager.ConfirmDeploymentAsync(root);
            if (decision == DeploymentDecision.Cancel || root != _addonRoot || _leavingDirectory
                || _disposed || (!fromAutoPushPause && IsAutoPushMode) || game != root.GamePath) return;
            if (decision == DeploymentDecision.DisableAndPush) _appSettings.ShowPushPreview = false;
        }

        AddonRoot.PushResult result;
        try
        {
            result = await PushAndReconcileAsync(root);
        }
        catch (PushPermissionException ex) when (OperatingSystem.IsWindows() && !Program.IsElevated())
        {
            Log.Warning(ex, "Link permission check failed before push.");
            if (await RequestPushElevationInteraction.Handle(Unit.Default))
                _appSettings.HostApp.Restart(elevate: true);
            return;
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
        if (fromAutoPushPause && !result.HasFailures && root == _addonRoot)
        {
            _autoPush.Reanchor(root);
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
            await addon.UpdateIfNeededAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during updating a workshop addon from the update prompt.");
        }
    }

    public void ClearCaches()
    {
        if (AddonRoot is not { IsValid: true, IsDirectoryPathSet: true } root) return;

        try
        {
            var activeIds = new HashSet<ulong>();
            foreach (var node in root.GetDescendants())
            {
                if (!node.IsValid) continue;
                node.ClearCaches();

                // References share their source's entry in this tree. Pending deletions
                // still belong to the library until committed and may be undone.
                ulong? id = node switch
                {
                    WorkshopVpkAddon workshop => workshop.PublishedFileId,
                    LocalVpkAddon local => local.FormerPublishedFileId,
                    _ => null
                };
                if (id is > 0) activeIds.Add(id.Value);
            }

            if (root == AddonRoot && root.IsValid && Directory.Exists(root.CacheDirectoryPath))
                PreviewFiles.PruneOrphanOriginals(root.CacheDirectoryPath, activeIds);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to clear addon caches or prune orphaned preview images.");
        }
        ThumbnailCache.Clear(root);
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
        return AutoPushCoordinator.Edit(AddonRoot!,
            () => targets.Count(group => group.EnableOneChildRandomlyIfSingleRandom()));
    }

    public async void CheckUpdate(bool silenced)
    {
        if (_disposed) return;
        AppUpdateCheckResult checkResult;
        try
        {
            if (!silenced && ResumeUpdate?.Invoke() == true) return;
            if (!silenced) ManualUpdateRequested?.Invoke();
            using var lease = _routes.Acquire();
            var outcome = await _appUpdate.CheckAsync(silenced, token =>
                AppGlobal.CheckUpdateAsync(lease, _appSettings.IsCheckPrereleaseUpdateEnabled,
                    _appSettings.GitHubMirrorMode, _appSettings.CustomGitHubMirrorPrefix, token), lease.GenerationId);
            if (outcome is null || _disposed) return;
            (checkResult, silenced) = outcome.Value;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during CheckUpdate.");
            if (_disposed) return;
            checkResult = new(AppUpdateCheckStatus.Failed) { Failure = AppUpdateFailure.Unexpected };
        }

        try { await PresentUpdateAsync(checkResult, silenced); }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not present the update check result.");
            if (silenced || _disposed) return;
            try { await ShowExceptionInteraction.Handle(ex); }
            catch (Exception error) { Log.Error(error, "Could not show update check error."); }
        }
    }

    private async Task PresentUpdateAsync(AppUpdateCheckResult checkResult, bool silenced)
    {
        switch (checkResult.Status)
        {
            case AppUpdateCheckStatus.Failed:
                if (!silenced)
                {
                    await ShowCheckUpdateFailedInteraction.Handle(checkResult);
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
                    var reply = await ShowUpdateRequestInteraction.Handle(checkResult);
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

    public void CancelCheckUpdate() => _appUpdate.Cancel();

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
                        var root = explorerViewModel.AddonRoot;
                        var parent = explorerViewModel.CurrentGroup;
                        bool Current() => explorerViewModel.IsValid && AddonNodeExplorerViewModel == explorerViewModel
                            && _addonRoot == root && explorerViewModel.CurrentGroup == parent;
                        if (!await ShowAutoDetectWorkshopItemLinkDialogInteraction.Handle(clipboardText) || !Current()) return;
                        try
                        {
                            var result = await WorkshopReview.RunAsync(root, parent, id, null, false,
                                ReviewDependenciesInteraction, Current, CancellationToken.None);
                            if (result.Choice == WorkshopChoice.Collection)
                                await explorerViewModel.OpenNewWorkshopCollectionAsync(id.ToString());
                            else if (result.Choice == WorkshopChoice.Single)
                                explorerViewModel.NewWorkshopAddon().PublishedFileId = id;
                            else if (result.Main is { } main)
                                explorerViewModel.GotoNode(main);
                        }
                        catch (Exception ex)
                        {
                            if (Current()) await ShowExceptionInteraction.Handle(ex);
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

            if (workshopVpkAddon.Problems.OfType<AddonDownloadFailedProblem>().Any(p => p.BlocksAutoRedownload)) continue;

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
        _autoPush.Dispose();
        _deployments.Released -= ApplyDeferredGamePath;
        _appUpdate.Cancel();
        _announcementCancellation.Cancel();
        _announcementCancellation.Dispose();

        _disposables.Dispose();
        _addonNodeExplorerViewModelDisposables?.Dispose();
        if (_deployments.Running.IsCompleted) SetCurrentRoot(null);
        else _ = DisposeAfterPushAsync();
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

        WorkshopVpkAddon.DeleteRedundantVpkFilesReport? report = null;
        try
        {
            report = WorkshopVpkAddon.DeleteRedundantVpkFilesReport.Combine(
                targetAddons.OfType<WorkshopVpkAddon>().Select(addon => addon.RequestDeleteRedundantVpkFiles()));
            bool confirm = await ConfirmDeleteRedundantVpkFilesInteraction.Handle((report, selectedItems));
            if (!confirm)
            {
                return;
            }
            report.Execute();
            await ShowDeleteRedundantVpkFilesSuccessInteraction.Handle(report);
        }
        catch (Exception ex) when (report is null && ex is IOException or UnauthorizedAccessException)
        {
            // Only the read-only scan is safe to repeat. Execute may have deleted some files.
            await ShowScanFailureInteraction.Handle((ex, selectedItems));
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
            if (addon.RequireFile && !addon.IsPendingDeletion)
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
        if (explorerViewModel.IsValid)
            await explorerViewModel.ShowDeletionInteraction.Handle((addonsToDelete.ToArray(), DeletionMode.Missing));
    }

    private void OnAddonRootNewDownloadItem(IDownloadItem downloadItem)
    {
        _downloadItemListViewModel.Add(downloadItem);
    }

    private async Task DisposeAfterPushAsync()
    {
        await _deployments.Running;
        SetCurrentRoot(null);
    }
}

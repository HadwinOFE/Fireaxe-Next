using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DynamicData;
using DynamicData.Alias;
using DynamicData.Binding;
using Microsoft.Extensions.DependencyInjection;
using FireAxe.Resources;
using ReactiveUI;
using Serilog;
using SharpCompress.Archives;

namespace FireAxe.ViewModels;

public class AddonNodeExplorerViewModel : ViewModelBase, IActivatableViewModel, IValidity, IDisposable
{
    public class MovingNodeViewModel : AddonNodeSimpleViewModel
    {
        private readonly AddonNodeExplorerViewModel _explorerViewModel;

        internal MovingNodeViewModel(AddonNodeExplorerViewModel explorerViewModel, AddonNode addon) : base(addon)
        {
            _explorerViewModel = explorerViewModel;

            MoveHereCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                try
                {
                    MoveHere();
                }
                catch (Exception ex)
                {
                    var nodePath = Addon?.NodePath ?? "null";
                    Log.Error(ex, "Exception occurred during moving the AddonNode: {NodePath}", nodePath);
                    await _explorerViewModel.ShowMoveExceptionInteraction.Handle((ex, nodePath));
                }
            });
        }

        public ReactiveCommand<RxVoid, RxVoid> MoveHereCommand { get; }

        public void Remove()
        {
            if (Addon is { } addon)
            {
                _explorerViewModel._movingNodes.Remove(addon);
            }
        }

        public void MoveHere()
        {
            if (Addon is { } addon)
            {
                addon.MoveTo(_explorerViewModel.CurrentGroup);
            }
            Remove();
        }
    }

    private readonly static TimeSpan SearchThrottleTime = TimeSpan.FromSeconds(0.5);

    private bool _disposed = false;
    private readonly CompositeDisposable _disposables = new();

    private readonly AddonRoot _addonRoot;

    private ReadOnlyObservableCollection<AddonNode> _currentNodes = ReadOnlyObservableCollection<AddonNode>.Empty;
    private IDisposable? _currentNodesSubscription = null;
    private bool _isRefreshCurrentNodesDeferredRequested = false;

    private AddonGroup? _currentGroup = null;

    private readonly ObservableAsPropertyHelper<IEnumerable<AddonNodeNavBarItemViewModel>> _navBarItemViewModels;

    private readonly ObservableValidRefCollection<AddonNode> _selectedNodes = new();
    private readonly ObservableAsPropertyHelper<AddonNode?> _selectedNode;
    private readonly ObservableAsPropertyHelper<bool> _hasSelection;
    private readonly ObservableAsPropertyHelper<bool> _isSingleSelection;
    private readonly ObservableAsPropertyHelper<bool> _isMultipleSelection;
    private readonly ObservableAsPropertyHelper<string?> _selectionNames;

    private readonly ObservableValidRefCollection<AddonNode> _movingNodes = new();
    private readonly ReadOnlyObservableCollection<MovingNodeViewModel> _movingNodeViewModels;

    private AddonNodeSortMethod _sortMethod = AddonNodeSortMethod.None;
    private bool _isAscendingOrder = true;

    private AddonNodeListItemViewKind _listItemViewKind = AddonNodeListItemViewKind.MediumTile;
    private readonly ObservableAsPropertyHelper<bool> _isGridView;
    private readonly ObservableAsPropertyHelper<bool> _isTileView;
    private readonly ObservableAsPropertyHelper<double> _tileViewSize;
    private readonly ObservableAsPropertyHelper<bool> _isTileVirtualizationEnabled;

    private string _searchText = "";
    private string _lastAppliedSearchText = "";
    private readonly ObservableAsPropertyHelper<bool> _isSearchTextClearable;
    private CancellationTokenSource? _searchCts = null;
    private object? _currentSearchId = null;
    private bool _isSearching = false;

    private bool _searchIgnoreCase = true;
    private bool _isSearchFlatten = false;
    private bool _isSearchRegex = false;
    private bool _isFilterEnabled = false;
    private bool _showGuidedEmptyState = false;
    private bool _isCurrentNodesEmpty = true;
    private IEnumerable<string>? _existingTags = null;
    private AddonTagFilterMode _tagFilterMode = AddonTagFilterMode.Or;
    private IEnumerable<string> _selectedTags = [];
    private ISet<string>? _filterTags = null;
    private AddonNodeSearchOptions _searchOptions = new();

    public AddonNodeExplorerViewModel(AddonRoot addonRoot)
    {
        ArgumentNullException.ThrowIfNull(addonRoot);

        _addonRoot = addonRoot;
        ((INotifyCollectionChanged)_currentNodes).CollectionChanged += OnCurrentNodesCollectionChanged;

        _navBarItemViewModels = this.WhenAnyValue(x => x.CurrentGroup)
            .Select(currentGroup =>
            {
                var items = new List<AddonNodeNavBarItemViewModel>();
                AddonGroup? current = currentGroup;
                while (current != null)
                {
                    items.Add(new AddonNodeNavBarItemViewModel(this, current));
                    current = current.Group;
                }
                return items.ToArray().Reverse();
            })
            .ToProperty(this, nameof(NavBarItemViewModels));

        _selectedNodes.DisposeWith(_disposables);
        _selectedNode = DynamicData.Binding.ObservableCollectionEx.ObserveCollectionChanges(_selectedNodes)
            .Select(_ =>
            {
                if (_selectedNodes is [AddonNode selectedNode])
                {
                    return selectedNode;
                }
                return null;
            })
            .ToProperty(this, nameof(SelectedNode));
        _hasSelection = this.WhenAnyValue(x => x.SelectedNodes.Count)
            .Select(count => count > 0)
            .ToProperty(this, nameof(HasSelection));
        _isSingleSelection = this.WhenAnyValue(x => x.SelectedNodes.Count)
            .Select(count => count == 1)
            .ToProperty(this, nameof(IsSingleSelection));
        _isMultipleSelection = this.WhenAnyValue(x => x.SelectedNodes.Count)
            .Select(count => count > 1)
            .ToProperty(this, nameof(IsMultipleSelection));
        _selectionNames = DynamicData.Binding.ObservableCollectionEx.ObserveCollectionChanges(_selectedNodes)
            .Select(_ =>
            {
                if (_selectedNodes.Count == 0)
                {
                    return null;
                }
                return string.Join(", ", _selectedNodes.Select(node => node.Name));
            })
            .ToProperty(this, nameof(SelectionNames));

        _movingNodes.DisposeWith(_disposables);
        _movingNodes.ToObservableChangeSet<ObservableValidRefCollection<AddonNode>, AddonNode>()
            .Transform(addon => new MovingNodeViewModel(this, addon))
            .Bind(out _movingNodeViewModels)
            .Subscribe();

        _isGridView = this.WhenAnyValue(x => x.ListItemViewKind)
            .Select(kind => kind == AddonNodeListItemViewKind.Grid)
            .ToProperty(this, nameof(IsGridView));
        _isTileView = this.WhenAnyValue(x => x.ListItemViewKind)
            .Select(kind => kind.IsTile())
            .ToProperty(this, nameof(IsTileView));
        _tileViewSize = this.WhenAnyValue(x => x.ListItemViewKind)
            .Select(kind => (kind switch
            {
                AddonNodeListItemViewKind.MediumTile => (double?)Application.Current!.FindResource("size_addon_tile"),
                AddonNodeListItemViewKind.LargeTile => (double?)Application.Current!.FindResource("size_addon_tile_large"),
                AddonNodeListItemViewKind.SmallTile => (double?)Application.Current!.FindResource("size_addon_tile_small"),
                _ => null
            }).GetValueOrDefault(200))
            .ToProperty(this, nameof(TileViewSize));
        var appSettings = (Application.Current as App)?.Services.GetService<AppSettings>();
        _isTileVirtualizationEnabled = (appSettings?.WhenAnyValueUnsafe(x => x.IsTileVirtualizationEnabled)
                ?? Observable.Return(true))
            .ToProperty(this, nameof(IsTileVirtualizationEnabled));

        _isSearchTextClearable = this.WhenAnyValue(x => x.SearchText)
            .Select(searchText => searchText.Length > 0)
            .ToProperty(this, nameof(IsSearchTextClearable));

        GotoParentCommand = ReactiveCommand.Create(GotoParent, this.WhenAnyValue(x => x.CurrentGroup).Select(group => group != null));
        GotoRootCommand = ReactiveCommand.Create(() => GotoGroup(null));

        EnableCommand = ReactiveCommand.Create(() => SetSelectionEnabled(true), this.WhenAnyValue(x => x.HasSelection));
        DisableCommand = ReactiveCommand.Create(() => SetSelectionEnabled(false), this.WhenAnyValue(x => x.HasSelection));
        EnableRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionEnabledRecursively(true), this.WhenAnyValue(x => x.HasSelection));
        DisableRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionEnabledRecursively(false), this.WhenAnyValue(x => x.HasSelection));

        MoveCommand = ReactiveCommand.Create(() =>
        {
            this.ThrowIfInvalid();

            var selectedNodes = SelectedNodes.ToArray();
            foreach (var node in selectedNodes)
            {
                AddMovingNode(node);
            }
        }, this.WhenAnyValue(x => x.HasSelection));
        var movingNodesNotEmptyObservable = this.WhenAnyValue(x => x.MovingNodeViewModels.Count).Select(count => count > 0);
        MoveHereCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            this.ThrowIfInvalid();

            var movingNodeViewModels = MovingNodeViewModels.ToArray();
            bool skipAll = false;
            foreach (var movingNodeViewModel in movingNodeViewModels)
            {
                try
                {
                    movingNodeViewModel.MoveHere();
                }
                catch (Exception ex)
                {
                    var nodePath = movingNodeViewModel.Addon?.NodePath ?? "null";
                    Log.Error(ex, "Exception occurred during moving the AddonNode: {NodePath}", nodePath);
                    if (movingNodeViewModels.Length == 1)
                    {
                        await ShowMoveExceptionInteraction.Handle((ex, nodePath));
                    }
                    else if (!skipAll)
                    {
                        var reply = await ShowBatchMoveExceptionInteraction.Handle((ex, nodePath));
                        if (reply == OperationInterruptReply.Abort)
                        {
                            break;
                        }
                        else if (reply == OperationInterruptReply.SkipAll)
                        {
                            skipAll = true;
                        }
                    }
                }
            }
        }, movingNodesNotEmptyObservable);
        CancelMoveCommand = ReactiveCommand.Create(ClearMovingNodes, movingNodesNotEmptyObservable);

        NewGroupCommand = ReactiveCommand.Create(() => { NewGroup(); });
        NewRefAddonCommand = ReactiveCommand.Create(() => { NewRefAddon(); });
        NewWorkshopAddonCommand = ReactiveCommand.Create(() => { NewWorkshopAddon(); });
        NewWorkshopCollectionCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            await OpenNewWorkshopCollectionAsync();
        });
        ImportCurrentGroupCommand = ReactiveCommand.CreateFromTask(ImportCurrentGroupAsync);
        ClearSearchAndFilterCommand = ReactiveCommand.Create(ClearSearchAndFilter);

        CreateRefAddonsBasedOnSelectedCommand = ReactiveCommand.Create(() => { CreateRefAddonsBasedOnSelected(); }, this.WhenAnyValue(x => x.HasSelection));

        DeleteCommand = ReactiveCommand.CreateFromTask(() => DeleteSelectionAsync(permanent: false), this.WhenAnyValue(x => x.HasSelection));
        PermanentDeleteCommand = ReactiveCommand.CreateFromTask(() => DeleteSelectionAsync(permanent: true), this.WhenAnyValue(x => x.HasSelection));

        var hasSelectedWorkshopVpkAddon = DynamicData.Binding.ObservableCollectionEx.ObserveCollectionChanges(_selectedNodes)
            .Select(_ => SelectedNodes.SelectMany(addon => addon.GetSelfAndDescendants()).OfType<WorkshopVpkAddon>().Any());
        var hasSelectedUpdateableAddon = hasSelectedWorkshopVpkAddon;
        SetAutoUpdateStrategyToDefaultRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionAutoUpdateStrategyRecursively(null), hasSelectedUpdateableAddon);
        SetAutoUpdateStrategyToEnabledRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionAutoUpdateStrategyRecursively(true), hasSelectedUpdateableAddon);
        SetAutoUpdateStrategyToDisabledRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionAutoUpdateStrategyRecursively(false), hasSelectedUpdateableAddon);
        OpenWorkshopPageCommand = ReactiveCommand.Create(OpenSelectionWorkshopPage, hasSelectedWorkshopVpkAddon);
        ConvertSelectionToLocalAddonsCommand = ReactiveCommand.CreateFromTask(ConvertSelectionToLocalAddonsAsync, hasSelectedWorkshopVpkAddon);

        // Ensure the validity of the current group.
        this.WhenAnyValue(x => x.CurrentGroup!.IsValid)
            .Subscribe(isValid =>
            {
                if (!isValid)
                {
                    AddonGroup? current = _currentGroup;
                    while (true)
                    {
                        if (current == null)
                        {
                            GotoGroup(null);
                            break;
                        }

                        if (current.IsValid)
                        {
                            GotoGroup(current);
                            break;
                        }

                        current = current.Group;
                    }
                }
            })
            .DisposeWith(_disposables);

        this.WhenAnyValue(x => x.CurrentGroup)
            .Subscribe(_ => SelectedNodes.Clear());

        UpdateFilterTags();
        this.WhenAnyValue(x => x.SelectedTags, x => x.IsFilterEnabled)
            .Skip(1)
            .Throttle(SearchThrottleTime, new System.Reactive.Concurrency.SynchronizationContextScheduler(System.Threading.SynchronizationContext.Current!))
            .Subscribe(_ => 
            {
                if (IsValid)
                {
                    UpdateFilterTags();
                }
            });
        UpdateSearchOptions();
        this.WhenAnyValue(x => x.SearchIgnoreCase,
            x => x.IsSearchFlatten,
            x => x.IsSearchRegex, 
            x => x.TagFilterMode, 
            x => x.FilterTags)
            .Skip(1)
            .Throttle(SearchThrottleTime, new System.Reactive.Concurrency.SynchronizationContextScheduler(System.Threading.SynchronizationContext.Current!))
            .Subscribe(_ => 
            {
                if (IsValid)
                {
                    UpdateSearchOptions();
                }
            });

        this.WhenAnyValue(x => x.SearchText)
            .Skip(1)
            .Throttle(SearchThrottleTime, new System.Reactive.Concurrency.SynchronizationContextScheduler(System.Threading.SynchronizationContext.Current!))
            .Subscribe(_ => 
            {
                if (IsValid && _searchText != _lastAppliedSearchText)
                {
                    RefreshCurrentNodes();
                }
            });
        this.WhenAnyValue(x => x.CurrentGroup, x => x.SortMethod, x => x.IsAscendingOrder, x => x.SearchOptions)
            .Skip(1)
            .Subscribe(_ => RefreshCurrentNodes());

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            AddonRoot.RegisterInvalidHandler(() => IsValid = false)
                .DisposeWith(disposables);
            if (!IsValid)
            {
                return;
            }

            void OnNodeMoved(AddonNode node)
            {
                RefreshCurrentNodesDeferred();
            }
            AddonRoot.DescendantNodeMoved += OnNodeMoved;
            Disposable.Create(() => AddonRoot.DescendantNodeMoved -= OnNodeMoved)
                .DisposeWith(disposables);

            void OnNewNodeIdRegistered(AddonNode node)
            {
                RefreshCurrentNodesDeferred();
            }
            AddonRoot.NewNodeIdRegistered += OnNewNodeIdRegistered;
            Disposable.Create(() => AddonRoot.NewNodeIdRegistered -= OnNewNodeIdRegistered)
                .DisposeWith(disposables);

            UpdateExistingTags();
            DynamicData.Binding.ObservableCollectionEx.ObserveCollectionChanges(AddonRoot.CustomTags)
                .Subscribe(_ => UpdateExistingTags())
                .DisposeWith(disposables);

            Disposable.Create(() =>
            {
                DisposeCurrentNodesSubscription();
            }).DisposeWith(disposables);

            Refresh();
        });
    }

    ~AddonNodeExplorerViewModel()
    {
        Dispose(false);
    }

    public bool IsValid { get; protected set => this.RaiseAndSetIfChanged(ref field, value); } = true;

    public AddonRoot AddonRoot => _addonRoot;

    public AddonGroup? CurrentGroup
    {
        get => _currentGroup;
        private set => this.RaiseAndSetIfChanged(ref _currentGroup, value);
    }

    public ReadOnlyObservableCollection<AddonNode> CurrentNodes
    {
        get => _currentNodes;
        private set
        {
            if (!ReferenceEquals(_currentNodes, value))
            {
                ((INotifyCollectionChanged)_currentNodes).CollectionChanged -= OnCurrentNodesCollectionChanged;
                _currentNodes = value;
                ((INotifyCollectionChanged)_currentNodes).CollectionChanged += OnCurrentNodesCollectionChanged;
                this.RaisePropertyChanged();
            }
            UpdateEmptyStateProperties();
        }
    }

    private void OnCurrentNodesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateEmptyStateProperties();
    }

    public bool ShowGuidedEmptyState
    {
        get => _showGuidedEmptyState;
        set
        {
            if (_showGuidedEmptyState == value)
            {
                return;
            }
            _showGuidedEmptyState = value;
            this.RaisePropertyChanged();
            RaiseEmptyStatePropertiesChanged();
        }
    }

    private bool HasActiveOrAppliedSearchOrFilter =>
        _searchText.Length > 0
        || _lastAppliedSearchText.Length > 0
        || _isFilterEnabled
        || _searchOptions.Tags is not null;

    public bool IsGuidedEmptyGroupVisible =>
        _isCurrentNodesEmpty && !_isSearching && !HasActiveOrAppliedSearchOrFilter && _showGuidedEmptyState;

    public bool IsSimpleEmptyGroupVisible =>
        _isCurrentNodesEmpty && !_isSearching && !HasActiveOrAppliedSearchOrFilter && !_showGuidedEmptyState;

    public bool IsEmptySearchResultVisible =>
        _isCurrentNodesEmpty && !_isSearching && HasActiveOrAppliedSearchOrFilter;

    private void UpdateEmptyStateProperties()
    {
        _isCurrentNodesEmpty = _currentNodes.Count == 0;
        RaiseEmptyStatePropertiesChanged();
    }

    private void RaiseEmptyStatePropertiesChanged()
    {
        this.RaisePropertyChanged(nameof(IsGuidedEmptyGroupVisible));
        this.RaisePropertyChanged(nameof(IsSimpleEmptyGroupVisible));
        this.RaisePropertyChanged(nameof(IsEmptySearchResultVisible));
    }

    public AddonNodeSortMethod SortMethod
    {
        get => _sortMethod;
        set => this.RaiseAndSetIfChanged(ref _sortMethod, value);
    }

    public bool IsAscendingOrder
    {
        get => _isAscendingOrder;
        set => this.RaiseAndSetIfChanged(ref _isAscendingOrder, value);
    }

    public ReadOnlyObservableCollection<MovingNodeViewModel> MovingNodeViewModels => _movingNodeViewModels;

    public ObservableValidRefCollection<AddonNode> SelectedNodes => _selectedNodes;

    public AddonNode? SelectedNode => _selectedNode.Value;

    public bool HasSelection => _hasSelection.Value;

    public bool IsSingleSelection => _isSingleSelection.Value;

    public bool IsMultipleSelection => _isMultipleSelection.Value;

    public string? SelectionNames => _selectionNames.Value;

    public AddonNodeListItemViewKind ListItemViewKind
    {
        get => _listItemViewKind;
        set => this.RaiseAndSetIfChanged(ref _listItemViewKind, value);
    }

    public bool IsGridView => _isGridView.Value;

    public bool IsTileView => _isTileView.Value;

    public double TileViewSize => _tileViewSize.Value;

    public bool IsTileVirtualizationEnabled => _isTileVirtualizationEnabled.Value;

    public IEnumerable<AddonNodeNavBarItemViewModel> NavBarItemViewModels => _navBarItemViewModels.Value;

    public IEnumerable<string>? ExistingTags
    {
        get => _existingTags;
        private set => this.RaiseAndSetIfChanged(ref _existingTags, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            string normalized = value ?? "";
            if (_searchText == normalized)
            {
                return;
            }
            this.RaiseAndSetIfChanged(ref _searchText, normalized);
            RaiseEmptyStatePropertiesChanged();
        }
    }

    public bool IsSearchTextClearable => _isSearchTextClearable.Value;

    public bool IsSearching
    {
        get => _isSearching;
        private set
        {
            if (_isSearching == value)
            {
                return;
            }
            this.RaiseAndSetIfChanged(ref _isSearching, value);
            RaiseEmptyStatePropertiesChanged();
        }
    }

    public bool SearchIgnoreCase
    {
        get => _searchIgnoreCase;
        set => this.RaiseAndSetIfChanged(ref _searchIgnoreCase, value);
    }

    public bool IsSearchFlatten
    {
        get => _isSearchFlatten;
        set => this.RaiseAndSetIfChanged(ref _isSearchFlatten, value);
    }

    public bool IsSearchRegex
    {
        get => _isSearchRegex;
        set => this.RaiseAndSetIfChanged(ref _isSearchRegex, value);
    }

    public bool IsFilterEnabled
    {
        get => _isFilterEnabled;
        set
        {
            if (_isFilterEnabled == value)
            {
                return;
            }
            this.RaiseAndSetIfChanged(ref _isFilterEnabled, value);
            RaiseEmptyStatePropertiesChanged();
        }
    }

    public AddonTagFilterMode TagFilterMode
    {
        get => _tagFilterMode;
        set => this.RaiseAndSetIfChanged(ref _tagFilterMode, value);
    }

    public IEnumerable<string> SelectedTags
    {
        get => _selectedTags;
        set
        {
            _selectedTags = value;
            this.RaisePropertyChanged();
        }
    }

    public ISet<string>? FilterTags
    {
        get => _filterTags;
        private set
        {
            if (AreTagSetsEqual(_filterTags, value))
            {
                return;
            }
            _filterTags = value;
            this.RaisePropertyChanged();
        }
    }

    public AddonNodeSearchOptions SearchOptions
    {
        get => _searchOptions;
        private set
        {
            if (ReferenceEquals(_searchOptions, value))
            {
                return;
            }
            this.RaiseAndSetIfChanged(ref _searchOptions, value);
            RaiseEmptyStatePropertiesChanged();
        }
    }


    public ReactiveCommand<RxVoid, RxVoid> GotoParentCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> GotoRootCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> EnableCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DisableCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> EnableRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DisableRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> MoveCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> MoveHereCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CancelMoveCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> NewGroupCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> NewRefAddonCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> NewWorkshopAddonCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> NewWorkshopCollectionCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ImportCurrentGroupCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearSearchAndFilterCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CreateRefAddonsBasedOnSelectedCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> DeleteCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> PermanentDeleteCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SetAutoUpdateStrategyToDefaultRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SetAutoUpdateStrategyToEnabledRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SetAutoUpdateStrategyToDisabledRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenWorkshopPageCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ConvertSelectionToLocalAddonsCommand { get; }


    private string? _dropImportStatusText;

    // Status-bar text shown while dropped archives are being extracted;
    // null when no extraction is running.
    public string? DropImportStatusText
    {
        get => _dropImportStatusText;
        private set => this.RaiseAndSetIfChanged(ref _dropImportStatusText, value);
    }


    // Copies dropped .vpk files into the current group (or the root) and
    // imports them, mirroring the Import button's flow. Dropped archives
    // (.zip/.rar/.7z) are extracted first: their .vpk entries keep the
    // archive's folder hierarchy, so the import below recreates it as
    // groups; when every .vpk entry sits under a single top-level folder,
    // that one folder level is unwrapped. Files that are neither .vpk
    // files nor archives are ignored, and a file that already exists at
    // its target path is skipped instead of overwritten.
    public async Task ImportDroppedFilesAsync(IReadOnlyList<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var vpkFilePaths = new List<string>();
        var archiveFilePaths = new List<string>();
        int ignoredFileCount = 0;
        foreach (var filePath in filePaths)
        {
            var extension = Path.GetExtension(filePath);
            if (!File.Exists(filePath))
            {
                ignoredFileCount++;
            }
            else if (string.Equals(extension, ".vpk", StringComparison.OrdinalIgnoreCase))
            {
                vpkFilePaths.Add(filePath);
            }
            else if (IsArchiveFileExtension(extension))
            {
                archiveFilePaths.Add(filePath);
            }
            else
            {
                ignoredFileCount++;
            }
        }
        if (vpkFilePaths.Count == 0 && archiveFilePaths.Count == 0)
        {
            if (ignoredFileCount > 0)
            {
                await ShowDropImportSummaryInteraction.Handle(Texts.DropImportNoVpkFilesMessage.FormatNoThrow(ignoredFileCount));
            }
            return;
        }

        string targetDirectoryPath = CurrentGroup?.FullFilePath ?? _addonRoot.DirectoryPath;
        var skippedFileNames = new List<string>();
        var failedArchiveNames = new List<string>();
        var noVpkArchiveNames = new List<string>();
        var unsafeEntryKeys = new List<string>();
        var failedEntryNames = new List<string>();
        int landedFileCount = 0;
        var statusProgress = new Progress<string>(text => DropImportStatusText = text);
        try
        {
            landedFileCount = await Task.Run(() =>
            {
                int landed = 0;
                foreach (var filePath in vpkFilePaths)
                {
                    string fileName = Path.GetFileName(filePath);
                    string targetFilePath = Path.Join(targetDirectoryPath, fileName);
                    if (File.Exists(targetFilePath))
                    {
                        skippedFileNames.Add(fileName);
                        continue;
                    }
                    File.Copy(filePath, targetFilePath);
                    landed++;
                }
                for (int archiveIndex = 0; archiveIndex < archiveFilePaths.Count; archiveIndex++)
                {
                    string archiveFilePath = archiveFilePaths[archiveIndex];
                    string archiveFileName = Path.GetFileName(archiveFilePath);
                    string archiveDirectoryName = Path.GetFileNameWithoutExtension(archiveFileName);
                    if (string.IsNullOrWhiteSpace(archiveDirectoryName))
                    {
                        archiveDirectoryName = archiveFileName;
                    }
                    string archiveTargetDirectoryPath = Path.Join(targetDirectoryPath, archiveDirectoryName);
                    ArchiveExtractionOutcome outcome;
                    try
                    {
                        outcome = ExtractArchiveVpkFiles(archiveFilePath, archiveTargetDirectoryPath, statusProgress, archiveIndex, archiveFilePaths.Count, archiveFileName);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Exception occurred during extracting the dropped archive: {FilePath}", archiveFilePath);
                        failedArchiveNames.Add(archiveFileName);
                        continue;
                    }
                    landed += outcome.ExtractedFileCount;
                    skippedFileNames.AddRange(outcome.SkippedFileNames.Select(name => Path.Join(archiveDirectoryName, name)));
                    unsafeEntryKeys.AddRange(outcome.UnsafeEntryKeys);
                    failedEntryNames.AddRange(outcome.FailedEntryNames.Select(name => Path.Join(archiveDirectoryName, name)));
                    if (!outcome.HasVpkEntries)
                    {
                        noVpkArchiveNames.Add(archiveFileName);
                    }
                }
                return landed;
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during copying dropped files into {DirectoryPath}.", targetDirectoryPath);
            await ShowImportErrorInteraction.Handle(ex);
            return;
        }
        finally
        {
            DropImportStatusText = null;
        }

        if (landedFileCount > 0)
        {
            using var blockAutoCheck = _addonRoot.BlockAutoCheck();
            AddonRoot.ImportResult result;
            try
            {
                result = await _addonRoot.ImportAsync(CurrentGroup);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during the import of dropped files.");
                await ShowImportErrorInteraction.Handle(ex);
                return;
            }
            _addonRoot.Check();
            await ShowImportResultInteraction.Handle(result);
        }

        if (skippedFileNames.Count > 0 || failedArchiveNames.Count > 0 || noVpkArchiveNames.Count > 0
            || unsafeEntryKeys.Count > 0 || failedEntryNames.Count > 0 || ignoredFileCount > 0)
        {
            var messages = new List<string>();
            if (skippedFileNames.Count > 0)
            {
                messages.Add(Texts.DropImportSkippedExistingFilesMessage.FormatNoThrow(skippedFileNames.Count, string.Join(", ", skippedFileNames)));
            }
            if (failedArchiveNames.Count > 0)
            {
                messages.Add(Texts.DropImportArchiveFailedMessage.FormatNoThrow(string.Join(", ", failedArchiveNames)));
            }
            if (noVpkArchiveNames.Count > 0)
            {
                messages.Add(Texts.DropImportArchiveNoVpkMessage.FormatNoThrow(string.Join(", ", noVpkArchiveNames)));
            }
            if (unsafeEntryKeys.Count > 0)
            {
                messages.Add(Texts.DropImportUnsafeEntryMessage.FormatNoThrow(string.Join(", ", unsafeEntryKeys)));
            }
            if (failedEntryNames.Count > 0)
            {
                messages.Add(Texts.DropImportEntryExtractFailedMessage.FormatNoThrow(string.Join(", ", failedEntryNames)));
            }
            if (ignoredFileCount > 0)
            {
                messages.Add(Texts.DropImportIgnoredFilesMessage.FormatNoThrow(ignoredFileCount));
            }
            await ShowDropImportSummaryInteraction.Handle(string.Join("\n", messages));
        }
    }

    private static bool IsArchiveFileExtension(string? extension)
        => string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".rar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".7z", StringComparison.OrdinalIgnoreCase);

    private sealed class ArchiveExtractionOutcome
    {
        public int ExtractedFileCount { get; set; }

        public bool HasVpkEntries { get; set; }

        public List<string> SkippedFileNames { get; } = new();

        public List<string> UnsafeEntryKeys { get; } = new();

        public List<string> FailedEntryNames { get; } = new();
    }

    private sealed class PendingArchiveEntry
    {
        public PendingArchiveEntry(IArchiveEntry entry, string entryKey, string[] segments)
        {
            Entry = entry;
            EntryKey = entryKey;
            Segments = segments;
        }

        public IArchiveEntry Entry { get; }

        public string EntryKey { get; }

        public string[] Segments { get; set; }
    }

    // Extracts the .vpk entries of one archive into the target directory,
    // preserving the entries' folder hierarchy. Entry paths are sanitized
    // first; an entry whose sanitized path would still escape the target
    // directory is skipped and reported as unsafe. When every .vpk entry
    // shares a single top-level folder, that folder level is unwrapped.
    private static ArchiveExtractionOutcome ExtractArchiveVpkFiles(string archiveFilePath, string targetDirectoryPath, IProgress<string>? progress, int archiveIndex, int archiveCount, string archiveFileName)
    {
        var outcome = new ArchiveExtractionOutcome();
        bool targetDirectoryExisted = Directory.Exists(targetDirectoryPath);
        string fullTargetDirectoryPath = Path.GetFullPath(targetDirectoryPath);
        string targetDirectoryPrefix = fullTargetDirectoryPath + Path.DirectorySeparatorChar;

        using var archive = ArchiveFactory.Open(archiveFilePath);
        var vpkEntries = new List<PendingArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory)
            {
                continue;
            }
            string? entryKey = entry.Key;
            if (entryKey is null
                || !string.Equals(Path.GetExtension(entryKey), ".vpk", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            outcome.HasVpkEntries = true;
            var segments = SanitizeArchiveEntryPath(entryKey);
            if (segments is null)
            {
                outcome.UnsafeEntryKeys.Add(entryKey);
                continue;
            }
            vpkEntries.Add(new PendingArchiveEntry(entry, entryKey, segments));
        }

        if (vpkEntries.Count > 0
            && vpkEntries.All(e => e.Segments.Length >= 2)
            && vpkEntries.All(e => string.Equals(e.Segments[0], vpkEntries[0].Segments[0], StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var pendingEntry in vpkEntries)
            {
                pendingEntry.Segments = pendingEntry.Segments.Skip(1).ToArray();
            }
        }

        void ReportProgress(int processedEntryCount)
        {
            if (progress is null || vpkEntries.Count == 0)
            {
                return;
            }
            progress.Report(archiveCount > 1
                ? Texts.DropImportExtractingProgressMulti.FormatNoThrow(archiveIndex + 1, archiveCount, archiveFileName, processedEntryCount, vpkEntries.Count)
                : Texts.DropImportExtractingProgress.FormatNoThrow(archiveFileName, processedEntryCount, vpkEntries.Count));
        }

        for (int entryIndex = 0; entryIndex < vpkEntries.Count; entryIndex++)
        {
            var pendingEntry = vpkEntries[entryIndex];
            ReportProgress(entryIndex);
            var entry = pendingEntry.Entry;
            var segments = pendingEntry.Segments;
            string relativePath = Path.Join(segments);
            string targetFilePath = Path.GetFullPath(Path.Join(fullTargetDirectoryPath, relativePath));
            if (!targetFilePath.StartsWith(targetDirectoryPrefix, StringComparison.OrdinalIgnoreCase))
            {
                outcome.UnsafeEntryKeys.Add(pendingEntry.EntryKey);
                continue;
            }
            if (File.Exists(targetFilePath))
            {
                outcome.SkippedFileNames.Add(relativePath);
                continue;
            }
            string? targetFileDirectoryPath = Path.GetDirectoryName(targetFilePath);
            if (targetFileDirectoryPath is not null)
            {
                Directory.CreateDirectory(targetFileDirectoryPath);
            }
            string tempFilePath = targetFilePath + ".extracting";
            try
            {
                using (var entryStream = entry.OpenEntryStream())
                using (var fileStream = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    entryStream.CopyTo(fileStream);
                }
                File.Move(tempFilePath, targetFilePath);
                outcome.ExtractedFileCount++;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during extracting the archive entry: {EntryKey}", entry.Key);
                try
                {
                    if (File.Exists(tempFilePath))
                    {
                        File.Delete(tempFilePath);
                    }
                }
                catch
                {
                    // Best effort only; a leftover ".extracting" file is
                    // never picked up by the import.
                }
                outcome.FailedEntryNames.Add(relativePath);
            }
        }
        ReportProgress(vpkEntries.Count);

        if (!targetDirectoryExisted && outcome.ExtractedFileCount == 0
            && Directory.Exists(targetDirectoryPath)
            && !Directory.EnumerateFiles(targetDirectoryPath, "*", SearchOption.AllDirectories).Any())
        {
            try
            {
                Directory.Delete(targetDirectoryPath, recursive: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to remove the empty directory left by archive extraction: {DirectoryPath}", targetDirectoryPath);
            }
        }
        return outcome;
    }

    // Splits an archive entry key into safe path segments: both directory
    // separators are honored, a leading drive or root prefix is dropped,
    // and empty, "." and ".." segments are removed. Returns null when
    // nothing usable remains.
    private static string[]? SanitizeArchiveEntryPath(string entryKey)
    {
        var segments = entryKey.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cleanSegments = new List<string>();
        foreach (var segment in segments)
        {
            if (segment == "." || segment == "..")
            {
                continue;
            }
            if (cleanSegments.Count == 0 && segment.EndsWith(':'))
            {
                // A drive prefix such as "C:".
                continue;
            }
            cleanSegments.Add(segment);
        }
        return cleanSegments.Count > 0 ? cleanSegments.ToArray() : null;
    }

    public Interaction<Unit, bool> ConfirmDeleteInteraction { get; } = new();

    public Interaction<Unit, bool> ConfirmPermanentDeleteInteraction { get; } = new();

    public Interaction<IEnumerable<(Task, string)>, Unit> ShowDeletionProgressInteraction { get; } = new();

    public Interaction<(Exception, string), Unit> ShowMoveExceptionInteraction { get; } = new();

    public Interaction<(Exception, string), OperationInterruptReply> ShowBatchMoveExceptionInteraction { get; } = new();

    public Interaction<(AddonRoot, AddonGroup?, string?), Unit> ShowNewWorkshopCollectionWindowInteraction { get; } = new();

    // Opens the collection window, optionally prefilled with a
    // collection ID detected at a single-item entry point (#4 B).
    public async Task OpenNewWorkshopCollectionAsync(string? collectionId = null)
    {
        this.ThrowIfInvalid();

        await ShowNewWorkshopCollectionWindowInteraction.Handle((_addonRoot, CurrentGroup, collectionId));
    }

    public Interaction<AddonRoot.ImportResult, Unit> ShowImportResultInteraction { get; } = new();

    public Interaction<Exception, Unit> ShowImportErrorInteraction { get; } = new();

    public Interaction<string, Unit> ShowDropImportSummaryInteraction { get; } = new();

    public Interaction<string, bool> ConfirmConvertToLocalBatchInteraction { get; } = new();

    public Interaction<string, Unit> ShowConvertToLocalSummaryInteraction { get; } = new();


    public event Action<AddonNode>? ScrollToNodeRequested = null;

    public ViewModelActivator Activator { get; } = new();

    public void SelectNode(AddonNode node)
    {
        this.ThrowIfInvalid();
        ArgumentNullException.ThrowIfNull(node);

        _selectedNodes.Clear();
        if (node.Root == AddonRoot)
        {
            _selectedNodes.Add(node);
        }
    }

    public void SelectNodes(IEnumerable<AddonNode> nodes)
    {
        this.ThrowIfInvalid();
        ArgumentNullException.ThrowIfNull(nodes);

        _selectedNodes.Reset(nodes.Where(node => node.Root == AddonRoot).Distinct());
    }

    public void GotoGroup(AddonGroup? group)
    {
        this.ThrowIfInvalid();
        if (group is not null)
        {
            if (!group.IsValid || group.Root != AddonRoot)
            {
                return;
            }
        }

        CurrentGroup = group;
    }

    public void GotoParent()
    {
        this.ThrowIfInvalid();

        if (CurrentGroup is { } currentGroup)
        {
            GotoGroup(currentGroup.Group);
        }
    }

    public void GotoNode(AddonNode node)
    {
        this.ThrowIfInvalid();
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsValid || node.Root != AddonRoot)
        {
            return;
        }

        CurrentGroup = node.Group;
        SelectNode(node);
    }

    public void JumpToNode(AddonNode node)
    {
        this.ThrowIfInvalid();
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsValid || node.Root != AddonRoot)
        {
            return;
        }

        // Clear search, tag filters and flatten synchronously so the list
        // refresh lands before selection, avoiding the 0.5s throttle race.
        var prevOptions = SearchOptions;
        var prevGroup = _currentGroup;

        SearchText = "";
        IsFilterEnabled = false;
        IsSearchFlatten = false;
        UpdateFilterTags();
        UpdateSearchOptions();

        if (prevGroup != node.Group)
        {
            CurrentGroup = node.Group;
        }
        else if (ReferenceEquals(prevOptions, SearchOptions) && _lastAppliedSearchText.Length > 0)
        {
            RefreshCurrentNodes();
        }

        SelectNode(node);
        ScrollToNodeRequested?.Invoke(node);
    }

    public void AddMovingNode(AddonNode node)
    {
        this.ThrowIfInvalid();
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsValid || node.Root != AddonRoot)
        {
            return;
        }

        if (_movingNodes.Contains(node))
        {
            return;
        }

        _movingNodes.Add(node);
    }

    public void ClearMovingNodes()
    {
        this.ThrowIfInvalid();

        _movingNodes.Clear();
    }

    public void Refresh()
    {
        this.ThrowIfInvalid();

        RefreshCurrentNodes();
    }

    public AddonGroup NewGroup()
    {
        this.ThrowIfInvalid();

        var group = AddonNode.Create<AddonGroup>(AddonRoot, CurrentGroup);
        group.Name = group.Parent.GetUniqueChildName(Texts.UnnamedGroup);
        Directory.CreateDirectory(group.FullFilePath);
        SelectNode(group);
        return group;
    }

    public RefAddonNode NewRefAddon()
    {
        this.ThrowIfInvalid();

        var addon = AddonNode.Create<RefAddonNode>(AddonRoot, CurrentGroup);
        addon.Name = addon.Parent.GetUniqueChildName(Texts.UnnamedReferenceAddon);
        SelectNode(addon);
        return addon;
    }

    public WorkshopVpkAddon NewWorkshopAddon()
    {
        this.ThrowIfInvalid();

        var addon = AddonNode.Create<WorkshopVpkAddon>(AddonRoot, CurrentGroup);
        addon.Name = addon.Parent.GetUniqueChildName(Texts.UnnamedWorkshopAddon);
        addon.RequestAutoSetName = true;
        SelectNode(addon);
        return addon;
    }

    public IReadOnlyList<AddonNode> CreateRefAddonsBasedOnSelected()
    {
        this.ThrowIfInvalid();

        var selected = SelectedNodes.ToArray();
        using var blockAutoCheck = AddonRoot.BlockAutoCheck();
        var addons = RefAddonNode.CreateBasedOn(selected, CurrentGroup);
        foreach (var addon in addons)
        {
            addon.CheckSelfAndDescendants();
        }
        SelectNodes(addons);
        return addons;
    }

    public void ToggleOrderDirection()
    {
        this.ThrowIfInvalid();

        IsAscendingOrder = !IsAscendingOrder;
    }

    public void ClearSearchText()
    {
        this.ThrowIfInvalid();

        bool needRefresh = _searchText.Length > 0 || _lastAppliedSearchText.Length > 0;
        SearchText = "";
        if (needRefresh)
        {
            RefreshCurrentNodes();
        }
    }

    public void ClearSearchAndFilter()
    {
        this.ThrowIfInvalid();

        bool hadFilter = _isFilterEnabled || _searchText.Length > 0;
        SearchText = "";
        IsFilterEnabled = false;
        UpdateFilterTags();
        UpdateSearchOptions();
        if (hadFilter)
        {
            RefreshCurrentNodes();
        }
    }

    private async Task ImportCurrentGroupAsync()
    {
        this.ThrowIfInvalid();

        using var blockAutoCheck = _addonRoot.BlockAutoCheck();
        AddonRoot.ImportResult result;
        try
        {
            result = await _addonRoot.ImportAsync(CurrentGroup);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during importing current group.");
            await ShowImportErrorInteraction.Handle(ex);
            return;
        }
        _addonRoot.Check();
        await ShowImportResultInteraction.Handle(result);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing)
            {
                IsValid = false;
                ((INotifyCollectionChanged)_currentNodes).CollectionChanged -= OnCurrentNodesCollectionChanged;
                _disposables.Dispose();
            }

            _disposed = true;
        }
    }

    private void RefreshCurrentNodes()
    {
        this.ThrowIfInvalid();

        var selectedNodes = SelectedNodes.ToArray();

        DisposeCurrentNodesSubscription();
        var disposables = new CompositeDisposable();
        _currentNodesSubscription = disposables;

        var rawNodes = Search(CurrentGroup?.Children ?? AddonRoot.Nodes, out var isSearching);
        _lastAppliedSearchText = _searchText;
        var nodesObservableChangeSet = rawNodes.ToObservableChangeSet();
        var sortMethod = SortMethod;
        if (sortMethod is not AddonNodeSortMethod.None)
        {
            nodesObservableChangeSet = nodesObservableChangeSet.Sort(new AddonNodeComparer(sortMethod, IsAscendingOrder));
        }
        nodesObservableChangeSet.Bind(out ReadOnlyObservableCollection<AddonNode> nodes)
            .Subscribe()
            .DisposeWith(disposables);
        CurrentNodes = nodes;

        // Restore only the part of the selection that is still visible, so
        // nodes hidden by un-flattening or clearing a filter do not linger
        // in SelectedNodes (and in batch operations). While a search is
        // running the result list is still empty, so the intersection is
        // deferred to search completion in Search().
        SelectNodes(isSearching ? selectedNodes : selectedNodes.Intersect(nodes));
    }

    private async void RefreshCurrentNodesDeferred()
    {
        this.ThrowIfInvalid();

        if (_isRefreshCurrentNodesDeferredRequested)
        {
            return;
        }

        _isRefreshCurrentNodesDeferredRequested = true;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (IsValid)
                {
                    RefreshCurrentNodes();
                }
            }, DispatcherPriority.Default);
        }
        finally
        {
            _isRefreshCurrentNodesDeferredRequested = false;
        }
    }

    private void DisposeCurrentNodesSubscription()
    {
        CurrentNodes = ReadOnlyObservableCollection<AddonNode>.Empty;
        if (_currentNodesSubscription is not null)
        {
            _currentNodesSubscription.Dispose();
            _currentNodesSubscription = null;
        }
    }

    private ReadOnlyObservableCollection<AddonNode> Search(ReadOnlyObservableCollection<AddonNode> nodes, out bool isSearching)
    {
        CancelSearch();

        if (SearchText.Length == 0 && !IsFilterEnabled && !SearchOptions.IsFlatten)
        {
            isSearching = false;
            return nodes;
        }
        isSearching = true;

        _searchCts = new();
        var cancellationToken = _searchCts.Token;
        var searchId = new object();
        _currentSearchId = searchId;
        IsSearching = true;

        var resultNodes = new ObservableCollection<AddonNode>();

        async void DoSearch()
        {
            Action<AddonNode> consumer = node => Dispatcher.UIThread.Invoke(() => resultNodes.Add(node), DispatcherPriority.Background);
            try
            {
                await AddonNodeSearchUtils.SearchAsync(nodes, SearchText, SearchOptions, consumer, cancellationToken);
            }
            catch (OperationCanceledException) 
            {
                return;
            }

            if (_currentSearchId == searchId)
            {
                _currentSearchId = null;
                IsSearching = false;
                // The consumer above backfills through Dispatcher.Invoke,
                // which blocks the search thread until each Add has run on
                // the UI thread, so resultNodes is complete here. Only now
                // intersect the restored selection with the results: doing
                // it at refresh time would clear it against an empty list.
                // Intersect the current selection (not the pre-refresh
                // snapshot) so selections made while searching survive.
                if (IsValid)
                {
                    SelectNodes(SelectedNodes.ToArray().Intersect(resultNodes));
                }
            }
        }

        DoSearch();

        return new ReadOnlyObservableCollection<AddonNode>(resultNodes);
    }

    private void CancelSearch()
    {
        if (_searchCts is not null)
        {
            _searchCts.Cancel();
            _searchCts.Dispose();
            _searchCts = null;
        }
        _currentSearchId = null;
        IsSearching = false;
    }

    private void UpdateSearchOptions()
    {
        var next = new AddonNodeSearchOptions()
        {
            IgnoreCase = SearchIgnoreCase,
            IsFlatten = IsSearchFlatten,
            IsRegex = IsSearchRegex,
            Tags = FilterTags,
            TagFilterMode = TagFilterMode
        };
        if (_searchOptions.IgnoreCase == next.IgnoreCase
            && _searchOptions.IsFlatten == next.IsFlatten
            && _searchOptions.IsRegex == next.IsRegex
            && _searchOptions.TagFilterMode == next.TagFilterMode
            && AreTagSetsEqual(_searchOptions.Tags, next.Tags))
        {
            return;
        }
        SearchOptions = next;
    }

    private static bool AreTagSetsEqual(ISet<string>? left, ISet<string>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }
        if (left is null || right is null)
        {
            return false;
        }
        return left.SetEquals(right);
    }

    private void UpdateExistingTags()
    {
        string[] tags = [.. _addonRoot.CustomTags, .. AddonTags.BuiltInTags];
        ExistingTags = tags;
    }

    private void UpdateFilterTags()
    {
        if (IsFilterEnabled)
        {
            FilterTags = new HashSet<string>(SelectedTags);
        }
        else
        {
            FilterTags = null;
        }
    }

    private async Task DeleteSelectionAsync(bool permanent)
    {
        this.ThrowIfInvalid();

        bool confirm = await (permanent ? ConfirmPermanentDeleteInteraction : ConfirmDeleteInteraction).Handle(Unit.Default);
        if (!confirm)
        {
            return;
        }
        var selectedNodes = SelectedNodes.ToArray();
        int count = selectedNodes.Length;
        if (count == 0)
        {
            return;
        }
        var operations = new (Task, string)[count];
        for (int i = 0; i < count; i++)
        {
            var node = selectedNodes[i];
            var nodePath = node.NodePath;
            operations[i] = (permanent ? node.DestroyPermanentlyAsync() : node.DestroyWithFileAsync(), nodePath);
        }
        await ShowDeletionProgressInteraction.Handle(operations);
    }

    private void SetSelectionEnabled(bool enabled)
    {
        this.ThrowIfInvalid();

        var selectedNodes = SelectedNodes.ToArray();
        foreach (var node in selectedNodes)
        {
            node.IsEnabled = enabled;
        }
    }

    private void SetSelectionEnabledRecursively(bool enabled)
    {
        this.ThrowIfInvalid();

        var selectedNodes = SelectedNodes.ToArray();
        foreach (var node in selectedNodes)
        {
            foreach (var node1 in node.GetSelfAndDescendantsByDfsPreorder())
            {
                node1.IsEnabled = enabled;
            }
        }
    }

    private void SetSelectionAutoUpdateStrategyRecursively(bool? strategy)
    {
        this.ThrowIfInvalid();

        var selectedNodes = SelectedNodes.ToArray();
        foreach (var addon in selectedNodes.SelectMany(addon => addon.GetSelfAndDescendants()))
        {
            if (addon is WorkshopVpkAddon workshopVpkAddon)
            {
                workshopVpkAddon.IsAutoUpdate = strategy;
            }
        }
    }

    private void OpenSelectionWorkshopPage()
    {
        this.ThrowIfInvalid();

        foreach (var addon in SelectedNodes.SelectMany(addon => addon.GetSelfAndDescendants()).OfType<WorkshopVpkAddon>())
        {
            if (addon.PublishedFileId is { } id)
            {
                Utils.OpenWorkshopPage(id);
            }
        }
    }

    private async Task ConvertSelectionToLocalAddonsAsync()
    {
        this.ThrowIfInvalid();

        var addons = SelectedNodes.SelectMany(addon => addon.GetSelfAndDescendants()).OfType<WorkshopVpkAddon>().Distinct().ToArray();
        if (addons.Length == 0)
        {
            return;
        }

        bool confirm = await ConfirmConvertToLocalBatchInteraction.Handle(Texts.ConvertToLocalBatchConfirmMessage.FormatNoThrow(addons.Length));
        if (!confirm)
        {
            return;
        }

        int succeeded = 0;
        var failedNames = new List<string>();
        foreach (var addon in addons)
        {
            if (!addon.IsValid)
            {
                continue;
            }

            string name = addon.Name;
            WorkshopVpkAddon.ConvertToLocalResult result;
            try
            {
                result = await addon.ConvertToLocalAsync();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during converting the workshop addon to a local addon: {AddonName}", name);
                failedNames.Add(name);
                continue;
            }

            if (result.IsSucceeded)
            {
                succeeded++;
                result.Addon?.Check();
            }
            else
            {
                failedNames.Add(name);
            }
        }

        string summary = failedNames.Count == 0
            ? Texts.ConvertToLocalBatchSuccessMessage.FormatNoThrow(succeeded)
            : Texts.ConvertToLocalBatchResultMessage.FormatNoThrow(succeeded, failedNames.Count, string.Join(", ", failedNames));
        await ShowConvertToLocalSummaryInteraction.Handle(summary);
    }
}

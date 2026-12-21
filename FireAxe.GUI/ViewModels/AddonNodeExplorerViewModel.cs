using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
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
    private bool _autoFlattenedByQuickFilter;
    private bool _updatingAutoFlatten;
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
        Imports = new AddonImportQueue(addonRoot);
        addonRoot.BatchMutationStarted += PauseNodeUpdates;
        addonRoot.BatchMutationEnded += ResumeNodeUpdates;
        Disposable.Create(() =>
        {
            addonRoot.BatchMutationStarted -= PauseNodeUpdates;
            addonRoot.BatchMutationEnded -= ResumeNodeUpdates;
        }).DisposeWith(_disposables);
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
        Batch = new AddonBatchSelectionViewModel(this).DisposeWith(_disposables);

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
        var hasGroups = DynamicData.Binding.ObservableCollectionEx.ObserveCollectionChanges(_selectedNodes)
            .Select(_ => SelectedNodes.Any(node => node is AddonGroup));
        var hasSelection = this.WhenAnyValue(x => x.HasSelection);
        EnableGroupsRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionEnabledRecursively(true, true), hasGroups);
        DisableGroupsRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionEnabledRecursively(false, true), hasGroups);
        EnableRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionEnabledRecursively(true, false), hasSelection);
        DisableRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionEnabledRecursively(false, false), hasSelection);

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
        NewWorkshopAddonCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            await ShowNewWorkshopAddonWindowInteraction.Handle(Unit.Default);
        });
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
        var canConvert = DynamicData.Binding.ObservableCollectionEx.ObserveCollectionChanges(_selectedNodes)
            .Select(_ => SelectedNodes.SelectMany(node => node.GetSelfAndDescendants()).OfType<WorkshopVpkAddon>()
                .Any(node => node.IsValid && !node.IsPendingDeletion && node.DownloadItem is null
                    && node.DownloadCheckTask is not { IsCompleted: false }));
        var hasSelectedUpdateableAddon = hasSelectedWorkshopVpkAddon;
        SetAutoUpdateStrategyToDefaultRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionAutoUpdateStrategyRecursively(null), hasSelectedUpdateableAddon);
        SetAutoUpdateStrategyToEnabledRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionAutoUpdateStrategyRecursively(true), hasSelectedUpdateableAddon);
        SetAutoUpdateStrategyToDisabledRecursivelyCommand = ReactiveCommand.Create(() => SetSelectionAutoUpdateStrategyRecursively(false), hasSelectedUpdateableAddon);
        OpenWorkshopPageCommand = ReactiveCommand.Create(OpenSelectionWorkshopPage, hasSelectedWorkshopVpkAddon);
        ConvertSelectionToLocalAddonsCommand = ReactiveCommand.CreateFromTask(ConvertSelectionToLocalAddonsAsync, canConvert);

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
            void OnDeletionsChanged()
            {
                if (!IsValid || !AddonRoot.IsValid) return;
                if (CurrentGroup is { IsPendingDeletion: true }) CurrentGroup = null;
                else RefreshCurrentNodes();
            }
            AddonRoot.Deletions.Changed += OnDeletionsChanged;
            Disposable.Create(() => AddonRoot.Deletions.Changed -= OnDeletionsChanged).DisposeWith(disposables);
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
        || _searchOptions.HasFilters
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
        this.RaisePropertyChanged(nameof(HasActiveFilters));
        this.RaisePropertyChanged(nameof(ResultCount));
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

    public AddonBatchSelectionViewModel Batch { get; }

    private int _total;
    public bool HasActiveFilters => HasActiveOrAppliedSearchOrFilter;
    public string ResultCount => HasActiveFilters
        ? string.Format(Texts.QuickFilterMatches, CurrentNodes.Count, _total)
        : string.Format(Texts.QuickFilterTotal, CurrentNodes.Count);

    public int EnableIndex
    {
        get => (int)EnableFilter;
        set { if (value >= 0) EnableFilter = (AddonEnableFilter)value; }
    }

    public AddonEnableFilter EnableFilter
    {
        get;
        set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(EnableIndex));
            this.RaisePropertyChanged(nameof(EnabledOnly));
            ApplyQuickFilters();
        }
    }

    public int KindIndex
    {
        get => (int)KindFilter;
        set { if (value >= 0) KindFilter = (AddonNodeKindFilter)value; }
    }

    public AddonNodeKindFilter KindFilter
    {
        get;
        set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(KindIndex));
            this.RaisePropertyChanged(nameof(WorkshopOnly));
            this.RaisePropertyChanged(nameof(LocalOnly));
            ApplyQuickFilters();
        }
    }

    public AddonStatusFilter StatusFilter
    {
        get;
        set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ProblemsOnly));
            this.RaisePropertyChanged(nameof(UpdatesOnly));
            this.RaisePropertyChanged(nameof(ConflictsOnly));
            ApplyQuickFilters();
        }
    }

    public bool EnabledOnly
    {
        get => EnableFilter == AddonEnableFilter.Enabled;
        set => EnableFilter = value ? AddonEnableFilter.Enabled : AddonEnableFilter.All;
    }

    public bool WorkshopOnly
    {
        get => KindFilter == AddonNodeKindFilter.Workshop;
        set => KindFilter = value ? AddonNodeKindFilter.Workshop : AddonNodeKindFilter.All;
    }

    public bool LocalOnly
    {
        get => KindFilter == AddonNodeKindFilter.Local;
        set => KindFilter = value ? AddonNodeKindFilter.Local : AddonNodeKindFilter.All;
    }

    public bool ProblemsOnly
    {
        get => StatusFilter.HasFlag(AddonStatusFilter.HasProblems);
        set => StatusFilter = value ? StatusFilter | AddonStatusFilter.HasProblems : StatusFilter & ~AddonStatusFilter.HasProblems;
    }

    public bool UpdatesOnly
    {
        get => StatusFilter.HasFlag(AddonStatusFilter.HasUpdateAvailable);
        set => StatusFilter = value ? StatusFilter | AddonStatusFilter.HasUpdateAvailable : StatusFilter & ~AddonStatusFilter.HasUpdateAvailable;
    }

    public bool ConflictsOnly
    {
        get => StatusFilter.HasFlag(AddonStatusFilter.HasVpkConflict);
        set => StatusFilter = value ? StatusFilter | AddonStatusFilter.HasVpkConflict : StatusFilter & ~AddonStatusFilter.HasVpkConflict;
    }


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

    private bool _isQuickFilterBarVisible = true;

    public bool IsQuickFilterBarVisible
    {
        get => _isQuickFilterBarVisible;
        set => this.RaiseAndSetIfChanged(ref _isQuickFilterBarVisible, value);
    }

    public bool IsSearchFlatten
    {
        get => _isSearchFlatten;
        set
        {
            if (_isSearchFlatten == value) return;
            if (!_updatingAutoFlatten) _autoFlattenedByQuickFilter = false;
            this.RaiseAndSetIfChanged(ref _isSearchFlatten, value);
        }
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

    public ReactiveCommand<RxVoid, RecursiveEnableChange> EnableGroupsRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RecursiveEnableChange> DisableGroupsRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RecursiveEnableChange> EnableRecursivelyCommand { get; }

    public ReactiveCommand<RxVoid, RecursiveEnableChange> DisableRecursivelyCommand { get; }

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


    internal AddonImportQueue Imports { get; }

    public async Task ImportDroppedFilesAsync(IReadOnlyList<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        if (!IsValid || Imports.IsBlocked) return;

        IProgress<string> progress = new Progress<string>(text => DropImportStatusText = text);
        DropImportResult? drop;
        try
        {
            drop = await Imports.DropAsync(CurrentGroup, filePaths, (index, count, name, done, total) =>
                progress.Report(count > 1
                    ? Texts.DropImportExtractingProgressMulti.FormatNoThrow(index, count, name, done, total)
                    : Texts.DropImportExtractingProgress.FormatNoThrow(name, done, total)));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during the import of dropped files.");
            if (IsValid) await ShowImportErrorInteraction.Handle(ex);
            return;
        }
        finally
        {
            DropImportStatusText = null;
        }

        if (!IsValid || drop == null) return;
        if (drop.Import is { } result)
        {
            _addonRoot.Check();
            await ShowImportResultInteraction.Handle(result);
        }

        if (drop.IgnoredFileCount > 0 && drop.IgnoredFileCount == filePaths.Count)
        {
            await ShowDropImportSummaryInteraction.Handle(Texts.DropImportNoVpkFilesMessage.FormatNoThrow(drop.IgnoredFileCount));
            return;
        }

        if (drop.SkippedFileNames.Count > 0 || drop.FailedArchiveNames.Count > 0 || drop.NoVpkArchiveNames.Count > 0
            || drop.UnsafeEntryKeys.Count > 0 || drop.FailedFileNames.Count > 0 || drop.IgnoredFileCount > 0)
        {
            var messages = new List<string>();
            if (drop.SkippedFileNames.Count > 0)
            {
                messages.Add(Texts.DropImportSkippedExistingFilesMessage.FormatNoThrow(drop.SkippedFileNames.Count, string.Join(", ", drop.SkippedFileNames)));
            }
            if (drop.FailedArchiveNames.Count > 0)
            {
                messages.Add(Texts.DropImportArchiveFailedMessage.FormatNoThrow(string.Join(", ", drop.FailedArchiveNames)));
            }
            if (drop.NoVpkArchiveNames.Count > 0)
            {
                messages.Add(Texts.DropImportArchiveNoVpkMessage.FormatNoThrow(string.Join(", ", drop.NoVpkArchiveNames)));
            }
            if (drop.UnsafeEntryKeys.Count > 0)
            {
                messages.Add(Texts.DropImportUnsafeEntryMessage.FormatNoThrow(string.Join(", ", drop.UnsafeEntryKeys)));
            }
            if (drop.FailedFileNames.Count > 0)
            {
                messages.Add(Texts.DropImportEntryExtractFailedMessage.FormatNoThrow(string.Join(", ", drop.FailedFileNames)));
            }
            if (drop.IgnoredFileCount > 0)
            {
                messages.Add(Texts.DropImportIgnoredFilesMessage.FormatNoThrow(drop.IgnoredFileCount));
            }
            await ShowDropImportSummaryInteraction.Handle(string.Join("\n", messages));
        }
    }

    public sealed record DeletionPrompt(int SelectedCount, int DescendantCount, string FirstName, bool Permanent);

    public Interaction<DeletionPrompt, bool> ConfirmDeleteInteraction { get; } = new();

    public Interaction<(AddonNode[] Nodes, DeletionMode Mode), Unit> ShowDeletionInteraction { get; } = new();

    public Interaction<(Exception, string), Unit> ShowMoveExceptionInteraction { get; } = new();

    public Interaction<(Exception, string), OperationInterruptReply> ShowBatchMoveExceptionInteraction { get; } = new();

    public Interaction<Unit, Unit> ShowNewWorkshopAddonWindowInteraction { get; } = new();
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
        if (node.Root == AddonRoot && !node.IsPendingDeletion)
        {
            _selectedNodes.Add(node);
        }
    }

    public void SelectNodes(IEnumerable<AddonNode> nodes)
    {
        this.ThrowIfInvalid();
        ArgumentNullException.ThrowIfNull(nodes);

        _selectedNodes.Reset(nodes.Where(node => node.Root == AddonRoot && !node.IsPendingDeletion).Distinct());
    }

    public void GotoGroup(AddonGroup? group)
    {
        this.ThrowIfInvalid();
        if (group is not null)
        {
            if (!group.IsValid || group.Root != AddonRoot || group.IsPendingDeletion)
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
        if (!node.IsValid || node.Root != AddonRoot || node.IsPendingDeletion)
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
        if (!node.IsValid || node.Root != AddonRoot || node.IsPendingDeletion)
        {
            return;
        }

        // Clear search, tag filters and flatten synchronously so the list
        // refresh lands before selection, avoiding the 0.5s throttle race.
        var prevOptions = SearchOptions;
        var prevGroup = _currentGroup;

        IsSearchFlatten = false;
        ResetFilters();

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
        if (!node.IsValid || node.Root != AddonRoot || node.IsPendingDeletion)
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

        var previous = SearchOptions;
        ResetFilters();
        if (ReferenceEquals(previous, SearchOptions) && _lastAppliedSearchText.Length > 0)
            RefreshCurrentNodes();
    }

    private bool _resettingFilters;

    private bool HasQuickFilter => EnabledOnly || WorkshopOnly || LocalOnly || StatusFilter != AddonStatusFilter.None;

    private void ApplyQuickFilters()
    {
        if (_resettingFilters) return;
        SyncQuickFilterFlatten();
        UpdateSearchOptions();
    }

    private void SyncQuickFilterFlatten()
    {
        var active = HasQuickFilter;
        if (_updatingAutoFlatten || (active ? IsSearchFlatten : !_autoFlattenedByQuickFilter)) return;

        _updatingAutoFlatten = true;
        try
        {
            _autoFlattenedByQuickFilter = active;
            IsSearchFlatten = active;
        }
        finally
        {
            _updatingAutoFlatten = false;
        }
    }

    private void ResetFilters()
    {
        _resettingFilters = true;
        try
        {
            SearchText = "";
            IsFilterEnabled = false;
            EnableFilter = AddonEnableFilter.All;
            KindFilter = AddonNodeKindFilter.All;
            StatusFilter = AddonStatusFilter.None;
            UpdateFilterTags();
        }
        finally
        {
            _resettingFilters = false;
        }
        ApplyQuickFilters();
    }

    private async Task ImportCurrentGroupAsync()
    {
        this.ThrowIfInvalid();

        AddonRoot.ImportResult? result;
        try
        {
            result = await Imports.ScanAsync(CurrentGroup);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during importing current group.");
            await ShowImportErrorInteraction.Handle(ex);
            return;
        }
        if (result == null || !IsValid) return;
        RefreshCurrentNodes();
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
                CancelSearch();
                ((INotifyCollectionChanged)_currentNodes).CollectionChanged -= OnCurrentNodesCollectionChanged;
                _disposables.Dispose();
            }

            _disposed = true;
        }
    }

    private int _refreshGeneration;

    private void PauseNodeUpdates()
    {
        ++_refreshGeneration;
        CancelSearch();
        // Leave the current tiles on screen without consuming each remove/add pair.
        _currentNodesSubscription?.Dispose();
        _currentNodesSubscription = null;
    }

    private void ResumeNodeUpdates()
    {
        if (IsValid && AddonRoot.IsValid) RefreshCurrentNodes();
    }

    private void RefreshCurrentNodes()
    {
        if (AddonRoot.IsInBatchMutation) return;
        this.ThrowIfInvalid();

        var selectedNodes = SelectedNodes.ToArray();

        _currentNodesSubscription?.Dispose();
        var disposables = new CompositeDisposable();
        _currentNodesSubscription = disposables;

        var scope = CurrentGroup?.Children ?? AddonRoot.Nodes;
        _total = SearchOptions.IsFlatten
            ? scope.SelectMany(node => node.GetSelfAndDescendants()).Count(node => node is not AddonGroup && !node.IsPendingDeletion)
            : HasActiveFilters ? scope.Count(node => !node.IsPendingDeletion) : scope.Count;
        var rawNodes = Search(scope, out var isSearching);
        _lastAppliedSearchText = _searchText;
        var nodesObservableChangeSet = rawNodes.ToObservableChangeSet().Filter(node => !node.IsPendingDeletion);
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
        if (!IsValid || AddonRoot.IsInBatchMutation || _isRefreshCurrentNodesDeferredRequested)
        {
            return;
        }

        int generation = _refreshGeneration;
        _isRefreshCurrentNodesDeferredRequested = true;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (IsValid && generation == _refreshGeneration)
                {
                    RefreshCurrentNodes();
                }
            }, DispatcherPriority.Default);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not refresh explorer nodes.");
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

        if (SearchText.Length == 0 && !IsFilterEnabled && !SearchOptions.HasFilters && !SearchOptions.IsFlatten)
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
            const int batchSize = 64;
            var batch = new List<AddonNode>(batchSize);
            var pending = new List<Task>();
            var elapsed = Stopwatch.StartNew();
            bool IsCurrent() => !cancellationToken.IsCancellationRequested && _currentSearchId == searchId && IsValid;

            // SearchAsync has a single producer. Hand off the whole buffer so it
            // can keep searching while the dispatcher processes earlier batches.
            void Flush()
            {
                if (batch.Count == 0 || cancellationToken.IsCancellationRequested) return;
                var ready = batch;
                batch = new(batchSize);
                elapsed.Restart();
                pending.Add(Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var node in ready)
                    {
                        if (!IsCurrent()) return;
                        resultNodes.Add(node);
                    }
                }, DispatcherPriority.Background).GetTask());
            }

            void Collect(AddonNode node)
            {
                batch.Add(node);
                if (batch.Count >= batchSize || elapsed.ElapsedMilliseconds >= 16) Flush();
            }

            try
            {
                try
                {
                    await AddonNodeSearchUtils.SearchAsync(nodes, SearchText, SearchOptions, Collect, cancellationToken);
                    Flush();
                }
                finally
                {
                    // Observe every dispatch, including errors from collection subscribers.
                    await Task.WhenAll(pending);
                }
                if (IsCurrent())
                    SelectNodes(SelectedNodes.ToArray().Intersect(resultNodes));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not search explorer nodes.");
            }
            finally
            {
                if (_currentSearchId == searchId)
                {
                    _searchCts?.Dispose();
                    _searchCts = null;
                    _currentSearchId = null;
                    IsSearching = false;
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
        if (_resettingFilters) return;
        var next = new AddonNodeSearchOptions()
        {
            EnableFilter = EnableFilter,
            KindFilter = KindFilter,
            StatusFilter = StatusFilter,
            IgnoreCase = SearchIgnoreCase,
            IsFlatten = IsSearchFlatten,
            IsRegex = IsSearchRegex,
            Tags = FilterTags,
            TagFilterMode = TagFilterMode
        };
        if (_searchOptions.EnableFilter == next.EnableFilter
            && _searchOptions.KindFilter == next.KindFilter
            && _searchOptions.StatusFilter == next.StatusFilter
            && _searchOptions.IgnoreCase == next.IgnoreCase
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

        var selectedNodes = SelectedNodes.ToArray();
        if (selectedNodes.Length == 0) return;
        int descendants = selectedNodes.OfType<AddonGroup>().SelectMany(group => group.GetDescendants())
            .Except(selectedNodes).Count();
        var prompt = new DeletionPrompt(selectedNodes.Length, descendants, selectedNodes[0].Name, permanent);
        bool confirm = await ConfirmDeleteInteraction.Handle(prompt);
        if (!confirm)
        {
            return;
        }
        if (IsValid)
            await ShowDeletionInteraction.Handle((selectedNodes, permanent ? DeletionMode.Permanent : DeletionMode.Recycle));
    }

    private void SetSelectionEnabled(bool enabled)
    {
        this.ThrowIfInvalid();

        var selectedNodes = SelectedNodes.ToArray();
        foreach (var node in selectedNodes)
        {
            node.IsEnabled = enabled;
        }
        RefreshStateFilters();
    }

    private RecursiveEnableChange SetSelectionEnabledRecursively(bool enabled, bool groupsOnly)
    {
        this.ThrowIfInvalid();
        var change = RecursiveEnableChange.Apply(AddonRoot, SelectedNodes, enabled, groupsOnly);
        if (change.ChangedCount > 0) RefreshStateFilters();
        return change;
    }

    internal void RefreshStateFilters()
    {
        if (IsValid && (EnableFilter != AddonEnableFilter.All || StatusFilter != AddonStatusFilter.None))
            RefreshCurrentNodesDeferred();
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

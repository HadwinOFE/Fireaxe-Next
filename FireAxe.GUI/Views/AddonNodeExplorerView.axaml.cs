using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FireAxe.Resources;
using FireAxe.ViewModels;
using ReactiveUI;
using ReactiveUI.Avalonia;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;

namespace FireAxe.Views;

public partial class AddonNodeExplorerView : ReactiveUserControl<AddonNodeExplorerViewModel>
{
    public static readonly StyledProperty<bool> IsSingleSelectionEnabledProperty =
        AvaloniaProperty.Register<AddonNodeExplorerView, bool>(nameof(IsSingleSelectionEnabled), defaultValue: false);

    public static readonly StyledProperty<bool> IsFileDropImportEnabledProperty =
        AvaloniaProperty.Register<AddonNodeExplorerView, bool>(nameof(IsFileDropImportEnabled), defaultValue: false);

    public static readonly DirectProperty<AddonNodeExplorerView, SelectionMode> ExpectedSelectionModeProperty =
        AvaloniaProperty.RegisterDirect<AddonNodeExplorerView, SelectionMode>(nameof(ExpectedSelectionMode), t => t.ExpectedSelectionMode);

    public static readonly StyledProperty<bool> IsAddonNodeViewEnabledProperty =
        AvaloniaProperty.Register<AddonNodeExplorerView, bool>(nameof(IsAddonNodeViewEnabled), defaultValue: true);

    private const int AddonNodeViewColumnIndex = 2;

    private SelectionMode _expectedSelectionMode = SelectionMode.Multiple;

    // Rubber-band box selection state. A press on blank ListBox area starts
    // a pending drag; it becomes active once the pointer moves past the
    // threshold. Points are kept in container (overlay) coordinates, with
    // the start also converted to items-panel ("content") coordinates so
    // auto-scroll can grow the rectangle over unrealized items.
    private readonly DispatcherTimer _boxAutoScrollTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(30)
    };
    private ListBox? _boxListBox;
    private IPointer? _boxPointer;
    private ScrollViewer? _boxScrollViewer;
    private bool _boxActive;
    private bool _boxUnion;
    private Point _boxStartContainerPoint;
    private Point _boxCurrentContainerPoint;
    private Point _boxStartContentPoint;
    private Vector _boxStartScrollOffset;
    private HashSet<int> _boxSnapshot = new();
    private readonly Dictionary<int, Rect> _boxContainerBounds = new();

    // Last applied neighbor-aware corner-radius state per ListBox
    // (selection + columns + realized container mapping), so the frequent
    // LayoutUpdated passes that change none of those skip recomputing.
    private readonly Dictionary<ListBox, SelectionCornerState> _selectionCornerStates = new();

    private sealed record SelectionCornerState(
        int Columns,
        int ItemCount,
        HashSet<int> SelectedIndexes,
        List<(Control Container, int Index)> Realized);

    // Concave-corner fillet patches (tile view only): rebuilt in the same
    // pass as the corner radii, but guarded separately, because clearing
    // them for the grid view must not let the corner guard skip the
    // rebuild when the tile view returns with an unchanged selection.
    // Patches are positioned in content coordinates; the content canvas
    // transform carries the scroll offset (plus the ListBox template
    // inset, captured as the content origin at zero scroll), so scrolling
    // only moves one transform and never rebuilds geometry.
    private sealed record ConcavePatchState(
        bool Show,
        int Columns,
        int ItemCount,
        double CellWidth,
        double CellHeight,
        HashSet<int> SelectedIndexes);

    private ConcavePatchState? _concavePatchState;
    private readonly TranslateTransform _concavePatchTransform = new();
    private ScrollViewer? _tileScrollViewer;
    private Point? _concavePatchContentOrigin;
    private int _fileDragGeneration;
    private bool _isFileDropOverlayVisible;
    private bool _dragOver;

    internal Canvas ResultHost => resultHost;

    internal int ResultSlots()
    {
        if (!tileListBox.IsEffectivelyVisible || _boxActive || _dragOver)
            return 0;

        var size = resultHost.Bounds.Size;
        double left = size.Width - ResultNoticeQueue.Width - 2 * ResultNoticeQueue.Inset;
        double bottom = 0;
        void Reserve(Control control)
        {
            if (!control.IsVisible) return;
            var origin = control.TranslatePoint(default, resultHost);
            if (origin is not { } p || control.Bounds.Height <= 0)
                bottom = size.Height;
            else if (p.X + control.Bounds.Width > left)
                bottom = Math.Max(bottom, p.Y + control.Bounds.Height);
        }

        // Empty-group and search prompts are real content too.
        foreach (var child in currentNodesContainerControl.Children)
            if (child is not (ListBox or Canvas)) Reserve(child);

        if (tileListBox.ItemCount > 0)
        {
            if (tileListBox.ItemsPanelRoot is VirtualizingTilePanel panel)
            {
                // Use the same geometry as box selection, including unrealized rows.
                if (panel.TranslatePoint(default, resultHost) is not { } origin) return 0;
                bottom = Math.Max(bottom, ResultNoticeQueue.TileBottom(tileListBox.ItemCount,
                    panel.Columns, panel.CellWidth, panel.CellHeight, origin.X, origin.Y, left));
            }
            else if (tileListBox.ItemsPanelRoot is WrapPanel wrap && wrap.Children.Count == tileListBox.ItemCount)
            {
                // With more rows below the viewport, conservatively use the status bar.
                for (int i = wrap.Children.Count - 1; i >= 0; --i)
                {
                    var child = wrap.Children[i];
                    if (child.TranslatePoint(default, resultHost) is not { } origin) return 0;
                    if (origin.Y >= size.Height) return 0;
                    if (origin.Y + child.Bounds.Height <= bottom) break;
                    Reserve(child);
                }
            }
            else return 0;
        }
        return ResultNoticeQueue.Slots(size.Width, size.Height - bottom);
    }

    internal ResultNoticeHost? Notices { get; set; }

    static AddonNodeExplorerView()
    {
        DoubleTappedEvent.AddClassHandler<AddonNodeExplorerView>((x, e) => x.AddonNodeExplorerView_DoubleTapped(e));
    }

    public AddonNodeExplorerView()
    {
        InitializeComponent();

        Focusable = true;

        nodesContainerBorder.AddHandler(DragDrop.DragEnterEvent, OnFileDragOver);
        nodesContainerBorder.AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        nodesContainerBorder.AddHandler(DragDrop.DragLeaveEvent, OnFileDragLeave);
        nodesContainerBorder.AddHandler(DragDrop.DropEvent, OnFileDrop);

        // Box selection: tunnel so the pre-drag selection snapshot is taken
        // before the ListBox's own press handling, and so an active drag can
        // suppress the ListBox's pointer handling. Presses landing on an
        // item are left completely alone (click / Ctrl / Shift / double-click
        // / enable button keep their existing behavior).
        foreach (var listBox in new[] { tileListBox, gridListBox })
        {
            listBox.AddHandler(PointerPressedEvent, OnBoxPointerPressed, RoutingStrategies.Tunnel);
            listBox.AddHandler(PointerMovedEvent, OnBoxPointerMoved, RoutingStrategies.Tunnel);
            listBox.AddHandler(PointerReleasedEvent, OnBoxPointerReleased, RoutingStrategies.Tunnel);
            listBox.AddHandler(PointerCaptureLostEvent, OnBoxPointerCaptureLost, RoutingStrategies.Bubble);

            // Neighbor-aware selected corners: SelectionChanged covers
            // selection edits (including box-selection drags); LayoutUpdated
            // covers container realization/recycling while scrolling,
            // resize column changes and tile/grid panel switches. Changing
            // CornerRadius does not trigger layout, so this cannot loop.
            listBox.SelectionChanged += OnSelectionCornerRadiusChanged;
            listBox.LayoutUpdated += OnSelectionCornerRadiusLayoutUpdated;
        }
        AddHandler(KeyDownEvent, OnBoxKeyDown, RoutingStrategies.Tunnel);
        _boxAutoScrollTimer.Tick += OnBoxAutoScrollTick;
        selectionConcavePatchContentCanvas.RenderTransform = _concavePatchTransform;

        this.WhenAnyValue(x => x.IsSingleSelectionEnabled)
            .Select(singleSelection => singleSelection ? SelectionMode.Single : SelectionMode.Multiple)
            .Subscribe(selectionMode => ExpectedSelectionMode = selectionMode);

        this.WhenAnyValue(x => x.IsAddonNodeViewEnabled)
            .Subscribe(_ => ArrangeDetails());
        SizeChanged += (_, _) =>
        {
            ArrangeDetails();
            ArrangeToolbar(listToolbar.Bounds.Width);
        };
        detailsToggle.Click += (_, _) =>
        {
            ViewModel?.ToggleDetails();
            ArrangeDetails();
        };
        listToolbar.SizeChanged += (_, e) => ArrangeToolbar(e.NewSize.Width);
        nodesContainerBorder.SizeChanged += (_, e) =>
            movingScroll.MaxHeight = Math.Clamp(e.NewSize.Height / 3, 36, 150);

        this.RegisterViewModelConnection(ConnectViewModel); 

        searchOptionsButton.Click += (sender, e) =>
        {
            searchOptionsControl.IsVisible = !searchOptionsControl.IsVisible;
        };
    }

    private void ArrangeDetails()
    {
        ViewModel?.ResizeExplorer(Bounds.Width);
        var placement = IsAddonNodeViewEnabled
            ? (ViewModel?.Layout ?? new ExplorerLayout(false, true).Resize(Bounds.Width)).Placement
            : DetailsPlacement.Hidden;
        var side = placement == DetailsPlacement.Side;
        var below = placement == DetailsPlacement.Below;
        detailsToggle.IsVisible = IsAddonNodeViewEnabled;
        detailsToggle.IsChecked = placement != DetailsPlacement.Hidden;
        detailsPane.IsVisible = placement != DetailsPlacement.Hidden;
        detailsSplitter.IsVisible = side;

        // Clamp the actual column without discarding the user's dragged Width.
        var column = rootGrid.ColumnDefinitions[AddonNodeViewColumnIndex];
        rootGrid.ColumnDefinitions[0].MinWidth = side ? ExplorerLayout.ListMinimum : 0;
        column.MinWidth = side ? ExplorerLayout.DetailsMinimum : 0;
        column.MaxWidth = side ? Bounds.Width - ExplorerLayout.ListMinimum - ExplorerLayout.SplitterWidth : 0;
        rootGrid.RowDefinitions[3].Height = below ? new GridLength(0.85, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(detailsPane, below ? 3 : 0);
        Grid.SetColumn(detailsPane, below ? 0 : 2);
        Grid.SetRowSpan(detailsPane, below ? 1 : 3);
        detailsPane.Margin = below ? new Thickness(0, 6, 0, 0) : default;
    }

    private void ArrangeToolbar(double width)
    {
        bool compact = ExplorerLayout.UseMore(Bounds.Width, width);
        searchTextBox.Width = compact ? 220 : Math.Clamp(160 + width - ExplorerLayout.ToolbarWidth, 160, 220);
        if (moreButton.IsVisible == compact || moreButton.Flyout is not Flyout flyout) return;

        if (compact)
        {
            inlineSort.Content = null;
            sortPanel.Orientation = Avalonia.Layout.Orientation.Vertical;
            flyout.Content = sortPanel;
        }
        else
        {
            flyout.Hide();
            flyout.Content = null;
            sortPanel.Orientation = Avalonia.Layout.Orientation.Horizontal;
            inlineSort.Content = sortPanel;
        }
        inlineSort.IsVisible = !compact;
        moreButton.IsVisible = compact;
    }

    public bool IsSingleSelectionEnabled
    {
        get => GetValue(IsSingleSelectionEnabledProperty);
        set => SetValue(IsSingleSelectionEnabledProperty, value);
    }

    public bool IsFileDropImportEnabled
    {
        get => GetValue(IsFileDropImportEnabledProperty);
        set => SetValue(IsFileDropImportEnabledProperty, value);
    }

    public SelectionMode ExpectedSelectionMode
    {
        get => _expectedSelectionMode;
        private set => SetAndRaise(ExpectedSelectionModeProperty, ref _expectedSelectionMode, value);
    }

    public bool IsAddonNodeViewEnabled
    {
        get => GetValue(IsAddonNodeViewEnabledProperty);
        set => SetValue(IsAddonNodeViewEnabledProperty, value);
    }

    private void ShowRecursiveChange(RecursiveEnableChange change)
    {
        if (Notices is not { } notices) return;
        string text = change.ChangedCount == 0 ? Texts.RecursiveUnchanged :
            (change.Enabled ? Texts.RecursiveEnabled : Texts.RecursiveDisabled).FormatNoThrow(change.ChangedCount);
        if (change.ProtectedGroups) text += " " + Texts.RecursiveProtected;
        notices.ShowRecursive(text, change.ChangedCount == 0 ? null : Undo, unchanged: change.ChangedCount == 0);

        void Undo()
        {
            int restored = change.Undo();
            string message = restored == change.ChangedCount
                ? Texts.RecursiveRestored.FormatNoThrow(restored)
                : Texts.RecursivePartialUndo.FormatNoThrow(restored, change.ChangedCount - restored);
            notices.ShowRecursive(message, null);
        }
    }

    private void ConnectViewModel(AddonNodeExplorerViewModel viewModel, CompositeDisposable disposables)
    {
        ArrangeDetails();
        Disposable.Create(() => _tileAnchor = default).DisposeWith(disposables);
        Observable.Merge<RecursiveEnableChange>(viewModel.EnableGroupsRecursivelyCommand,
            viewModel.DisableGroupsRecursivelyCommand, viewModel.EnableRecursivelyCommand,
            viewModel.DisableRecursivelyCommand)
            .Subscribe(ShowRecursiveChange)
            .DisposeWith(disposables);
        void SelectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args) =>
            Notices?.DisableRetry(NoticeOperation.Export, NoticeOperation.ScanSelection,
                NoticeOperation.ScanAddon, NoticeOperation.Convert);
        viewModel.SelectedNodes.CollectionChanged += SelectionChanged;
        Disposable.Create(() => viewModel.SelectedNodes.CollectionChanged -= SelectionChanged).DisposeWith(disposables);
        void ClearNotice()
        {
            Notices?.DisableRetry(NoticeOperation.Import, NoticeOperation.Export, NoticeOperation.ScanAll,
                NoticeOperation.ScanSelection, NoticeOperation.ScanAddon, NoticeOperation.Convert);
            Notices?.ClearRecursive();
        }
        viewModel.AddonRoot.RegisterInvalidHandler(ClearNotice).DisposeWith(disposables);
        Disposable.Create(ClearNotice).DisposeWith(disposables);

        this.WhenAnyValue(x => x.IsFileDropImportEnabled)
            .Subscribe(enabled => viewModel.ShowGuidedEmptyState = enabled)
            .DisposeWith(disposables);

        viewModel.WhenAnyValue(x => x.CurrentGroup)
            .Subscribe(_ =>
            {
                Notices?.DisableRetry(NoticeOperation.Import);
                Focus();
            })
            .DisposeWith(disposables);

        // A box drag's snapshot / cached bounds are only valid for the item
        // set and layout it started in; abort (without restoring indexes
        // that may now point at different items) if either changes mid-drag.
        viewModel.WhenAnyValue(x => x.CurrentNodes)
            .Subscribe(_ => CancelBoxSelection())
            .DisposeWith(disposables);
        viewModel.WhenAnyValue(x => x.ListItemViewKind)
            .Subscribe(_ => CancelBoxSelection())
            .DisposeWith(disposables);

        viewModel.WhenAnyValue(x => x.TileViewSize)
            .Subscribe(size =>
            {
                Resources["AddonTileSize"] = size;
            })
            .DisposeWith(disposables);

        // Tile virtualization kill-switch: swap only the tile ListBox
        // ItemsPanel between the virtualizing panel and a plain WrapPanel.
        viewModel.WhenAnyValue(x => x.IsTileVirtualizationEnabled)
            .Subscribe(enabled =>
            {
                tileListBox.ItemsPanel = enabled
                    ? new FuncTemplate<Panel?>(() =>
                    {
                        var panel = new VirtualizingTilePanel();
                        panel[!VirtualizingTilePanel.TileSizeProperty] =
                            new Binding(nameof(AddonNodeExplorerViewModel.TileViewSize));
                        return panel;
                    })
                    : new FuncTemplate<Panel?>(() => new WrapPanel());
            })
            .DisposeWith(disposables);

        viewModel.ConfirmDeleteInteraction.RegisterHandler(async (context) =>
        {
            bool result = await CommonMessageBoxes.ConfirmDanger(this.GetRootWindow(), Texts.ConfirmDeleteMessage, Texts.ConfirmDelete);
            context.SetOutput(result);
        }).DisposeWith(disposables);

        viewModel.ConfirmPermanentDeleteInteraction.RegisterHandler(async (context) =>
        {
            bool result = await CommonMessageBoxes.ConfirmDanger(this.GetRootWindow(), Texts.ConfirmPermanentDeleteMessage, Texts.ConfirmPermanentDelete);
            context.SetOutput(result);
        }).DisposeWith(disposables);

        viewModel.ShowMoveExceptionInteraction.RegisterHandler(async context =>
        {
            (Exception exception, string name) = context.Input;
            await CommonMessageBoxes.ShowException(this.GetRootWindow(), exception, Texts.FailedToMoveItemWithName.FormatNoThrow(name));
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowBatchMoveExceptionInteraction.RegisterHandler(async context =>
        {
            (Exception exception, string name) = context.Input;
            var reply = await CommonMessageBoxes.GetOperationInterruptReply(this.GetRootWindow(), exception, Texts.FailedToMoveItemWithName.FormatNoThrow(name));
            context.SetOutput(reply);
        }).DisposeWith(disposables);

        viewModel.ShowDeletionInteraction.RegisterHandler(async context =>
        {
            var owner = this.GetRootWindow();
            try
            {
                var (nodes, mode) = context.Input;
                if (Notices is { } notices)
                {
                    var batch = viewModel.AddonRoot.Deletions.Begin(nodes, mode);
                    if (batch == null) notices.Enqueue(Texts.DeletionUnavailable, NoticeKind.Warning);
                    else notices.ShowDeletion(batch);
                }
            }
            catch (Exception ex)
            {
                await CommonMessageBoxes.ShowException(owner, ex, Texts.DeletingAddons);
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowNewWorkshopCollectionWindowInteraction.RegisterHandler(context =>
        {
            var (addonRoot, addonGroup, collectionId) = context.Input;
            var window = new NewWorkshopCollectionWindow
            {
                DataContext = new NewWorkshopCollectionViewModel(addonRoot, addonGroup, collectionId)
            };
            window.Show();
            window.Activate();

            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowImportResultInteraction.RegisterHandler(context =>
        {
            Notices?.ShowImport(context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowImportErrorInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowException(this.GetRootWindow(), context.Input, Texts.ImportErrorMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowDropImportSummaryInteraction.RegisterHandler(context =>
        {
            Notices?.Enqueue(Texts.DropImportSummary, NoticeKind.Warning, context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ConfirmConvertToLocalBatchInteraction.RegisterHandler(async context =>
        {
            bool result = await CommonMessageBoxes.Confirm(this.GetRootWindow(), context.Input, Texts.ConvertToLocalAddon);
            context.SetOutput(result);
        }).DisposeWith(disposables);

        viewModel.ShowConvertToLocalSummaryInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowInfo(this.GetRootWindow(), context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        void OnScrollToNodeRequested(AddonNode node)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var targetListBox = viewModel.IsGridView ? gridListBox : tileListBox;
                targetListBox.ScrollIntoView(node);
            }, DispatcherPriority.Loaded);
        }
        viewModel.ScrollToNodeRequested += OnScrollToNodeRequested;
        Disposable.Create(() => viewModel.ScrollToNodeRequested -= OnScrollToNodeRequested)
            .DisposeWith(disposables);
    }

    private void OnBoxPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_boxListBox is not null
            || IsSingleSelectionEnabled
            || ViewModel is null
            || sender is not ListBox listBox
            || e.Pointer.Type != PointerType.Mouse
            || !e.Properties.IsLeftButtonPressed
            || e.Source is not Visual source)
        {
            return;
        }

        // Only blank area starts a box drag: presses on an item (including
        // its enable button) or on the scroll bar keep existing behavior.
        foreach (var ancestor in source.GetSelfAndVisualAncestors())
        {
            if (ancestor is ListBoxItem || ancestor is ScrollBar)
            {
                return;
            }
            if (ancestor == listBox)
            {
                break;
            }
        }

        _boxListBox = listBox;
        _boxPointer = e.Pointer;
        _boxActive = false;
        // Ctrl and Shift both mean union with the pre-drag selection.
        _boxUnion = e.KeyModifiers.HasFlag(KeyModifiers.Control)
            || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _boxSnapshot = new HashSet<int>(listBox.Selection.SelectedIndexes);
        _boxContainerBounds.Clear();
        CacheRealizedContainerBounds(listBox);
        _boxScrollViewer = listBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        _boxStartScrollOffset = _boxScrollViewer?.Offset ?? default;
        _boxStartContainerPoint = e.GetPosition(currentNodesContainerControl);
        _boxCurrentContainerPoint = _boxStartContainerPoint;

        var panel = listBox.ItemsPanelRoot;
        var panelOrigin = panel?.TranslatePoint(new Point(0, 0), currentNodesContainerControl)
            ?? _boxStartContainerPoint;
        _boxStartContentPoint = _boxStartContainerPoint - panelOrigin;

        e.Pointer.Capture(listBox);
    }

    private void OnBoxPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_boxListBox is null || e.Pointer != _boxPointer)
        {
            return;
        }
        if (!e.Properties.IsLeftButtonPressed)
        {
            EndBoxSelection(restoreSnapshot: true, releaseCapture: true);
            return;
        }

        _boxCurrentContainerPoint = e.GetPosition(currentNodesContainerControl);
        if (!_boxActive)
        {
            if (!BoxSelectionGeometry.ExceedsDragThreshold(
                    _boxStartContainerPoint, _boxCurrentContainerPoint))
            {
                return;
            }
            _boxActive = true;
            Notices?.RefreshPlacement();
            currentNodesContainerControl.Classes.Set("box-selecting", true);
            Focus();
            _boxAutoScrollTimer.Start();
        }

        e.Handled = true;
        UpdateBoxSelection();
    }

    private void OnBoxPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_boxListBox is not { } listBox || e.Pointer != _boxPointer
            || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (_boxActive)
        {
            e.Handled = true;
            EndBoxSelection(restoreSnapshot: false, releaseCapture: true);
        }
        else
        {
            // Blank click below the drag threshold: clear the selection, or
            // keep it when a union modifier was held. Done explicitly rather
            // than relying on the ListBox template's blank-click behavior.
            var snapshot = _boxSnapshot;
            var union = _boxUnion;
            EndBoxSelection(restoreSnapshot: false, releaseCapture: true);
            ApplyBoxSelection(listBox, union ? snapshot : new HashSet<int>());
        }
    }

    private void OnBoxPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_boxListBox is not null && e.Pointer == _boxPointer)
        {
            EndBoxSelection(restoreSnapshot: true, releaseCapture: false);
        }
    }

    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_boxListBox is not null && e.Key == Key.Escape)
        {
            e.Handled = true;
            EndBoxSelection(restoreSnapshot: true, releaseCapture: true);
        }
    }

    private void OnBoxAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_boxActive || _boxListBox is not { } listBox)
        {
            return;
        }

        if (_boxScrollViewer is { } scrollViewer)
        {
            var pointerY = _boxCurrentContainerPoint.Y
                - (listBox.TranslatePoint(new Point(0, 0), currentNodesContainerControl)?.Y ?? 0);
            var delta = BoxSelectionGeometry.AutoScrollDelta(pointerY, listBox.Bounds.Height);
            if (delta != 0)
            {
                var maxOffsetY = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
                var offsetY = Math.Clamp(scrollViewer.Offset.Y + delta, 0, maxOffsetY);
                scrollViewer.Offset = new Vector(scrollViewer.Offset.X, offsetY);
            }
        }

        // Also refreshes realized-container bounds after the scroll layout.
        UpdateBoxSelection();
    }

    private void CancelBoxSelection()
    {
        if (_boxListBox is not null)
        {
            EndBoxSelection(restoreSnapshot: false, releaseCapture: true);
        }
    }

    private void EndBoxSelection(bool restoreSnapshot, bool releaseCapture)
    {
        var listBox = _boxListBox;
        var pointer = _boxPointer;
        var snapshot = _boxSnapshot;

        // Clear state first so the PointerCaptureLost raised by releasing
        // capture does not re-enter as a cancellation.
        _boxListBox = null;
        _boxPointer = null;
        _boxScrollViewer = null;
        _boxActive = false;
        _boxUnion = false;
        Notices?.RefreshPlacement();
        _boxSnapshot = new HashSet<int>();
        _boxContainerBounds.Clear();
        _boxAutoScrollTimer.Stop();
        boxSelectionRectangle.IsVisible = false;
        currentNodesContainerControl.Classes.Set("box-selecting", false);

        if (restoreSnapshot && listBox is not null)
        {
            ApplyBoxSelection(listBox, snapshot);
        }
        if (releaseCapture)
        {
            pointer?.Capture(null);
        }
    }

    private void UpdateBoxSelection()
    {
        if (!_boxActive || _boxListBox is not { } listBox)
        {
            return;
        }
        if (IsSingleSelectionEnabled)
        {
            CancelBoxSelection();
            return;
        }

        var scrollDelta = (_boxScrollViewer?.Offset ?? default) - _boxStartScrollOffset;
        var currentContentPoint = _boxStartContentPoint
            + (_boxCurrentContainerPoint - _boxStartContainerPoint)
            + scrollDelta;
        var contentRect = BoxSelectionGeometry.Normalize(_boxStartContentPoint, currentContentPoint);

        HashSet<int> hitIndexes;
        if (listBox.ItemsPanelRoot is VirtualizingTilePanel tilePanel)
        {
            // Geometry alone covers unrealized tiles beyond the viewport.
            hitIndexes = BoxSelectionGeometry.TileIndexes(
                contentRect, tilePanel.Columns, tilePanel.CellWidth, tilePanel.CellHeight,
                listBox.ItemCount);
        }
        else
        {
            // Grid view / WrapPanel fallback: only containers realized so
            // far (scrolled into the viewport) have known bounds. Caching
            // them keeps rows selected while they are scrolled out of view
            // but still inside the rectangle, and lets shrinking the
            // rectangle deselect them again.
            CacheRealizedContainerBounds(listBox);
            hitIndexes = BoxSelectionGeometry.ContainerIndexes(contentRect, _boxContainerBounds);
        }

        ApplyBoxSelection(listBox, BoxSelectionGeometry.MergeTarget(
            hitIndexes, _boxUnion ? _boxSnapshot : null));

        // The start point is fixed in content coordinates, so on screen it
        // shifts opposite the scroll offset.
        var overlayRect = BoxSelectionGeometry.Normalize(
            _boxStartContainerPoint - scrollDelta, _boxCurrentContainerPoint);
        Canvas.SetLeft(boxSelectionRectangle, overlayRect.X);
        Canvas.SetTop(boxSelectionRectangle, overlayRect.Y);
        boxSelectionRectangle.Width = overlayRect.Width;
        boxSelectionRectangle.Height = overlayRect.Height;
        boxSelectionRectangle.IsVisible = true;
    }

    private void CacheRealizedContainerBounds(ListBox listBox)
    {
        foreach (var container in listBox.GetRealizedContainers())
        {
            var index = listBox.IndexFromContainer(container);
            if (index >= 0)
            {
                _boxContainerBounds[index] = container.Bounds;
            }
        }
    }

    private static void ApplyBoxSelection(ListBox listBox, HashSet<int> targetIndexes)
    {
        var selection = listBox.Selection;
        var currentIndexes = new HashSet<int>(selection.SelectedIndexes);
        targetIndexes.RemoveWhere(index => index < 0 || index >= listBox.ItemCount);
        var (toSelect, toDeselect) = BoxSelectionGeometry.Diff(currentIndexes, targetIndexes);
        if (toSelect.Count == 0 && toDeselect.Count == 0)
        {
            return;
        }

        selection.BeginBatchUpdate();
        try
        {
            foreach (var index in toDeselect)
            {
                selection.Deselect(index);
            }
            foreach (var index in toSelect)
            {
                selection.Select(index);
            }
        }
        finally
        {
            selection.EndBatchUpdate();
        }
    }

    private void OnSelectionCornerRadiusChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox listBox)
        {
            UpdateSelectionCornerRadius(listBox);
        }
    }

    private void OnSelectionCornerRadiusLayoutUpdated(object? sender, EventArgs e)
    {
        if (sender is ListBox listBox)
        {
            UpdateSelectionCornerRadius(listBox);
        }
    }

    // Gives every realized selected container a per-corner CornerRadius so
    // contiguous selections form one union outline (see
    // SelectionCornerGeometry); unselected/recycled containers get their
    // local value cleared back to the style radius. Full reassignment on
    // every pass, never incremental, so a recycled container cannot keep a
    // stale radius from its previous index. Hover does not participate:
    // only selected neighbors square a corner off.
    private void UpdateSelectionCornerRadius(ListBox listBox)
    {
        var realized = new List<(Control Container, int Index)>();
        foreach (var container in listBox.GetRealizedContainers())
        {
            realized.Add((container, listBox.IndexFromContainer(container)));
        }

        var selectedIndexes = new HashSet<int>(listBox.Selection.SelectedIndexes);
        // The grid view is a single column: only up/down neighbors exist.
        var columns = listBox == gridListBox
            ? 1
            : listBox.ItemsPanelRoot switch
            {
                VirtualizingTilePanel tilePanel => Math.Max(1, tilePanel.Columns),
                WrapPanel => SelectionCornerGeometry.ColumnsFromFirstRow(
                    realized.Select(entry => entry.Container.Bounds.Y)),
                _ => 1,
            };

        // Concave-corner patches share this pass (same triggers), with
        // their own guard inside; the grid view (1 column) has no concave
        // vertices and only clears the layer.
        var (cellWidth, cellHeight) = listBox.ItemsPanelRoot switch
        {
            VirtualizingTilePanel tilePanel => (tilePanel.CellWidth, tilePanel.CellHeight),
            WrapPanel => realized
                .Select(entry => entry.Container.Bounds)
                .Where(bounds => bounds.Width > 0 && bounds.Height > 0)
                .Select(bounds => (bounds.Width, bounds.Height))
                .FirstOrDefault(),
            _ => (0.0, 0.0),
        };
        UpdateConcavePatches(listBox, selectedIndexes, columns, cellWidth, cellHeight);
        if (listBox == tileListBox && tileListBox.IsVisible && tileListBox.IsArrangeValid)
            PreserveTilePosition(columns, cellHeight);

        // Guard over everything the result depends on: columns, item
        // count, the selected index set and the realized container->index
        // mapping (container identity included, so recycling a container
        // onto a different index within the same realized range still
        // recomputes). Compared exactly, not hashed, so no collision can
        // skip a needed pass; iteration-order flips only cause a harmless
        // recompute.
        if (_selectionCornerStates.TryGetValue(listBox, out var applied)
            && applied.Columns == columns
            && applied.ItemCount == listBox.ItemCount
            && applied.SelectedIndexes.SetEquals(selectedIndexes)
            && applied.Realized.SequenceEqual(realized))
        {
            return;
        }
        // Record before applying so a re-entrant pass cannot redo the work.
        _selectionCornerStates[listBox] = new SelectionCornerState(
            columns, listBox.ItemCount, selectedIndexes, realized);

        var fullRadius = new CornerRadius(SelectionCornerGeometry.FullRadius);
        foreach (var (container, index) in realized)
        {
            if (container is not ListBoxItem item)
            {
                continue;
            }

            if (index < 0 || !selectedIndexes.Contains(index))
            {
                item.ClearValue(ListBoxItem.CornerRadiusProperty);
                continue;
            }

            var radius = SelectionCornerGeometry.ForSelectedIndex(
                index, selectedIndexes, columns, listBox.ItemCount);
            if (radius == fullRadius)
            {
                // Isolated selection: leave the style radius in charge.
                item.ClearValue(ListBoxItem.CornerRadiusProperty);
            }
            else
            {
                item.CornerRadius = radius;
            }
        }
    }

    // Rebuilds the concave-corner fillet patches when (and only when)
    // everything they depend on changed. Runs on every corner-radius
    // pass, before that pass's own guard, so a layer cleared for the
    // grid view is rebuilt on return to the tile view even when the
    // selection never changed. Selection edits during a box drag rebuild
    // per frame, the same order of work as the per-corner recompute.
    private void UpdateConcavePatches(
        ListBox listBox, HashSet<int> selectedIndexes, int columns,
        double cellWidth, double cellHeight)
    {
        if (listBox == tileListBox && tileListBox.IsVisible)
        {
            EnsureTileScrollViewerHooked();
            SyncConcavePatchTransform();
        }

        // Only the visible tile view shows patches: the grid view is a
        // single column (no concave vertices), and a pass from the hidden
        // ListBox (its selection follows the same binding) must neither
        // draw over the visible view nor clear the visible view's layer,
        // so it leaves the layer and its guard state untouched.
        if (!listBox.IsVisible)
        {
            return;
        }
        var show = listBox == tileListBox
            && columns > 1 && cellWidth > 0 && cellHeight > 0;

        var state = new ConcavePatchState(
            show, columns, listBox.ItemCount, cellWidth, cellHeight, selectedIndexes);
        if (_concavePatchState is { } applied
            && applied.Show == state.Show
            && applied.Columns == state.Columns
            && applied.ItemCount == state.ItemCount
            && applied.CellWidth == state.CellWidth
            && applied.CellHeight == state.CellHeight
            && applied.SelectedIndexes.SetEquals(state.SelectedIndexes))
        {
            return;
        }
        _concavePatchState = state;

        selectionConcavePatchContentCanvas.Children.Clear();
        if (!show)
        {
            return;
        }

        foreach (var vertex in SelectionCornerGeometry.ConcaveVertices(
                     selectedIndexes, columns, listBox.ItemCount))
        {
            selectionConcavePatchContentCanvas.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = CreateConcavePatchGeometry(vertex, cellWidth, cellHeight),
            });
        }
    }

    // The fillet for one concave vertex: the FullRadius square in the
    // notch quadrant minus the quarter disc of the same radius centered
    // FullRadius into the notch, so the arc is tangent to both straight
    // selection edges. The same cap serves both notch kinds: with an
    // item in the notch, the card corner (inset 3, radius 12, concentric
    // with the arc) leaves the 3px annulus between the arcs as the same
    // transparent gap the straight edges have, and the cap never paints
    // over the card; with an empty notch the whole cap is the fillet.
    // The straight sides extend 1px into the selected quadrants (same
    // fill, invisible) so antialiasing leaves no hairline seam.
    private static PathGeometry CreateConcavePatchGeometry(
        SelectionCornerGeometry.ConcaveVertex vertex, double cellWidth, double cellHeight)
    {
        const double overlap = 1;
        var radius = SelectionCornerGeometry.FullRadius;
        var directionX = vertex.NotchDirectionX;
        var directionY = vertex.NotchDirectionY;
        var vertexPoint = new Point(
            vertex.VertexColumn * cellWidth, vertex.VertexRow * cellHeight);
        var center = new Point(
            vertexPoint.X + directionX * radius, vertexPoint.Y + directionY * radius);

        var figure = new PathFigure
        {
            StartPoint = new Point(
                vertexPoint.X - directionX * overlap,
                vertexPoint.Y - directionY * overlap),
            IsClosed = true,
            Segments =
            [
                new LineSegment
                {
                    Point = new Point(center.X, vertexPoint.Y - directionY * overlap),
                },
                new LineSegment
                {
                    Point = new Point(center.X, vertexPoint.Y),
                },
                new ArcSegment
                {
                    Point = new Point(vertexPoint.X, center.Y),
                    Size = new Size(radius, radius),
                    IsLargeArc = false,
                    SweepDirection = directionX * directionY > 0
                        ? SweepDirection.CounterClockwise
                        : SweepDirection.Clockwise,
                },
                new LineSegment
                {
                    Point = new Point(vertexPoint.X - directionX * overlap, center.Y),
                },
            ],
        };
        return new PathGeometry { Figures = [figure] };
    }

    // The tile ScrollViewer lives in the ListBox template, so it is
    // discovered lazily and re-hooked if the template replaces it.
    // ScrollChanged is required in addition to the layout passes: with
    // the WrapPanel fallback, scrolling triggers no layout, so nothing
    // else would move the patches.
    private void EnsureTileScrollViewerHooked()
    {
        if (_tileScrollViewer is not null
            && _tileScrollViewer.GetVisualAncestors().Contains(tileListBox))
        {
            return;
        }

        if (_tileScrollViewer is not null)
        {
            _tileScrollViewer.ScrollChanged -= OnTileScrollChanged;
        }
        _tileScrollViewer = tileListBox.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault();
        if (_tileScrollViewer is not null)
        {
            _tileScrollViewer.ScrollChanged += OnTileScrollChanged;
        }
    }

    private (object? Items, int Count, int Columns, double Height, int Index, double Offset) _tileAnchor;

    // A pixel offset alone jumps to different mods when the number of tiles per row changes.
    // Keep the same anchor through successive resizes to avoid cumulative row rounding.
    private void PreserveTilePosition(int columns, double height)
    {
        if (_tileScrollViewer is not { } viewer || height <= 0 || columns <= 0) return;
        var previous = _tileAnchor;
        var offset = viewer.Offset.Y;
        var index = (int)(offset / height) * columns;
        if (previous.Items == tileListBox.ItemsSource && previous.Count == tileListBox.ItemCount
            && previous.Height == height)
        {
            if (columns != previous.Columns)
            {
                index = previous.Index;
                var target = index / columns * height + previous.Offset % height;
                viewer.Offset = new Vector(viewer.Offset.X, target);
                offset = viewer.Offset.Y;
            }
            else if (offset == previous.Offset)
            {
                return;
            }
        }
        _tileAnchor = (tileListBox.ItemsSource, tileListBox.ItemCount, columns, height, index, offset);
    }

    private void OnTileScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // The items panel's visual position may not reflect the new
        // offset yet at event time, so translate from the captured
        // zero-scroll content origin instead of re-measuring it.
        if (_concavePatchContentOrigin is { } origin && _tileScrollViewer is { } scrollViewer)
        {
            _concavePatchTransform.X = origin.X - scrollViewer.Offset.X;
            _concavePatchTransform.Y = origin.Y - scrollViewer.Offset.Y;
        }
        else
        {
            SyncConcavePatchTransform();
        }
    }

    // Aligns the patch layer with the items panel: patches are in
    // content coordinates, so the transform is the panel origin in
    // container coordinates (template inset minus scroll offset).
    // Captures that origin at zero scroll for OnTileScrollChanged.
    private void SyncConcavePatchTransform()
    {
        var panelOrigin = tileListBox.ItemsPanelRoot
            ?.TranslatePoint(new Point(0, 0), currentNodesContainerControl);
        if (panelOrigin is not { } origin)
        {
            return;
        }

        _concavePatchTransform.X = origin.X;
        _concavePatchTransform.Y = origin.Y;
        if (_tileScrollViewer is { } scrollViewer)
        {
            _concavePatchContentOrigin = origin + scrollViewer.Offset;
        }
    }

    private void SetFileDropOverlayVisible(bool visible)
    {
        if (_isFileDropOverlayVisible == visible)
        {
            return;
        }
        _isFileDropOverlayVisible = visible;
        fileDropOverlay.Opacity = visible ? 1d : 0d;
    }

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        if (!_dragOver)
        {
            _dragOver = true;
            Notices?.RefreshPlacement();
        }
        _fileDragGeneration++;
        if (!IsFileDropImportEnabled || ViewModel is null)
        {
            SetFileDropOverlayVisible(false);
            return;
        }
        bool canImport = GetDroppedFilePaths(e).Any(IsImportableFilePath);
        e.DragEffects = canImport ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (canImport)
        {
            SetFileDropOverlayVisible(true);
        }
        else
        {
            SetFileDropOverlayVisible(false);
        }
    }

    private void OnFileDragLeave(object? sender, DragEventArgs e)
    {
        // DragLeave bubbles from every child element inside a tile as the
        // pointer crosses internal boundaries. Defer hiding until after input
        // events in the same turn so an immediately-following DragEnter/DragOver
        // on the sibling/parent keeps the overlay steady with zero flicker.
        var generationAtLeave = _fileDragGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (_fileDragGeneration == generationAtLeave)
            {
                _dragOver = false;
                Notices?.RefreshPlacement();
                SetFileDropOverlayVisible(false);
            }
        }, DispatcherPriority.Background);
    }

    private async void OnFileDrop(object? sender, DragEventArgs e)
    {
        _dragOver = false;
        _fileDragGeneration++;
        Notices?.RefreshPlacement();
        SetFileDropOverlayVisible(false);
        if (!IsFileDropImportEnabled || ViewModel is not { } viewModel)
        {
            return;
        }
        var filePaths = GetDroppedFilePaths(e).ToArray();
        if (filePaths.Length == 0)
        {
            return;
        }
        e.Handled = true;
        await viewModel.ImportDroppedFilesAsync(filePaths);
    }

    private static IEnumerable<string> GetDroppedFilePaths(DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File))
        {
            return [];
        }
        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
        {
            return [];
        }
        return files.Select(file => file.Path.LocalPath);
    }

    private static bool IsImportableFilePath(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return (string.Equals(extension, ".vpk", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".rar", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".7z", StringComparison.OrdinalIgnoreCase))
            && File.Exists(filePath);
    }
    
    private void AddonNodeExplorerView_DoubleTapped(TappedEventArgs e)
    {
        var viewModel = ViewModel;
        if (viewModel != null)
        {
            if (e.Source is Control sourceControl)
            {
                if (TryGetNodeInCurrentNodesFromControl(sourceControl) is { } addon)
                {
                    if (addon is AddonGroup addonGroup)
                    {
                        viewModel.GotoGroup(addonGroup);
                        e.Handled = true;
                    }
                    else if (addon is RefAddonNode refAddon && refAddon.ActualSourceAddon is AddonGroup sourceAddonGroup)
                    {
                        viewModel.GotoGroup(sourceAddonGroup);
                        e.Handled = true;
                    }
                }
            }
        }
    }

    private AddonNode? TryGetNodeInCurrentNodesFromControl(Control control)
    {
        bool inCurrentNodesContainerControl = false;
        foreach (var ancestor in control.GetLogicalAncestors())
        {
            if (ancestor == currentNodesContainerControl)
            {
                inCurrentNodesContainerControl = true;
                break;
            }
        }
        if (!inCurrentNodesContainerControl)
        {
            return null;
        }
        
        foreach (var selfOrAncestor in control.GetSelfAndLogicalAncestors())
        {
            if (selfOrAncestor is Control selfOrAncestorControl && selfOrAncestorControl.DataContext is AddonNode node)
            {
                return node;
            }
        }
        return null;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (ViewModel is { } viewModel)
        {
            if (e.InitialPressMouseButton == MouseButton.XButton1)
            {
                viewModel.GotoParent();
            }
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled)
        {
            return;
        }

        if (ViewModel is { } viewModel)
        {
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
            {
                e.Handled = true;
                searchTextBox.Focus();
                return;
            }

            if (IsTextInputSource(e.Source))
            {
                return;
            }

            if (e.KeyModifiers == KeyModifiers.Control)
            {
                if (e.Key == Key.X && ((System.Windows.Input.ICommand)viewModel.MoveCommand).CanExecute(null))
                {
                    e.Handled = true;
                    await viewModel.MoveCommand.Execute();
                }
                else if (e.Key == Key.V && ((System.Windows.Input.ICommand)viewModel.MoveHereCommand).CanExecute(null))
                {
                    e.Handled = true;
                    await viewModel.MoveHereCommand.Execute();
                }
            }
            else if (e.KeyModifiers == KeyModifiers.Shift && e.Key == Key.Delete)
            {
                if (((System.Windows.Input.ICommand)viewModel.PermanentDeleteCommand).CanExecute(null))
                {
                    e.Handled = true;
                    await viewModel.PermanentDeleteCommand.Execute();
                }
            }
            else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Left)
            {
                if (viewModel.CurrentGroup is not null)
                {
                    e.Handled = true;
                    viewModel.GotoParent();
                }
            }
            else if (e.KeyModifiers == KeyModifiers.None)
            {
                if (e.Key == Key.Delete && ((System.Windows.Input.ICommand)viewModel.DeleteCommand).CanExecute(null))
                {
                    e.Handled = true;
                    await viewModel.DeleteCommand.Execute();
                }
                else if (e.Key == Key.F2)
                {
                    if (addonNodeView.IsEffectivelyVisible)
                    {
                        e.Handled = true;
                        addonNodeView.NameEditingControl.StartEditing();
                    }
                }
                else if (e.Key == Key.Enter
                    && !(e.Source is Visual sourceVisual && sourceVisual.GetSelfAndVisualAncestors().Any(a => a is Button)))
                {
                    if (viewModel.SelectedNode is AddonGroup selectedGroup)
                    {
                        e.Handled = true;
                        viewModel.GotoGroup(selectedGroup);
                    }
                    else if (viewModel.SelectedNode is RefAddonNode refAddon && refAddon.ActualSourceAddon is AddonGroup refTargetGroup)
                    {
                        e.Handled = true;
                        viewModel.GotoGroup(refTargetGroup);
                    }
                }
            }
        }
    }

    private static bool IsTextInputSource(object? source)
    {
        if (source is not Visual visual)
        {
            return false;
        }
        foreach (var ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ancestor is TextBox or SelectableTextBlock or EditableTextBlock { IsEditing: true })
            {
                return true;
            }
        }
        return false;
    }
}

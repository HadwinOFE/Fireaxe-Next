using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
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

    static AddonNodeExplorerView()
    {
        DoubleTappedEvent.AddClassHandler<AddonNodeExplorerView>((x, e) => x.AddonNodeExplorerView_DoubleTapped(e));
    }

    public AddonNodeExplorerView()
    {
        InitializeComponent();

        Focusable = true;

        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DropEvent, OnFileDrop);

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

        this.WhenAnyValue(x => x.IsSingleSelectionEnabled)
            .Select(singleSelection => singleSelection ? SelectionMode.Single : SelectionMode.Multiple)
            .Subscribe(selectionMode => ExpectedSelectionMode = selectionMode);

        this.WhenAnyValue(x => x.IsAddonNodeViewEnabled)
            .Subscribe(isAddonNodeViewEnabled =>
            {
                if (isAddonNodeViewEnabled)
                {
                    rootGrid.ColumnDefinitions[AddonNodeViewColumnIndex].MaxWidth = double.PositiveInfinity;
                }
                else
                {
                    rootGrid.ColumnDefinitions[AddonNodeViewColumnIndex].MaxWidth = 0;
                }
            });

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            
        });

        this.RegisterViewModelConnection(ConnectViewModel); 

        searchOptionsButton.Click += (sender, e) =>
        {
            searchOptionsControl.IsVisible = !searchOptionsControl.IsVisible;
        };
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

    private void ConnectViewModel(AddonNodeExplorerViewModel viewModel, CompositeDisposable disposables)
    {
        viewModel.WhenAnyValue(x => x.CurrentGroup)
            .Subscribe(_ => Focus())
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

        viewModel.ShowDeletionProgressInteraction.RegisterHandler(context =>
        {
            var operations = context.Input;
            var progressViewModel = new OperationsProgressViewModel();

            var window = new OperationsProgressWindow
            {
                DataContext = progressViewModel,
                Title = Texts.DeletingAddons,
                OperationsProgressView =
                {
                    MessageTemplate = OperationsProgressViewMessageTemplates.Deletion
                }
            };
            window.Show();
            window.Activate();

            new TaskOperationsProgressNotifier(operations, false, progressViewModel);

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

        viewModel.ShowImportResultInteraction.RegisterHandler(async context =>
        {
            var window = new AddonImportResultWindow
            {
                DataContext = new AddonImportResultViewModel(context.Input)
            };
            await window.ShowDialog(this.GetRootWindow());
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowImportErrorInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowException(this.GetRootWindow(), context.Input, Texts.ImportErrorMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowDropImportSummaryInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowInfo(this.GetRootWindow(), context.Input);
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
        _boxSnapshot = new HashSet<int>();
        _boxContainerBounds.Clear();
        _boxAutoScrollTimer.Stop();
        boxSelectionRectangle.IsVisible = false;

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

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        if (!IsFileDropImportEnabled || ViewModel is null)
        {
            return;
        }
        e.DragEffects = GetDroppedFilePaths(e).Any(IsImportableFilePath) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnFileDrop(object? sender, DragEventArgs e)
    {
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

        if (ViewModel is { } viewModel)
        {
            if (e.KeyModifiers == KeyModifiers.Control)
            {
                if (e.Key == Key.X)
                {
                    e.Handled = true;
                    await viewModel.MoveCommand.Execute();
                }
                else if (e.Key == Key.V)
                {
                    e.Handled = true;
                    await viewModel.MoveHereCommand.Execute();
                }
                else if (e.Key == Key.F)
                {
                    e.Handled = true;
                    searchTextBox.Focus();
                }
            }
            else
            {
                if (e.Key == Key.Delete)
                {
                    e.Handled = true;
                    await viewModel.DeleteCommand.Execute();
                }
                else if (e.Key == Key.F2)
                {
                    if (addonNodeView.IsEffectivelyVisible)
                    {
                        addonNodeView.NameEditingControl.StartEditing();
                    }
                }
            }
        }
    }
}

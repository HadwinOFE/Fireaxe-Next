using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.LogicalTree;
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

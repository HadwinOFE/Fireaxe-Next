using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using FireAxe.Resources;
using ReactiveUI;
using Serilog;

namespace FireAxe.ViewModels;

// Management tool for ignored workshop updates (#52 companion). Holds the
// AddonRoot it was opened with and closes itself (via IsValid) when that
// root goes away; reopening picks up the new root. It never triggers a
// network check: row status is read from the current problem marks only.
public sealed class IgnoredWorkshopUpdatesViewModel : ViewModelBase, IActivatableViewModel, IValidity
{
    public sealed class RowViewModel : ViewModelBase
    {
        internal RowViewModel(WorkshopVpkAddon addon)
        {
            Addon = addon;
            Name = addon.Name;
            // Second row line, composed as one string so the window can
            // ellipsize it as a whole: group path, ignored version (to
            // the minute; seconds only added width), labeled id.
            string groupPathText = addon.Group?.NodePath ?? Texts.RootGroup;
            string ignoredVersionTimeText = addon.IgnoredUpdateTimeUpdated is { } ignored
                ? Texts.IgnoredVersionTimeFormat.FormatNoThrow(
                    DateTimeOffset.FromUnixTimeSeconds((long)ignored).LocalDateTime
                        .ToString("yyyy-MM-dd HH:mm"))
                : "";
            string publishedFileIdText = addon.PublishedFileId is { } publishedFileId
                ? $"ID {publishedFileId}"
                : "";
            MetadataText = string.Join(" · ",
                new[] { groupPathText, ignoredVersionTimeText, publishedFileIdText }
                    .Where(part => part.Length > 0));
            Status = WorkshopUpdatePromptPlanner.ClassifyIgnoredUpdate(addon);
            StatusText = Status switch
            {
                IgnoredWorkshopUpdateStatus.NewerVersionAvailable => Texts.IgnoredUpdateStatusNewer,
                IgnoredWorkshopUpdateStatus.IgnoredVersionPending => Texts.IgnoredUpdateStatusPending,
                IgnoredWorkshopUpdateStatus.InProgress => Texts.IgnoredUpdateStatusInProgress,
                IgnoredWorkshopUpdateStatus.Unknown => Texts.IgnoredUpdateStatusUnknown,
                _ => Texts.IgnoredUpdateStatusNoMarker,
            };
        }

        public WorkshopVpkAddon Addon { get; }

        public string Name { get; }

        public string MetadataText { get; }

        public IgnoredWorkshopUpdateStatus Status { get; }

        public string StatusText { get; }

        // Badge color selection for the window's local styles.
        public bool IsStatusNewer => Status == IgnoredWorkshopUpdateStatus.NewerVersionAvailable;

        public bool IsStatusPending => Status == IgnoredWorkshopUpdateStatus.IgnoredVersionPending;

        public bool IsStatusInProgress => Status == IgnoredWorkshopUpdateStatus.InProgress;

        public bool IsStatusUnknown => Status == IgnoredWorkshopUpdateStatus.Unknown;

        public bool IsStatusNoMarker => Status == IgnoredWorkshopUpdateStatus.NoUpdateMarker;
    }

    private CompositeDisposable? _rowSubscriptions = null;
    private bool _rebuildQueued = false;
    private bool _isBusy = false;

    public IgnoredWorkshopUpdatesViewModel(AddonRoot addonRoot)
    {
        ArgumentNullException.ThrowIfNull(addonRoot);
        AddonRoot = addonRoot;

        SelectedRows.CollectionChanged += (_, _) =>
        {
            this.RaisePropertyChanged(nameof(HasSelection));
            this.RaisePropertyChanged(nameof(HasSingleSelection));
        };

        RefreshCommand = ReactiveCommand.Create(Refresh);
        CancelIgnoreSelectedCommand = ReactiveCommand.Create(
            CancelIgnoreSelected, this.WhenAnyValue(x => x.HasSelection));
        CancelAllIgnoresCommand = ReactiveCommand.CreateFromTask(
            CancelAllIgnoresAsync, this.WhenAnyValue(x => x.HasRows));
        UpdateNowSelectedCommand = ReactiveCommand.CreateFromTask(
            UpdateNowSelectedAsync,
            this.WhenAnyValue(x => x.HasSelection, x => x.IsBusy, (hasSelection, isBusy) => hasSelection && !isBusy));
        LocateSelectedCommand = ReactiveCommand.Create(
            LocateSelected, this.WhenAnyValue(x => x.HasSingleSelection));
        OpenWorkshopPageSelectedCommand = ReactiveCommand.Create(
            OpenWorkshopPageSelected, this.WhenAnyValue(x => x.HasSingleSelection));

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            AddonRoot.RegisterInvalidHandler(() => IsValid = false)
                .DisposeWith(disposables);
            if (!IsValid)
            {
                return;
            }
            Disposable.Create(() =>
            {
                _rowSubscriptions?.Dispose();
                _rowSubscriptions = null;
            }).DisposeWith(disposables);
            Refresh();
        });
    }

    public ViewModelActivator Activator { get; } = new();

    public bool IsValid { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = true;

    public AddonRoot AddonRoot { get; }

    public ObservableCollection<RowViewModel> Rows { get; } = [];

    public ObservableCollection<RowViewModel> SelectedRows { get; } = [];

    public bool HasSelection => SelectedRows.Count > 0;

    public bool HasSingleSelection => SelectedRows.Count == 1;

    public bool HasRows => Rows.Count > 0;

    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CancelIgnoreSelectedCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CancelAllIgnoresCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> UpdateNowSelectedCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> LocateSelectedCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenWorkshopPageSelectedCommand { get; }

    public Interaction<int, bool> ConfirmCancelAllIgnoresInteraction { get; } = new();

    // Rebuilds the list from the root's current ignore records, keeping
    // the selection (by node id) where the rows survive.
    public void Refresh()
    {
        if (!IsValid || !AddonRoot.IsValid)
        {
            return;
        }

        var selectedIds = SelectedRows.Select(row => row.Addon.Id).ToHashSet();
        var addons = WorkshopUpdatePromptPlanner.GetIgnoredUpdates(
            AddonRoot.GetDescendants().OfType<WorkshopVpkAddon>());

        _rowSubscriptions?.Dispose();
        _rowSubscriptions = new CompositeDisposable();

        Rows.Clear();
        foreach (var addon in addons)
        {
            Rows.Add(new RowViewModel(addon));
            SubscribeToAddon(addon, _rowSubscriptions);
        }

        SelectedRows.Clear();
        foreach (var row in Rows)
        {
            if (selectedIds.Contains(row.Addon.Id))
            {
                SelectedRows.Add(row);
            }
        }
        this.RaisePropertyChanged(nameof(HasRows));
    }

    private void SubscribeToAddon(WorkshopVpkAddon addon, CompositeDisposable disposables)
    {
        NotifyCollectionChangedEventHandler problemsChanged = (_, _) => QueueRebuild();
        ((INotifyCollectionChanged)addon.Problems).CollectionChanged += problemsChanged;
        PropertyChangedEventHandler propertyChanged = (_, e) =>
        {
            if (e.PropertyName is nameof(WorkshopVpkAddon.IgnoredUpdateTimeUpdated)
                or nameof(WorkshopVpkAddon.DownloadItem)
                or nameof(WorkshopVpkAddon.DownloadCheckTask)
                or nameof(AddonNode.Name))
            {
                QueueRebuild();
            }
        };
        addon.PropertyChanged += propertyChanged;
        Disposable.Create(() =>
        {
            ((INotifyCollectionChanged)addon.Problems).CollectionChanged -= problemsChanged;
            addon.PropertyChanged -= propertyChanged;
        }).DisposeWith(disposables);
    }

    // Coalesce bursts (a check-all touching every listed item) into one
    // rebuild on the UI thread.
    private void QueueRebuild()
    {
        if (_rebuildQueued)
        {
            return;
        }
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildQueued = false;
            Refresh();
        }, DispatcherPriority.Background);
    }

    private void CancelIgnoreSelected()
    {
        // No confirmation for the selected subset; the update mark stays,
        // so the next prompt-triggering check offers the items again.
        foreach (var addon in SelectedRows.Select(row => row.Addon).ToArray())
        {
            if (addon.IsValid)
            {
                addon.IgnoredUpdateTimeUpdated = null;
            }
        }
        Refresh();
    }

    private async Task CancelAllIgnoresAsync()
    {
        var addons = WorkshopUpdatePromptPlanner.GetIgnoredUpdates(
            AddonRoot.GetDescendants().OfType<WorkshopVpkAddon>());
        if (addons.Count == 0)
        {
            Refresh();
            return;
        }
        bool confirm = await ConfirmCancelAllIgnoresInteraction.Handle(addons.Count);
        if (!confirm)
        {
            return;
        }
        foreach (var addon in addons)
        {
            if (addon.IsValid)
            {
                addon.IgnoredUpdateTimeUpdated = null;
            }
        }
        Refresh();
    }

    private async Task UpdateNowSelectedAsync()
    {
        var addons = SelectedRows.Select(row => row.Addon).ToArray();
        if (addons.Length == 0)
        {
            return;
        }
        IsBusy = true;
        try
        {
            // Started together; DownloadService limits the actual
            // downloads. Each item's ignore record is cleared first, so a
            // failed update is offered again by the next prompt.
            await Task.WhenAll(addons.Select(UpdateAddonAsync));
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    private static async Task UpdateAddonAsync(WorkshopVpkAddon addon)
    {
        if (!addon.IsValid)
        {
            return;
        }
        addon.IgnoredUpdateTimeUpdated = null;
        try
        {
            // Same two steps as the property panel's manual download.
            await addon.CheckDownloadAsync();
            if (addon.IsValid)
            {
                await addon.CheckDownloadAsync(forceDownload: true);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during updating a workshop addon from the ignored-updates tool.");
        }
    }

    private void LocateSelected()
    {
        if (SelectedRows.Count == 1 && SelectedRows[0].Addon.IsValid)
        {
            // MainWindowViewModel clears search/filter before jumping, so
            // the target is always reached; this window stays open.
            MessageBus.Current.SendMessage(new AddonNodeJumpMessage(SelectedRows[0].Addon));
        }
    }

    private void OpenWorkshopPageSelected()
    {
        if (SelectedRows.Count == 1
            && SelectedRows[0].Addon.PublishedFileId is { } publishedFileId)
        {
            Utils.OpenWorkshopPage(publishedFileId);
        }
    }
}

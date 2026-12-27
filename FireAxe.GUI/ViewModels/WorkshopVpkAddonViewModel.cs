using FireAxe.Resources;
using ReactiveUI;
using Serilog;
using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public class WorkshopVpkAddonViewModel : VpkAddonViewModel
{
    private DownloadItemViewModel? _downloadItemViewModel = null;

    private PublishedFileDetails? _publishedFileDetails = null;

    private bool _hasPendingDownload = false;

    private bool _canSaveRawArchive = false;

    private bool _isNonVpkArchiveOnly = false;

    private string _saveRawArchiveButtonText = Texts.SaveRawWorkshopFileAs;

    private readonly ObservableAsPropertyHelper<string> _displayItemId;

    private readonly ObservableAsPropertyHelper<string> _workshopTagsString;

    public WorkshopVpkAddonViewModel(WorkshopVpkAddon addon) : base(addon)
    {
        _displayItemId = this.WhenAnyValue(x => x.ItemId)
            .Select(itemId =>
            {
                if (itemId.Length == 0)
                {
                    return Texts.Null;
                }
                return itemId;
            })
            .ToProperty(this, nameof(DisplayItemId));

        _workshopTagsString = this.WhenAnyValue(x => x.PublishedFileDetails)
            .Select(details => string.Join(", ", details?.Tags?.OfType<PublishedFileDetails.TagObject>().Select(tag => tag.Tag) ?? []))
            .ToProperty(this, nameof(WorkshopTagsString));

        CheckDependenciesCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (Addon is { PublishedFileId: { } id } node)
                await AssignItemIdAsync(node, id, recheck: true);
        }, this.WhenAnyValue(x => x.ItemId).Select(value => value.Length > 0));

        ApplyTagsFromWorkshopCommand = ReactiveCommand.Create(() =>
        {
            var addon = Addon;
            if (addon == null)
            {
                return;
            }

            addon.RequestApplyTagsFromWorkshop = true;
            addon.Check();
        });
        DownloadCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (Addon is not { } addon || !addon.CanRequestUpdate()) return;
            var id = addon.PublishedFileId;
            AddonDownloadFailedProblem? Incompatible() => addon.Problems.OfType<AddonDownloadFailedProblem>()
                .FirstOrDefault(p => p.Exception is NetworkFailure { Reason: NetworkError.Resume });
            if (Incompatible() == null) await addon.UpdateIfNeededAsync();
            if (Addon != addon || !addon.IsValid || addon.PublishedFileId != id || Incompatible() is not { } problem) return;
            if (!await ConfirmRedownload.Handle(Unit.Default) || Addon != addon || !addon.CanRequestUpdate()
                || addon.PublishedFileId != id || Incompatible() != problem) return;
            try
            {
                if (addon.Root.DownloadService is DownloadService service)
                {
                    service.PrepareRedownload(Path.Join(addon.FullFilePath, Path.GetFileName(problem.FilePath)));
                    await addon.UpdateIfNeededAsync();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await ShowExceptionInteraction.Handle(ex);
            }
        }, this.WhenAnyValue(x => x.HasPendingDownload));
        SaveRawArchiveCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (Addon is not { } addon || !addon.CanSaveRawArchive()) return;
            if (addon.GetRawArchiveSaveFileName() is not { } suggestedFileName) return;
            string extension = WorkshopVpkAddon.GetArchiveExtension(addon.NonVpkArchiveFormat).TrimStart('.');
            string? targetPath = await SaveRawArchiveFileInteraction.Handle((suggestedFileName, extension));
            if (string.IsNullOrWhiteSpace(targetPath) || Addon != addon || !addon.CanSaveRawArchive()) return;

            bool shouldRemove = addon.IsNonVpkArchiveOnly;
            var showResult = ShowResultAfterRemoval;
            var showError = ShowExceptionAfterRemoval;
            var result = await addon.SaveRawArchiveAsync(targetPath);
            if (Addon != addon || !addon.IsValid) return;
            if (result.Status == DownloadStatus.Succeeded)
            {
                if (shouldRemove && addon.IsNonVpkArchiveOnly)
                {
                    try
                    {
                        await addon.DestroyWithFileAsync();
                    }
                    catch (Exception ex)
                    {
                        if (showError is not null) await showError(ex);
                        else await TryHandleInteractionAsync(ShowExceptionInteraction, ex);
                        return;
                    }
                    string message = Texts.SaveRawWorkshopFileSucceededAndRemoved.FormatNoThrow(targetPath);
                    if (showResult is not null) await showResult(message);
                    else await TryHandleInteractionAsync(ShowSaveRawArchiveResultInteraction, message);
                }
                else
                {
                    string message = Texts.SaveRawWorkshopFileSucceeded.FormatNoThrow(targetPath);
                    if (showResult is not null) await showResult(message);
                    else await TryHandleInteractionAsync(ShowSaveRawArchiveResultInteraction, message);
                }
            }
            else if (result.Status == DownloadStatus.Failed && result.Exception is { } ex)
            {
                if (showError is not null) await showError(ex);
                else await TryHandleInteractionAsync(ShowExceptionInteraction, ex);
            }
        }, this.WhenAnyValue(x => x.CanSaveRawArchive));
        RemoveFromLibraryCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (Addon is not { } addon || !addon.IsNonVpkArchiveOnly) return;
            var showError = ShowExceptionAfterRemoval;
            try
            {
                await addon.DestroyWithFileAsync();
            }
            catch (Exception ex)
            {
                if (showError is not null) await showError(ex);
                else await TryHandleInteractionAsync(ShowExceptionInteraction, ex);
            }
        }, this.WhenAnyValue(x => x.IsNonVpkArchiveOnly));
        DeleteRedundantVpkFilesCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var addon = Addon;
            if (addon is null)
            {
                return;
            }

            WorkshopVpkAddon.DeleteRedundantVpkFilesReport? report = null;
            try
            {
                report = addon.RequestDeleteRedundantVpkFiles();
                bool confirm = await ConfirmDeleteRedundantVpkFilesInteraction.Handle(report);
                if (report.IsEmpty || !confirm)
                {
                    return;
                }
                report.Execute();
                await ShowDeleteRedundantVpkFilesSuccessInteraction.Handle(report);
            }
            catch (Exception ex) when (report is null && ex is IOException or UnauthorizedAccessException)
            {
                await ShowScanFailureInteraction.Handle(ex);
            }
            catch (Exception ex)
            {
                await ShowExceptionInteraction.Handle(ex);
            }
        });
        ConvertToLocalCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var addon = Addon;
            if (addon == null)
            {
                return;
            }

            string addonName = addon.Name;
            bool confirm = await ConfirmConvertToLocalInteraction.Handle(Texts.ConvertToLocalConfirmMessage.FormatNoThrow(addonName));
            if (!confirm)
            {
                return;
            }

            WorkshopVpkAddon.ConvertToLocalResult result;
            try
            {
                result = await addon.ConvertToLocalAsync();
            }
            catch (Exception ex)
            {
                await ShowExceptionInteraction.Handle(ex);
                return;
            }

            if (result.IsSucceeded)
            {
                result.Addon?.Check();
                try
                {
                    await ShowConvertToLocalResultInteraction.Handle(Texts.ConvertToLocalSuccessMessage.FormatNoThrow(addonName));
                }
                catch (Exception)
                {
                    // The section view may already be gone: the converted
                    // local node replaced this one in the panel. The
                    // conversion itself has succeeded at this point.
                }
                return;
            }

            string? message = result.Status switch
            {
                WorkshopVpkAddon.ConvertToLocalStatus.Busy => Texts.ConvertToLocalFailedBusy,
                WorkshopVpkAddon.ConvertToLocalStatus.VpkFileMissing => Texts.ConvertToLocalFailedVpkMissing,
                WorkshopVpkAddon.ConvertToLocalStatus.AmbiguousVpkFile => Texts.ConvertToLocalFailedAmbiguous,
                WorkshopVpkAddon.ConvertToLocalStatus.TargetFileExists => Texts.ConvertToLocalFailedTargetExists,
                _ => null,
            };
            if (message is not null)
            {
                await ShowConversionBlockedInteraction.Handle((message, result.Status == WorkshopVpkAddon.ConvertToLocalStatus.Busy));
            }
            else if (result.Exception is { } exception)
            {
                await ShowExceptionInteraction.Handle(exception);
            }
        });
    }

    public new WorkshopVpkAddon? Addon => (WorkshopVpkAddon?)((AddonNodeViewModel)this).Addon;

    public override Type AddonType => typeof(WorkshopVpkAddon);

    public string ItemId
    {
        get => Addon?.PublishedFileId?.ToString() ?? "";
        set
        {
            if (!PublishedFileUtils.TryParsePublishedFileId(value, out var id))
            {
                throw new ArgumentException(Texts.InvalidPublishedFileIdMessage); 
            }

            var addon = Addon;
            if (addon == null)
            {
                return;
            }

            // Check first: a collection ID entered here must route to
            // the collection flow instead of becoming a single node
            // that downloads a preview image as a fake VPK (#4). The
            // ID is only assigned once it is known not to be a
            // collection (or detection failed; the check-time guard
            // still prevents a fake download then).
            _ = AssignItemIdAsync(addon, id);
        }
    }

    private CancellationTokenSource? _review;
    internal void CancelReview() => _review?.Cancel();
    public Interaction<WorkshopReview, WorkshopChoice> ReviewDependenciesInteraction { get; } = new();
    public bool HasUnverifiedDependencies => Addon is WorkshopVpkAddon { HasUnverifiedDependencies: true };
    public string UnverifiedDependenciesText => Addon?.DependenciesVerificationReason switch
    {
        WorkshopDependencyVerificationReason.VersionChanged => Texts.RequiredUnverifiedStale,
        WorkshopDependencyVerificationReason.Truncated => Texts.RequiredUnverifiedTruncated,
        _ => Texts.RequiredUnverifiedVersion
    };
    public ReactiveCommand<RxVoid, RxVoid> CheckDependenciesCommand { get; }

    private async System.Threading.Tasks.Task AssignItemIdAsync(WorkshopVpkAddon addon, ulong id, bool recheck = false)
    {
        _review?.Cancel();
        using var request = new CancellationTokenSource();
        _review = request;
        var parent = addon.Group;
        var original = addon.PublishedFileId;
        bool Current() => _review == request && addon.IsValid && Addon == addon
            && addon.Group == parent && original == addon.PublishedFileId;
        try
        {
            var result = await WorkshopReview.RunAsync(addon.Root, parent, id, addon, recheck,
                ReviewDependenciesInteraction, Current, request.Token);
            if (result.Choice == WorkshopChoice.Collection)
                await RouteToCollectionInteraction.Handle(id);
            else if (result.Choice == WorkshopChoice.Single)
                addon.PublishedFileId = id;
        }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested && Current()) await ShowExceptionInteraction.Handle(ex);
        }
        finally
        {
            if (_review == request)
            {
                _review = null;
                this.RaisePropertyChanged(nameof(ItemId));
            }
        }
    }

    public string DisplayItemId => _displayItemId.Value;

    public string WorkshopTagsString => _workshopTagsString.Value;

    // Hide the action throughout queueing, transfer and validation.
    public bool HasPendingDownload
    {
        get => _hasPendingDownload;
        private set => this.RaiseAndSetIfChanged(ref _hasPendingDownload, value);
    }

    public bool CanSaveRawArchive
    {
        get => _canSaveRawArchive;
        private set => this.RaiseAndSetIfChanged(ref _canSaveRawArchive, value);
    }

    public override bool IsNonVpkArchiveOnly => _isNonVpkArchiveOnly;

    public string SaveRawArchiveButtonText
    {
        get => _saveRawArchiveButtonText;
        private set => this.RaiseAndSetIfChanged(ref _saveRawArchiveButtonText, value);
    }

    public DownloadItemViewModel? DownloadItemViewModel
    {
        get => _downloadItemViewModel;
        private set => this.RaiseAndSetIfChanged(ref _downloadItemViewModel, value);
    }

    public PublishedFileDetails? PublishedFileDetails
    {
        get => _publishedFileDetails;
        private set => this.RaiseAndSetIfChanged(ref _publishedFileDetails, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> ApplyTagsFromWorkshopCommand { get; }

    public Interaction<Unit, bool> ConfirmRedownload { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> DownloadCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SaveRawArchiveCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> RemoveFromLibraryCommand { get; }

    public Interaction<(string SuggestedFileName, string Extension), string?> SaveRawArchiveFileInteraction { get; } = new();

    public Interaction<string, Unit> ShowSaveRawArchiveResultInteraction { get; } = new();

    internal Func<string, Task>? ShowResultAfterRemoval { get; set; }

    internal Func<Exception, Task>? ShowExceptionAfterRemoval { get; set; }

    private static async Task TryHandleInteractionAsync<TIn, TOut>(Interaction<TIn, TOut> interaction, TIn input)
    {
        try
        {
            await interaction.Handle(input);
        }
        catch (Exception ex) when (ex.GetType().Name.StartsWith("UnhandledInteractionException", StringComparison.Ordinal))
        {
            Log.Debug(ex, "Skipped interaction after view deactivation.");
        }
    }

    public ReactiveCommand<RxVoid, RxVoid> DeleteRedundantVpkFilesCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ConvertToLocalCommand { get; }

    public Interaction<string, bool> ConfirmConvertToLocalInteraction { get; } = new();

    public Interaction<string, Unit> ShowConvertToLocalResultInteraction { get; } = new();

    public Interaction<(string Reason, bool Busy), Unit> ShowConversionBlockedInteraction { get; } = new();

    public Interaction<Exception, Unit> ShowScanFailureInteraction { get; } = new();

    public Interaction<WorkshopVpkAddon.DeleteRedundantVpkFilesReport, bool> ConfirmDeleteRedundantVpkFilesInteraction { get; } = new();

    public Interaction<WorkshopVpkAddon.DeleteRedundantVpkFilesReport, Unit> ShowDeleteRedundantVpkFilesSuccessInteraction { get; } = new();

    public Interaction<Exception, Unit> ShowExceptionInteraction { get; } = new();

    // Raised when a manually entered ID turns out to be a collection;
    // the section view opens the collection window prefilled (#4 B).
    public Interaction<ulong, Unit> RouteToCollectionInteraction { get; } = new();

    public void OpenWorkshopPage()
    {
        if (Addon?.PublishedFileId is { } id)
        {
            Utils.OpenWorkshopPage(id);
        }
    }

    protected override void OnNewAddon(AddonNode addon0, CompositeDisposable disposables)
    {
        base.OnNewAddon(addon0, disposables);

        var addon = (WorkshopVpkAddon)addon0;
        addon.WhenAnyValue(x => x.HasUnverifiedDependencies, x => x.DependenciesVerificationReason)
            .Subscribe(_ =>
            {
                this.RaisePropertyChanged(nameof(HasUnverifiedDependencies));
                this.RaisePropertyChanged(nameof(UnverifiedDependenciesText));
            })
            .DisposeWith(disposables);
        addon.WhenAnyValue(x => x.PublishedFileId)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(ItemId)))
            .DisposeWith(disposables);

        void UpdateProblemDerivedState()
        {
            HasPendingDownload = addon.CanRequestUpdate();
            CanSaveRawArchive = addon.CanSaveRawArchive();
            string? format = addon.NonVpkArchiveFormat;
            SaveRawArchiveButtonText = string.IsNullOrWhiteSpace(format)
                ? Texts.SaveRawWorkshopFileAs
                : Texts.SaveAsArchiveFormat.FormatNoThrow(format);
            this.RaiseAndSetIfChanged(ref _isNonVpkArchiveOnly, addon.IsNonVpkArchiveOnly, nameof(IsNonVpkArchiveOnly));
        }
        addon.WhenAnyValue(x => x.DownloadCheckTask, x => x.SaveRawArchiveTask, x => x.DownloadItem, x => x.AvailableUpdateTimeUpdated, x => x.VpkFilePath)
            .Subscribe(_ => UpdateProblemDerivedState())
            .DisposeWith(disposables);
        // NOTE: Problems is a ReadOnlyObservableCollection, whose
        // CollectionChanged event is only accessible through the
        // INotifyCollectionChanged interface.
        Observable.FromEventPattern<NotifyCollectionChangedEventHandler, NotifyCollectionChangedEventArgs>(
                handler => ((INotifyCollectionChanged)addon.Problems).CollectionChanged += handler,
                handler => ((INotifyCollectionChanged)addon.Problems).CollectionChanged -= handler)
            .Subscribe(_ => UpdateProblemDerivedState())
            .DisposeWith(disposables);

        addon.WhenAnyValue(x => x.DownloadItem)
            .Subscribe(downloadItem =>
            {
                if (downloadItem == null)
                {
                    DownloadItemViewModel = null;
                }
                else
                {
                    DownloadItemViewModel = new(downloadItem);
                }
            })
            .DisposeWith(disposables);
    }

    protected override void OnNullAddon()
    {
        _review?.Cancel();
        base.OnNullAddon();

        this.RaisePropertyChanged(nameof(ItemId));
        DownloadItemViewModel = null;
        HasPendingDownload = false;
        CanSaveRawArchive = false;
        SaveRawArchiveButtonText = Texts.SaveRawWorkshopFileAs;
        this.RaiseAndSetIfChanged(ref _isNonVpkArchiveOnly, false, nameof(IsNonVpkArchiveOnly));
    }

    protected override void OnRefresh(CancellationToken cancellationToken)
    {
        base.OnRefresh(cancellationToken);

        var addon = Addon;
        var refreshId = CurrentRefreshId;

        async void RefreshPublishedFileDetails()
        {
            try
            {
                PublishedFileDetails = null;
                if (addon == null) return;

                var result = await addon.GetPublishedFileDetailsAllowCacheAsync(cancellationToken);
                if (refreshId == CurrentRefreshId && !cancellationToken.IsCancellationRequested)
                    PublishedFileDetails = result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not refresh Workshop item details.");
                if (refreshId != CurrentRefreshId || cancellationToken.IsCancellationRequested) return;
                try { await ShowExceptionInteraction.Handle(ex); }
                catch (Exception error) { Log.Error(error, "Could not show Workshop details error."); }
            }
        }

        RefreshPublishedFileDetails();
    }

    protected override void OnClearCaches()
    {
        base.OnClearCaches();

        PublishedFileDetails = null;
    }
}

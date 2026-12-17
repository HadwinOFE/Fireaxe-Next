using Avalonia;
using FireAxe.Resources;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;

namespace FireAxe.ViewModels;

public class WorkshopVpkAddonViewModel : VpkAddonViewModel
{
    private DownloadItemViewModel? _downloadItemViewModel = null;

    private PublishedFileDetails? _publishedFileDetails = null;

    private bool _hasPendingDownload = false;

    private static readonly IOptionalWorkshopMetadataSource s_optionalMetadataSource = new SteamWorkshopDownloaderMetadataSource();

    private OptionalWorkshopMetadata? _optionalMetadata = null;

    private CancellationTokenSource? _thirdPartyCts = null;

    private bool _isFetchingThirdPartyMetadata = false;

    private string _thirdPartyMetadataStatusText = "";

    private bool _isThirdPartySettingEnabled = false;

    private bool _hasOfficialInvalidProblem = false;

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

        _workshopTagsString = this.WhenAnyValue(x => x.PublishedFileDetails, x => x.OptionalMetadata)
            .Select(pair =>
            {
                var (details, optional) = pair;
                var tags = details?.Tags?.Where(tagObj => tagObj is not null).Select(tagObj => tagObj!.Tag);
                if (tags is not null)
                {
                    return string.Join(", ", tags);
                }
                return optional is { Tags.Count: > 0 } ? string.Join(", ", optional.Tags) : "";
            })
            .ToProperty(this, nameof(WorkshopTagsString));

        FetchThirdPartyMetadataCommand = ReactiveCommand.CreateFromTask(
            FetchThirdPartyMetadataAsync,
            this.WhenAnyValue(x => x.CanFetchThirdPartyMetadata));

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

    public DownloadItemViewModel? DownloadItemViewModel
    {
        get => _downloadItemViewModel;
        private set => this.RaiseAndSetIfChanged(ref _downloadItemViewModel, value);
    }

    public PublishedFileDetails? PublishedFileDetails
    {
        get => _publishedFileDetails;
        private set
        {
            var previous = _publishedFileDetails;
            this.RaiseAndSetIfChanged(ref _publishedFileDetails, value);
            if (!ReferenceEquals(previous, _publishedFileDetails))
            {
                RaiseOptionalMetadataDisplayChanged();
            }
        }
    }

    public OptionalWorkshopMetadata? OptionalMetadata
    {
        get => _optionalMetadata;
        private set
        {
            var previous = _optionalMetadata;
            this.RaiseAndSetIfChanged(ref _optionalMetadata, value);
            if (!ReferenceEquals(previous, _optionalMetadata))
            {
                RaiseOptionalMetadataDisplayChanged();
            }
        }
    }

    public bool IsThirdPartyMetadataVisible => _isThirdPartySettingEnabled && Addon?.PublishedFileId is not null;

    public bool CanFetchThirdPartyMetadata => IsThirdPartyMetadataVisible && !_isFetchingThirdPartyMetadata && !_hasOfficialInvalidProblem;

    public bool IsFetchingThirdPartyMetadata
    {
        get => _isFetchingThirdPartyMetadata;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isFetchingThirdPartyMetadata, value);
            this.RaisePropertyChanged(nameof(CanFetchThirdPartyMetadata));
        }
    }

    public string ThirdPartyMetadataStatusText
    {
        get => _thirdPartyMetadataStatusText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _thirdPartyMetadataStatusText, value ?? "");
            this.RaisePropertyChanged(nameof(HasThirdPartyMetadataStatus));
        }
    }

    public bool HasThirdPartyMetadataStatus => _thirdPartyMetadataStatusText.Length > 0;

    public bool IsShowingThirdPartyMetadata => _optionalMetadata is not null && _publishedFileDetails is null;

    public string DisplayWorkshopTitle => !string.IsNullOrEmpty(_publishedFileDetails?.Title)
        ? _publishedFileDetails.Title
        : _optionalMetadata?.Title ?? "";

    public string DisplayWorkshopDescription => !string.IsNullOrEmpty(_publishedFileDetails?.Description)
        ? _publishedFileDetails.Description
        : _optionalMetadata?.Description ?? "";

    public string DisplayWorkshopAuthor => _publishedFileDetails is null ? _optionalMetadata?.CreatorId ?? "" : "";

    public bool HasDisplayWorkshopAuthor => DisplayWorkshopAuthor.Length > 0;

    public ReactiveCommand<RxVoid, RxVoid> FetchThirdPartyMetadataCommand { get; }

    private void RaiseOptionalMetadataDisplayChanged()
    {
        this.RaisePropertyChanged(nameof(IsShowingThirdPartyMetadata));
        this.RaisePropertyChanged(nameof(DisplayWorkshopTitle));
        this.RaisePropertyChanged(nameof(DisplayWorkshopDescription));
        this.RaisePropertyChanged(nameof(DisplayWorkshopAuthor));
        this.RaisePropertyChanged(nameof(HasDisplayWorkshopAuthor));
    }

    private static AppSettings? TryGetAppSettings()
    {
        if (Application.Current is App app)
        {
            try
            {
                return app.Services.GetService<AppSettings>();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
        return null;
    }

    private async System.Threading.Tasks.Task FetchThirdPartyMetadataAsync()
    {
        var addon = Addon;
        if (addon?.PublishedFileId is not { } id) return;
        bool enabled = TryGetAppSettings()?.IsThirdPartyWorkshopMetadataEnabled == true;
        bool invalid = addon.Problems.OfType<InvalidPublishedFileIdProblem>().Any();
        var routes = addon.Root.ProxyGenerations;
        if (!enabled || invalid || routes is null) return;

        _thirdPartyCts?.Cancel();
        _thirdPartyCts?.Dispose();
        using var cts = new CancellationTokenSource();
        _thirdPartyCts = cts;
        IsFetchingThirdPartyMetadata = true;
        ThirdPartyMetadataStatusText = Texts.ThirdPartyWorkshopMetadataFetching;
        var parent = addon.Group;

        try
        {
            var result = await s_optionalMetadataSource.FetchDisplayMetadataAsync(
                id,
                isEnabled: true,
                officialConfirmedInvalidOrRestricted: false,
                routes,
                cts.Token);

            if (_thirdPartyCts != cts || Addon != addon || !addon.IsValid || addon.PublishedFileId != id || addon.Group != parent)
            {
                return;
            }

            switch (result.Status)
            {
                case OptionalMetadataFetchStatus.Succeeded when result.Metadata is { } meta:
                    OptionalMetadata = meta;
                    addon.TrySetOptionalDisplayPreviewSource(meta.ValidatedSteamPreviewUrl);
                    ThirdPartyMetadataStatusText = Texts.ThirdPartyWorkshopMetadataLoaded;
                    break;
                case OptionalMetadataFetchStatus.BypassBlocked:
                case OptionalMetadataFetchStatus.NotFoundOrRestricted:
                    ThirdPartyMetadataStatusText = Texts.ThirdPartyWorkshopMetadataUnavailable;
                    break;
                case OptionalMetadataFetchStatus.Cancelled:
                case OptionalMetadataFetchStatus.Disabled:
                    ThirdPartyMetadataStatusText = "";
                    break;
                default:
                    ThirdPartyMetadataStatusText = Texts.ThirdPartyWorkshopMetadataFailed.FormatNoThrow(
                        ProxyDraft.Explain(result.Error ?? NetworkError.Network, result.HttpStatus));
                    break;
            }
        }
        finally
        {
            if (_thirdPartyCts == cts)
            {
                _thirdPartyCts = null;
                IsFetchingThirdPartyMetadata = false;
            }
        }
    }

    public ReactiveCommand<RxVoid, RxVoid> ApplyTagsFromWorkshopCommand { get; }

    public Interaction<Unit, bool> ConfirmRedownload { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> DownloadCommand { get; }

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
        _thirdPartyCts?.Cancel();
        _thirdPartyCts?.Dispose();
        _thirdPartyCts = null;
        OptionalMetadata = null;
        ThirdPartyMetadataStatusText = "";

        if (TryGetAppSettings() is { } appSettings)
        {
            appSettings.WhenAnyValue(x => x.IsThirdPartyWorkshopMetadataEnabled)
                .Subscribe(enabled =>
                {
                    _isThirdPartySettingEnabled = enabled;
                    this.RaisePropertyChanged(nameof(IsThirdPartyMetadataVisible));
                    this.RaisePropertyChanged(nameof(CanFetchThirdPartyMetadata));
                })
                .DisposeWith(disposables);
        }
        else
        {
            _isThirdPartySettingEnabled = false;
            this.RaisePropertyChanged(nameof(IsThirdPartyMetadataVisible));
            this.RaisePropertyChanged(nameof(CanFetchThirdPartyMetadata));
        }

        addon.WhenAnyValue(x => x.PublishedFileId)
            .Subscribe(_ =>
            {
                this.RaisePropertyChanged(nameof(ItemId));
                OptionalMetadata = null;
                ThirdPartyMetadataStatusText = "";
                this.RaisePropertyChanged(nameof(IsThirdPartyMetadataVisible));
                this.RaisePropertyChanged(nameof(CanFetchThirdPartyMetadata));
            })
            .DisposeWith(disposables);

        void UpdateProblemDerivedState()
        {
            HasPendingDownload = addon.CanRequestUpdate();
            _hasOfficialInvalidProblem = addon.Problems.OfType<InvalidPublishedFileIdProblem>().Any();
            this.RaisePropertyChanged(nameof(CanFetchThirdPartyMetadata));
        }
        addon.WhenAnyValue(x => x.DownloadCheckTask, x => x.DownloadItem)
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

        Disposable.Create(() =>
        {
            
        }).DisposeWith(disposables);
    }

    protected override void OnNullAddon()
    {
        _review?.Cancel();
        _thirdPartyCts?.Cancel();
        _thirdPartyCts?.Dispose();
        _thirdPartyCts = null;
        base.OnNullAddon();

        this.RaisePropertyChanged(nameof(ItemId));
        DownloadItemViewModel = null;
        HasPendingDownload = false;
        OptionalMetadata = null;
        ThirdPartyMetadataStatusText = "";
        _hasOfficialInvalidProblem = false;
        this.RaisePropertyChanged(nameof(IsThirdPartyMetadataVisible));
        this.RaisePropertyChanged(nameof(CanFetchThirdPartyMetadata));
    }

    protected override void OnRefresh(CancellationToken cancellationToken)
    {
        base.OnRefresh(cancellationToken);

        var addon = Addon;
        var refreshId = CurrentRefreshId;

        async void RefreshPublishedFileDetails()
        {
            PublishedFileDetails = null;

            if (addon == null)
            {
                return;
            }

            try
            {
                var result = await addon.GetPublishedFileDetailsAllowCacheAsync(cancellationToken);
                if (refreshId != CurrentRefreshId)
                {
                    return;
                }
                PublishedFileDetails = result;
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        RefreshPublishedFileDetails();
    }

    protected override void OnClearCaches()
    {
        base.OnClearCaches();

        PublishedFileDetails = null;
        OptionalMetadata = null;
        ThirdPartyMetadataStatusText = "";
    }
}

using Avalonia.Media.Imaging;
using FireAxe.Resources;
using ReactiveUI;
using Reason = FireAxe.WorkshopDependencyVerificationReason;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reactive.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public enum WorkshopChoice { Cancel, Single, Collection, Apply, Retry, SingleDownload }

public sealed class WorkshopReview
{
    private int _attempt;
    public Guid SessionId { get; } = Guid.NewGuid();
    public int AttemptId => Volatile.Read(ref _attempt);
    public WorkshopDependencyProgressViewModel Progress { get; }

    internal WorkshopReview(AddonRoot root) => Progress = new(SessionId, root);

    public CancellationToken Cancellation { get; private init; }
    public Task<WorkshopChoice?> Ready { get; private set; } = null!;
    public WorkshopDependencyViewModel? Model { get; private set; }
    public Func<bool, CancellationToken, Task<WorkshopChoice?>>? ReloadAsync { get; internal set; }

    public static async Task<(WorkshopChoice Choice, WorkshopVpkAddon? Main)> RunAsync(
        AddonRoot root, AddonGroup? parent, ulong id, WorkshopVpkAddon? target, bool recheck,
        Interaction<WorkshopReview, WorkshopChoice> prompt, Func<bool> current, CancellationToken token)
    {
        bool Active() => !token.IsCancellationRequested && root.IsValid && parent is not { IsValid: false } && current();
        while (Active())
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var rootInvalid = root.RegisterInvalidHandler(request.Cancel);
            using var parentInvalid = parent?.RegisterInvalidHandler(request.Cancel);
            using var targetInvalid = target?.RegisterInvalidHandler(request.Cancel);
            var review = new WorkshopReview(root) { Cancellation = request.Token };
            using var progress = review.Progress;
            async Task<WorkshopChoice?> LoadAsync(bool isRetry, CancellationToken loadToken)
            {
                int attempt = Interlocked.Increment(ref review._attempt);
                progress.BeginAttempt(attempt);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, loadToken);
                try
                {
                    using var lease = root.ProxyGenerations!.Acquire();
                    var result = await WorkshopDependencies.ResolveAsync(id, lease.Http, root.SteamApiKey, linked.Token,
                        progress: progress, sessionId: review.SessionId, attemptId: attempt, metadataOptions: root.MetadataOptions(lease));
                    if (attempt != review.AttemptId || !Active() || linked.IsCancellationRequested) return WorkshopChoice.Cancel;
                    if (recheck && target?.PublishedFileId == id) target.RecordDependencyVerification(result.Items[0]);
                    if (result.Items[0].Details?.IsCollection == true) return WorkshopChoice.Collection;
                    review.Model = new WorkshopDependencyViewModel(result, root, parent, target, recheck, isRetry);
                    if (!recheck && !result.Incomplete && result.Items.Count == 1) return WorkshopChoice.Single;
                    return null;
                }
                catch (OperationCanceledException) { return WorkshopChoice.Cancel; }
            }

            review.ReloadAsync = LoadAsync;
            review.Ready = LoadAsync(false, CancellationToken.None);
            try
            {
                // Fast single-item lookups need no additional dialog.
                await Task.WhenAny(review.Ready, Task.Delay(600, request.Token));
                if (!Active() || request.IsCancellationRequested) break;
                WorkshopChoice? choice = review.Ready.IsCompleted ? await review.Ready : null;
                choice ??= await prompt.Handle(review);
                if (!Active() || request.IsCancellationRequested) break;
                if (choice == WorkshopChoice.Retry) continue;
                if (review.Model?.IsStale == true) return (WorkshopChoice.Cancel, null);
                if (choice == WorkshopChoice.Apply && review.Model is { } model)
                {
                    var main = model.Plan.Apply(model.GroupNew && model.CanGroup ? model.GroupName : null, model.Link);
                    if (main is null) continue; // Library changed while the dialog was open.
                    return (WorkshopChoice.Apply, main);
                }
                if (choice is WorkshopChoice.Single or WorkshopChoice.SingleDownload && review.Model is { } singleModel && singleModel.CanSingle)
                {
                    var main = singleModel.Plan.ApplySingle(choice == WorkshopChoice.SingleDownload
                        ? WorkshopSingleAddDownloadIntent.DownloadNow : singleModel.SingleIntent);
                    if (main is null) continue;
                    return (WorkshopChoice.Apply, main);
                }
                return (choice.Value, null);
            }
            finally { request.Cancel(); review.Model?.Dispose(); }
        }
        return (WorkshopChoice.Cancel, null);
    }
}

public sealed class WorkshopDependencyViewModel : ViewModelBase, IDisposable
{
    private readonly SemaphoreSlim _images = new(3);
    private readonly CancellationTokenSource _imageCancellation = new();
    private readonly Func<string, CancellationToken, Task<Bitmap>> _loadImage;
    private bool _disposed;
    private readonly AddonRoot _root;
    public WorkshopDependencyPlan Plan { get; }
    public WorkshopDependencyEntryRow[] Rows { get; }
    public bool Incomplete { get; }
    public bool HasUnverified { get; }
    public bool IsStale
    {
        get;
        internal set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShowFooterRetry));
        }
    }
    public bool ShowFooterRetry => IsStale || Incomplete && !HasUnverified;
    public WorkshopSingleAddDownloadIntent SingleIntent { get; }
    public bool ShowUnverifiedBanner => HasUnverified;
    public bool CanEnableAnonymous => !_root.UseSteamAnonymousWorkshopApi;
    public string PrimaryAction => CanEnableAnonymous ? Texts.MetadataEnableRetry : Texts.MetadataRetry;
    public string ErrorDetails => string.Join(Environment.NewLine, Rows.Select(row => row.Entry.Item)
        .Where(item => item.LookupStatus == WorkshopDependencyLookupStatus.Unverified || item.FailureKind != null)
        .GroupBy(item => (item.FailureKind, item.FailureReason, item.FailureStatus))
        .Select(group => $"{string.Join(", ", group.Select(item => item.Id))} — {Explain(group.Key.FailureKind)}"
            + (group.Key.FailureReason is { } reason ? $" {ProxyDraft.Explain(reason, group.Key.FailureStatus)}" : "")));

    public static string Explain(WorkshopMetadataFailureKind? kind) => kind switch
    {
        WorkshopMetadataFailureKind.LegacyResultNotFound => Texts.MetadataLegacyMissing,
        WorkshopMetadataFailureKind.SteamAnonymousFailed => Texts.MetadataAnonymousFailed,
        WorkshopMetadataFailureKind.ApiKeyRejected => Texts.SteamApiKeyTestRejected,
        WorkshopMetadataFailureKind.SteamApiTimeout => Texts.RequiredRetryFailedTimeout,
        WorkshopMetadataFailureKind.ThirdPartyFailed => Texts.MetadataThirdFailed,
        WorkshopMetadataFailureKind.AccessRestricted => Texts.MetadataRestricted,
        _ => Texts.MetadataPending
    };

    public void RefreshSources()
    {
        CanEnableThirdParty = !_root.UseThirdPartyWorkshopApi;
        this.RaisePropertyChanged(nameof(CanEnableAnonymous));
        this.RaisePropertyChanged(nameof(PrimaryAction));
    }

    public async Task<bool> TryAnonymousAndRetryAsync(Func<Task<bool>> confirm, Action enable, Func<Task> retry)
    {
        if (CanEnableAnonymous)
        {
            if (!await confirm()) return false;
            enable();
            _root.UseSteamAnonymousWorkshopApi = true;
            RefreshSources();
        }
        await retry();
        return true;
    }

    public bool CanEnableThirdParty { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? RetryErrorMessage { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool HasRetryError => !string.IsNullOrEmpty(RetryErrorMessage);
    public bool CanApply { get; }
    public bool CanSingle { get; }
    private readonly bool _recheck;
    public WorkshopDependencyEntryRow MainRow => Rows[0];
    public WorkshopDependencyEntryRow? CompactRow => IsCompactSingleItem ? MainRow : null;
    public bool IsCompactSingleItem => Rows.Length == 1;
    public bool IsMultiItem => Rows.Length > 1;
    public bool HasDependencies => IsMultiItem;
    public bool IsRecheck => _recheck;
    public bool IsMainDownloadable => MainRow.Entry.Item.Available;
    public bool IsMainPendingDetails => !IsMainDownloadable && MainRow.Entry.Item.CanAdd;
    public bool IsMainUnavailable => !MainRow.Entry.Item.CanAdd;
    public bool IsSingleDependenciesUnknown => IsCompactSingleItem && IsMainDownloadable && !MainRow.Entry.Item.Verified;
    public bool ShowCompactSinglePrimaryAction => IsCompactSingleItem && CanSingle;
    public bool ShowCompactSingleExplicitDownload => ShowCompactSinglePrimaryAction && IsMainDownloadable
        && MainRow.Entry.NeedsCheck && SingleIntent == WorkshopSingleAddDownloadIntent.AddOnly;
    public string SinglePrimaryActionText => IsMainPendingDetails ? Texts.RequiredSingleAddPending
        : !MainRow.Entry.NeedsCheck ? Texts.RequiredSingleLocateExisting
        : SingleIntent == WorkshopSingleAddDownloadIntent.DownloadNow ? Texts.RequiredSingleAddAndDownload : Texts.RequiredSingle;
    public string SingleExplicitDownloadText => Texts.RequiredSingleAddAndDownloadNow;
    public string CompactSingleDescription => IsSingleDependenciesUnknown
        ? (_recheck ? Texts.RequiredSingleUnknownRecheck : Texts.RequiredSingleUnknown)
        : IsCompactSingleItem && !Incomplete ? Texts.RequiredSingleVerified : Message;
    public string ViewTreeButtonText => IsCompactSingleItem ? Texts.DiscoveryViewDetails : Texts.DiscoveryViewTree;
    public bool HasVerificationReason => !string.IsNullOrEmpty(VerificationReasonText);
    public string? VerificationReasonText
    {
        get
        {
            var item = MainRow.Entry.Item;
            return item.VerificationReason switch
            {
                Reason.PageTimeout => Texts.RequiredPageTimeout,
                Reason.NetworkUnreachable when item.FailureReason is { } error =>
                    Texts.RequiredNetworkDetail.FormatNoThrow(ProxyDraft.Explain(error, item.FailureStatus)),
                Reason.NetworkUnreachable when item.FailureStatus is { } status =>
                    Texts.RequiredNetworkDetail.FormatNoThrow($"HTTP {(int)status}"),
                Reason.NetworkUnreachable => Texts.RequiredNetworkUnreachable,
                Reason.ChildCountMismatch => Texts.RequiredChildCountMismatch,
                Reason.PageUnparseable => Texts.RequiredPageUnparseable,
                Reason.FieldsMissing => Texts.RequiredFieldsMissing,
                Reason.Truncated => Texts.RequiredTruncated,
                _ => null
            };
        }
    }
    public bool HasDownloadableSelection => Rows.Any(row => row.Selected && row.Entry.NeedsCheck && row.Entry.Item.Available);
    public string ApplyButtonText => HasDownloadableSelection ? Texts.RequiredApply : Texts.RequiredApplyPending;
    public bool CanGroup => Rows.Any(row => row.Selected && row.Existing is null);
    public bool GroupNew { get; set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool Link { get; set; } = false;
    public string GroupName { get; set; }
    public string Message { get; }
    public string Summary
    {
        get
        {
            var selected = Rows.Where(row => row.Selected).ToArray();
            var readyDownload = selected.Where(row => row.Entry.NeedsCheck && row.Entry.Item.Available).ToArray();
            var pendingUnverified = selected.Where(row => row.Entry.NeedsCheck && !row.Entry.Item.Available).ToArray();
            if (pendingUnverified.Length > 0)
            {
                if (readyDownload.Length == 0)
                    return Texts.RequiredSummaryPendingOnly.FormatNoThrow(selected.Length, pendingUnverified.Length);
                string pendingSize = Utils.GetReadableBytes(readyDownload.Sum(row => (double)(row.Entry.Item.Details?.FileSize ?? 0)));
                if (readyDownload.Any(row => row.Entry.Item.Details?.FileSize is null)) pendingSize += " + ?";
                return Texts.RequiredSummaryPending.FormatNoThrow(selected.Length, readyDownload.Length, pendingUnverified.Length, pendingSize);
            }
            string size = Utils.GetReadableBytes(readyDownload.Sum(row => (double)(row.Entry.Item.Details?.FileSize ?? 0)));
            if (readyDownload.Any(row => row.Entry.Item.Details?.FileSize is null)) size += " + ?";
            return Texts.RequiredSummary.FormatNoThrow(selected.Length, readyDownload.Length, size);
        }
    }

    public WorkshopDependencyViewModel(WorkshopDependencies result, AddonRoot root, AddonGroup? parent, WorkshopVpkAddon? target, bool recheck, bool isRetry = false)
        : this(result, root, parent, target, recheck, null, isRetry) { }

    internal WorkshopDependencyViewModel(WorkshopDependencies result, AddonRoot root, AddonGroup? parent,
        WorkshopVpkAddon? target, bool recheck, Func<string, CancellationToken, Task<Bitmap>>? loader, bool isRetry = false)
    {
        _root = root;
        _recheck = recheck;
        SingleIntent = root.IsAutoDownloadOnCheck ? WorkshopSingleAddDownloadIntent.DownloadNow : WorkshopSingleAddDownloadIntent.AddOnly;
        _loadImage = loader ?? ((url, token) => PreviewLoader.RemoteAsync(_root, url, null, 96, token));
        Plan = new(result, root, parent, target);
        Incomplete = result.Incomplete;
        CanApply = Plan.Entries.Count > 1 && Plan.CanApplyMain;
        Rows = Plan.Entries.Select((entry, index) => new WorkshopDependencyEntryRow(entry, index == 0, CanApply, SelectionChanged, RequestImage)).ToArray();
        HasUnverified = Rows.Any(row => row.Entry.Item.LookupStatus == WorkshopDependencyLookupStatus.Unverified);
        CanEnableThirdParty = !root.UseThirdPartyWorkshopApi;
        RetryErrorMessage = isRetry && HasUnverified ? BuildRetryErrorMessage(result.Items) : null;
        CanSingle = !recheck && Plan.CanApplySingle;
        string title = Rows[0].Title;
        string name = Regex.Replace(title, @"[\s\-–_:\[(]*\bpart\s*\d+(?:\s*(?:/|of)\s*\d+)?[\s\])]*$", "", RegexOptions.IgnoreCase);
        GroupName = PublishedFileUtils.PrepareTitleForLocalName(string.IsNullOrWhiteSpace(name) ? title : name.Trim());
        Message = result.Truncated ? Texts.RequiredLimit
            : HasUnverified ? Texts.RequiredUnverifiedHint
            : Incomplete ? Texts.RequiredIncomplete
            : HasDependencies ? Texts.RequiredHint : Texts.RequiredNone;
    }

    private static string BuildRetryErrorMessage(IReadOnlyList<WorkshopDependency> items)
    {
        var unverified = items.Where(i => i.LookupStatus == WorkshopDependencyLookupStatus.Unverified).ToArray();
        if (unverified.Any(i => i.FailureStatus == HttpStatusCode.TooManyRequests))
            return Texts.RequiredRetryFailedRateLimited;
        if (unverified.Any(i => i.FailureReason == NetworkError.Timeout))
            return Texts.RequiredRetryFailedTimeout;
        if (unverified.Any(i => i.FailureReason is NetworkError.ProxyAuthentication or NetworkError.ProxyConnection))
            return Texts.RequiredRetryFailedProxy;
        if (unverified.FirstOrDefault(i => i.FailureStatus is not null) is { FailureStatus: { } code })
            return Texts.RequiredRetryFailedHttp.FormatNoThrow((int)code);
        return Texts.RequiredRetryStillUnverified;
    }

    public async Task<bool> TryEnableThirdPartyAndRetryAsync(
        Func<Task<bool>> confirmAsync,
        Action enableThirdPartySetting,
        Func<Task> retryAsync)
    {
        ArgumentNullException.ThrowIfNull(confirmAsync);
        ArgumentNullException.ThrowIfNull(enableThirdPartySetting);
        ArgumentNullException.ThrowIfNull(retryAsync);
        if (!await confirmAsync()) return false;
        enableThirdPartySetting();
        _root.UseThirdPartyWorkshopApi = true;
        CanEnableThirdParty = false;
        await retryAsync();
        return true;
    }

    private void SelectionChanged()
    {
        this.RaisePropertyChanged(nameof(Summary));
        this.RaisePropertyChanged(nameof(CanGroup));
        this.RaisePropertyChanged(nameof(HasDownloadableSelection));
        this.RaisePropertyChanged(nameof(ApplyButtonText));
        this.RaisePropertyChanged(nameof(SinglePrimaryActionText));
        this.RaisePropertyChanged(nameof(ShowCompactSingleExplicitDownload));
    }

    public void Select(bool value)
    {
        foreach (var row in Rows.Where(row => row.CanSelect)) row.Selected = value;
    }

    private void RequestImage(WorkshopDependencyEntryRow row)
    {
        if (_disposed || _imageCancellation.IsCancellationRequested ||
            row.Entry.Item.Details?.PreviewUrl is not { Length: > 0 } url) return;
        _ = LoadImageAsync(row, url, _imageCancellation.Token);
    }

    private async Task LoadImageAsync(WorkshopDependencyEntryRow row, string url, CancellationToken token)
    {
        try
        {
            await _images.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                var image = await _loadImage(url, token);
                if (token.IsCancellationRequested || _disposed) image.Dispose();
                else row.Image = image;
            }
            finally { _images.Release(); }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !_disposed) row.ImageError = PreviewLoader.Error(ex);
        }
    }

    public void CancelImages()
    {
        if (!_disposed) _imageCancellation.Cancel();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _imageCancellation.Cancel();
        _imageCancellation.Dispose();
        foreach (var row in Rows) row.DisposeImage();
        // Outstanding loaders still release the semaphore after cancellation.
    }

    public sealed class WorkshopDependencyEntryRow(WorkshopDependencyPlan.Entry entry, bool main, bool canApply, Action changed,
        Action<WorkshopDependencyEntryRow>? requestImage = null) : ViewModelBase
    {
        public WorkshopDependencyPlan.Entry Entry => entry;
        public string Title => entry.Item.DisplayTitle;
        public string Id => entry.Item.Id.ToString();
        public string Size => entry.Item.Details?.FileSize is { } size ? Utils.GetReadableBytes(size) : "?";
        public string? SizeTooltip => entry.Item.Details?.FileSize is null ? Texts.RequiredUnknownSizeTooltip : null;
        public bool CanSelect => !main && entry.Item.CanAdd && canApply;
        public bool Multiple => Matches.Count > 1;
        public IReadOnlyList<WorkshopVpkAddon> Matches => entry.Matches;
        public string? ImageError { get; set => this.RaiseAndSetIfChanged(ref field, value); }
        private bool _requested;
        private Bitmap? _image;
        public Bitmap? Image
        {
            get
            {
                if (!_requested)
                {
                    _requested = true;
                    requestImage?.Invoke(this);
                }
                return _image;
            }
            set => this.RaiseAndSetIfChanged(ref _image, value);
        }

        internal void DisposeImage()
        {
            _requested = true;
            _image?.Dispose();
            _image = null;
        }

        public WorkshopVpkAddon? Existing
        {
            get => entry.Existing;
            set
            {
                if (value is null || value == entry.Existing) return;
                entry.Existing = value;
                this.RaisePropertyChanged();
                this.RaisePropertyChanged(nameof(Status));
                changed();
            }
        }
        public bool Selected
        {
            get => entry.Selected;
            set
            {
                if (!CanSelect || entry.Selected == value) return;
                entry.Selected = value;
                this.RaisePropertyChanged();
                changed();
            }
        }

        public string Status
        {
            get
            {
                var parts = new List<string>();
                if (main) parts.Add(Texts.RequiredMain);
                if (!entry.Item.CanAdd)
                {
                    parts.Add(Texts.RequiredUnavailable);
                }
                else
                {
                    if (Existing is not { IsValid: true } node) parts.Add(Texts.RequiredNew);
                    else
                    {
                        parts.Add(node.DownloadItem is not null ? Texts.RequiredDownloading :
                            entry.NeedsCheck ? Texts.RequiredMissing :
                            node.Problems.OfType<AddonUpdateAvailableProblem>().Any() ? Texts.RequiredUpdate : Texts.RequiredInstalled);
                        if (!node.IsEnabledInHierarchy) parts.Add(Texts.RequiredDisabled);
                        if (!Multiple) parts.Add(node.NodePath);
                    }
                    if (!entry.Item.Available) parts.Add(Texts.RequiredDetailsUnverified);
                    else if (!entry.Item.Verified) parts.Add(Texts.RequiredUnknown);
                }
                if (entry.Converted) parts.Add(Texts.RequiredLocal);
                return string.Join(" · ", parts);
            }
        }
        public void OpenPage() => Utils.OpenWorkshopPage(entry.Item.Id);
    }
}

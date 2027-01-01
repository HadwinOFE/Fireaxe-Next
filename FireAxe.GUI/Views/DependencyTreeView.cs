using System.ComponentModel;
using AwAUI.Imaging;
using EntryRow = FireAxe.ViewModels.WorkshopDependencyViewModel.WorkshopDependencyEntryRow;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed record WorkshopResult(WorkshopVpkAddon? Main = null, ulong? Collection = null);

internal sealed partial class WorkshopDependencyWindow : ToolWindowContent
{
    private readonly LibrarySession _session;
    private readonly AddonGroup? _parent;
    private readonly WorkshopVpkAddon? _target;
    private readonly ulong? _original;
    private readonly ulong _id;
    private readonly bool _recheck;
    private readonly Action<WorkshopResult?> _close;
    private readonly IAppWindowRouter _router;
    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly ThumbnailCacheService _images = new();
    private Func<object?, Node>? _treeTemplate, _entryTemplate;
    private int _attempt;
    private bool _busy, _alternatives, _copied;
    private WorkshopDependencyStageStep? _history;
    private IDisposable? _copyTimer;
    private AddonRoot Library => _session.Library;
    internal WorkshopDependencyProgressViewModel Progress { get; }
    internal WorkshopDependencyViewModel? Model { get; private set; }
    internal bool Selecting { get; private set; }

    public WorkshopDependencyWindow(LibrarySession session, AppState state, IAppWindowRouter router, ulong id,
        AddonGroup? parent, WorkshopVpkAddon? target, bool recheck, Action<WorkshopResult?> close) : base(state)
    {
        _session = session;
        _parent = parent;
        _target = target;
        _original = target?.PublishedFileId;
        _recheck = recheck;
        _id = id;
        _close = close;
        _router = router;
        Progress = new(_sessionId, Library, Post);
    }

    protected override void OnMount()
    {
        base.OnMount();
        Progress.PropertyChanged += ProgressChanged;
        Retry();
    }

    private bool Current => !Disposed && Library.IsValid && _parent is not { IsValid: false } &&
        (_target == null || _target.IsValid && _target.PublishedFileId == _original && _target.Group == _parent);

    private void ProgressChanged(object? sender, PropertyChangedEventArgs e) => Refresh();
    private void Retry() => Run(LoadAsync);

    private async Task LoadAsync()
    {
        if (_busy || !Current) return;
        _busy = true;
        Selecting = _alternatives = false;
        ErrorText = null;
        _history = null;
        int attempt = ++_attempt;
        Progress.BeginAttempt(attempt);
        try
        {
            using var lease = Library.ProxyGenerations?.Acquire();
            var graph = await WorkshopDependencies.ResolveAsync(_id, lease?.Http ?? Library.HttpClient, Library.SteamApiKey,
                Lifetime, progress: Progress, sessionId: _sessionId, attemptId: attempt, metadataOptions: Library.MetadataOptions(lease));
            if (!Current || attempt != _attempt) return;
            Post(() => Present(graph, attempt));
        }
        catch (OperationCanceledException) when (Disposed) { }
        catch (Exception ex)
        {
            var failure = NetworkFailure.Classify(ex);
            Post(() =>
            {
                _busy = false;
                if (Model != null) { Model.IsStale = true; Selecting = true; }
                ErrorText = Texts.WorkshopNetworkHint.FormatNoThrow(ProxyDraft.Explain(failure.Reason, failure.Status));
                Refresh();
            });
        }
    }

    private void Present(WorkshopDependencies graph, int attempt)
    {
        if (!Current || attempt != _attempt) { _close(null); return; }
        Progress.Flush();
        _busy = false;
        if (graph.Items[0].Details?.IsCollection == true) { _close(new(Collection: _id)); return; }
        if (_recheck && _target?.PublishedFileId == _id)
        {
            _target.RecordDependencyVerification(graph.Items[0], graph.Truncated);
            Library.Save();
        }
        Model = new(graph, Library, _parent, _target, _recheck, attempt > 1);
        Selecting = true;
        Refresh();
    }

    internal void SelectPage(bool select)
    {
        if (_busy || Model == null) return;
        Selecting = select;
        _history = null;
        Refresh();
    }
    protected override void Escape()
    {
        if (_history != null) { _history = null; Refresh(); }
        else if (!Selecting && Model != null && !_busy) SelectPage(true);
        else _close(null);
    }

    internal void Commit(WorkshopChoice choice)
    {
        if (!Selecting || _busy || Model is not { IsStale: false } model || !Current) return;
        var main = choice switch
        {
            WorkshopChoice.Apply when model.CanApply => model.Plan.Apply(model.GroupNew && model.CanGroup ? model.GroupName : null, model.Link),
            WorkshopChoice.Single or WorkshopChoice.SingleDownload when model.CanSingle => model.Plan.ApplySingle(
                choice == WorkshopChoice.SingleDownload ? WorkshopSingleAddDownloadIntent.DownloadNow : model.SingleIntent),
            _ => null
        };
        if (main == null) { model.IsStale = true; Refresh(); return; }
        Library.Save();
        _close(new(main));
    }

    private async Task EnableAsync(bool anonymous)
    {
        var settings = _session.Settings;
        var dialogs = new AwAuiDialogService(Platform, _router, HostWindow);
        if (!await dialogs.ConfirmAsync(anonymous ? Texts.MetadataAnonymous : Texts.ThirdPartyWorkshopMetadata,
            anonymous ? Texts.MetadataConfirm : Texts.RequiredConfirmEnableThirdParty, ct: Lifetime) || !Current) return;
        settings.SaveWorkshopMetadata(anonymous || settings.IsSteamAnonymousWorkshopMetadataEnabled,
            !anonymous || settings.IsThirdPartyWorkshopMetadataEnabled, settings.WorkshopMetadataSourcePriority);
        _session.ApplySettings();
        State.NotifyChanged();
        await LoadAsync();
    }

    private async Task OpenKeyAsync()
    {
        await _router.ShowDialogAsync<bool>(new("settings-key", Texts.Settings, 660, 640, 520, 380, Library, HostWindow),
            _ => new SettingsWindowView(_session, State, () => _router.ActivateMain(), () => false, true, _router), Lifetime);
        if (Current) Model?.RefreshSources();
    }

    private async Task CopyAsync()
    {
        if (!await new AwAuiClipboardService(Platform).SetTextAsync(Progress.Diagnostics, Lifetime) || Disposed) return;
        _copied = true;
        _copyTimer?.Dispose();
        _copyTimer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(1500), () => { _copied = false; Refresh(); });
    }

    private Node Preview(string? url, int size, int radius = 10) =>
        new WorkshopPreview(_session, _images, url, size, radius) { Key = url ?? "" };

    private Node TreeRow(object? item)
    {
        var row = (WorkshopDependencyProgressRow)item!;
        var line = Box("fa-tool-row");
        line.AriaLabel = row.Accessible;
        if (row.ShowGuide) line.Children.Add(Box("fa-dependency-guide fa-depth-" + Math.Min(row.Depth, 9)));
        line.Children.Add(row.HasChildren ? Branch(row.ToggleLabel, row.IsExpanded, () => row.IsExpanded = !row.IsExpanded)
            : Box("fa-tree-space"));
        line.Children.Add(row.ShowWarning ? MissingPreview() : Preview(row.PreviewUrl, 44));
        line.Children.Add(DependencyCaption(row.Title, row.ShowCount ? row.ChildCount : 0, row.IsNotice ? null : row.StepSubtitle));
        var status = Box("fa-badge " + (row.IsActive ? "badge-accent" : row.IsResolved ? "status-on" :
            row.IsBlocked ? "status-blocked" : row.IsUnavailable ? "status-missing" : "status-off"));
        if (row.IsActive) status.Children.Add(Box("fa-spinner"));
        status.Children.Add(T(row.Status, ""));
        line.Children.Add(Tip(row.StatusTip, status));
        return line;
    }

    private Node Entry(object? value)
    {
        var row = (EntryRow)value!;
        bool multi = Model!.IsMultiItem;
        var item = Box("fa-entry-main");
        if (multi) item.Children.Add(new C.CheckBox
        {
            Class = "fa-entry-check", AriaLabel = row.Title, Disabled = !row.CanSelect, IsChecked = row.Selected,
            IsCheckedChanged = on => { row.Selected = on == true; Refresh(); }
        });
        item.Children.Add(Preview(row.Entry.Item.Details?.PreviewUrl, multi ? 52 : 56, multi ? 6 : 8));
        item.Children.Add(Box("fa-entry-caption fa-grow", Tip(row.Title, T(row.Title, "fa-tool-clipped fa-dependency-title")),
            T(row.Status, "fa-tool-muted fa-entry-status")));
        item.Children.Add(Box("fa-entry-meta", Tip(Texts.OpenWorkshopPage, ActionButton(row.Id, () => OpenPage(row.Entry.Item.Id))),
            Tip(row.SizeTooltip ?? row.Size, T(row.Size, "fa-tool-muted"))));
        var card = Box(multi ? "fa-tool-row fa-entry" : "fa-single-entry", item);
        if (row.Multiple)
            card.Children.Add(Box("fa-entry-choice", Combo(Texts.RequiredInstalled, row.Matches.Select(a => a.NodePath).ToArray(),
                Array.IndexOf(row.Matches.ToArray(), row.Existing), i => { row.Existing = row.Matches[i]; Refresh(); })));
        return card;
    }

    private Node Stage(WorkshopDependencyStageStep stage)
    {
        string tone = stage.IsFailed ? "failed" : stage.IsWarning ? "warning" : stage.IsCompleted ? "done" :
            stage.IsActive ? "active" : stage.IsSweptInactive ? "swept" : stage.IsInactiveDim ? "inactive" : "pending";
        static Div Connector(bool show, bool filled) =>
            Box("fa-stage-link" + (!show ? "" : filled ? " filled" : " visible"));
        var dot = Box("fa-stage-dot");
        if (stage.IsWarning) dot.Children.Add(Icons.Make(Icons.Warning, 18));
        else if (stage.IsCompleted || stage.IsFailed)
            dot.Children.Add(Icons.Make(stage.IsFailed ? Icons.Dismiss : Icons.Checkmark, 12, "var(--fa-text-on-accent)"));
        var track = Box("fa-stage-track", Connector(stage.ShowLeftConnector, stage.IsLeftConnectorFilled), dot,
            Connector(stage.ShowRightConnector, stage.IsRightConnectorFilled));
        var step = ActionButton(stage.Title, () => { _history = _history == stage ? null : stage; Refresh(); },
            stage.HasEvents, content: track);
        step.Class = "fa-stage " + tone + (stage.HasEvents ? " clickable" : "");
        step.Children.Add(T(stage.Title, "fa-stage-title"));
        step.Children.Add(T(stage.StateLabel, "fa-stage-state"));
        step.Key = stage.Stage;
        return Tip(stage.HoverTip, step);
    }

    private Node Discovery()
    {
        var p = Progress;
        var stages = Box("fa-stage-card");
        foreach (var stage in p.Stages) stages.Children.Add(Stage(stage));
        var page = Box("fa-tool-page", T(Texts.DiscoverySubtitle), stages, new C.ItemsRepeater
        {
            Class = "fa-tool-scroll fa-tool-list aw-items-repeater--plain", ItemHeight = 60, ItemsSource = p.Rows.ToArray(),
            ItemTemplate = _treeTemplate ??= TreeRow, ItemKey = static row => row!
        }, new C.ProgressBar { Maximum = 1, Value = p.ProcessedRatio, IsIndeterminate = State.Animations && _busy && p.ShowIndeterminateProgress },
            T(p.Counts + (p.HasBatch ? " · " + p.LayerBatch : "") + (p.IsDiscoveringMore ? " · " + Texts.DiscoveryMore : "")),
            Box("fa-inline", T(p.StageText, "fa-grow"), ActionButton(_copied ? Texts.LicenseCopied : Texts.DiscoveryCopyDiagnostics,
                () => Run(CopyAsync), p.HasLogs)));
        if (p.HasDroppedLogs) page.Children.Add(T(p.DroppedLogsText, "fa-tool-muted"));
        if (p.HasLogs)
        {
            var lines = _history?.History ?? p.LogLines;
            var log = Box("fa-tool-scroll fa-tool-log");
            foreach (var line in lines) log.Children.Add(T(line, "fa-tool-muted fa-log-line"));
            page.Children.Add(log);
        }
        return page;
    }

    private Div Selection(WorkshopDependencyViewModel model)
    {
        var page = Box("fa-tool-page");
        if (model.IsStale) page.Children.Add(T(Texts.RequiredStale, "fa-tool-warning"));
        if (model.ShowUnverifiedBanner)
        {
            var actions = Box("fa-wrap", ActionButton(model.PrimaryAction, () =>
            {
                if (model.CanEnableAnonymous) Run(() => EnableAsync(true)); else Retry();
            }, primary: true), ActionButton(Texts.MetadataAlternatives, () => { _alternatives = !_alternatives; Refresh(); }));
            if (_alternatives)
            {
                if (model.CanEnableAnonymous) actions.Children.Add(ActionButton(Texts.MetadataRetry, Retry));
                actions.Children.Add(ActionButton(Texts.RequiredOpenApiKeySettings, () => Run(OpenKeyAsync)));
                if (model.CanEnableThirdParty) actions.Children.Add(ActionButton(Texts.RequiredEnableThirdPartyAndRetry, () => Run(() => EnableAsync(false))));
                actions.Children.Add(ActionButton(Texts.MetadataErrors, () => Run(() => new AwAuiDialogService(Platform, _router, HostWindow)
                    .ShowMessageAsync(Texts.MetadataErrors, model.ErrorDetails, Lifetime))));
            }
            var warning = Box("fa-stack fa-grow", T(Texts.RequiredUnverifiedBannerTitle, "fa-dependency-title"),
                T(Texts.RequiredUnverifiedBannerBody), actions);
            if (model.HasRetryError) warning.Children.Add(T(model.RetryErrorMessage, "fa-retry-error"));
            page.Children.Add(Box("fa-unverified", Icons.Make(Icons.Warning, 18, "var(--fa-warning)"), warning));
        }
        page.Children.Add(T(model.IsCompactSingleItem ? model.CompactSingleDescription : model.Message));
        if (model.IsCompactSingleItem && model.HasVerificationReason) page.Children.Add(T(model.VerificationReasonText, "fa-tool-muted"));
        if (model.IsMultiItem)
        {
            var summary = Box("fa-inline", T(model.Summary, "fa-grow"));
            if (model.CanApply)
            {
                summary.Children.Add(ActionButton(Texts.RequiredSelectAll, () => { model.Select(true); Refresh(); }));
                summary.Children.Add(ActionButton(Texts.RequiredSelectNone, () => { model.Select(false); Refresh(); }));
            }
            page.Children.Add(summary);
            page.Children.Add(new C.ItemsRepeater
            {
                Class = "fa-tool-scroll fa-tool-list aw-items-repeater--plain",
                ItemHeight = model.Rows.Any(row => row.Multiple) ? 118 : 80,
                ItemsSource = model.Rows.ToArray(), ItemKey = static row => ((EntryRow)row!).Entry.Item.Id,
                ItemTemplate = _entryTemplate ??= Entry
            });
        }
        else page.Children.Add(Entry(model.MainRow));
        if (model.CanApply)
        {
            if (model.CanGroup)
                page.Children.Add(Box("fa-inline", Check(Texts.RequiredGroup, model.GroupNew, on => { model.GroupNew = on; Refresh(); }),
                    new Input { Class = "fa-tool-field", Value = model.GroupName, ReadOnly = !model.GroupNew, OnInput = e => model.GroupName = e.Value[..Math.Min(120, e.Value.Length)] }));
            page.Children.Add(Check(Texts.RequiredLink, model.Link, on => { model.Link = on; Refresh(); }));
        }
        return page;
    }

    protected override Node Build()
    {
        var footer = Box("fa-tool-footer");
        if (Selecting && Model is { } model)
        {
            footer.Children.Add(ActionButton(model.ViewTreeButtonText, () => SelectPage(false)));
            footer.Children.Add(Box("fa-grow"));
            if (model.ShowFooterRetry) footer.Children.Add(ActionButton(Texts.Retry, Retry));
            if (model.ShowCompactSingleExplicitDownload) footer.Children.Add(ActionButton(model.SingleExplicitDownloadText,
                () => Commit(WorkshopChoice.SingleDownload), !model.IsStale));
            if (model.CanSingle) footer.Children.Add(ActionButton(model.SinglePrimaryActionText, () => Commit(WorkshopChoice.Single),
                !model.IsStale, model.IsCompactSingleItem));
            if (model.CanApply) footer.Children.Add(ActionButton(model.ApplyButtonText, () => Commit(WorkshopChoice.Apply), !model.IsStale, true));
        }
        else if (!_busy && Model != null) footer.Children.Add(ActionButton(Texts.DiscoveryBackToSelection, () => SelectPage(true), primary: true));
        else if (!_busy) footer.Children.Add(ActionButton(Texts.Retry, Retry));
        footer.Children.Add(ActionButton(Texts.Cancel, () => _close(null)));
        var page = Box(State.Animations ? "fa-tool-page fa-discovery-fade" : "fa-tool-page",
            Selecting && Model != null ? Selection(Model) : Discovery());
        page.Key = Selecting;
        return WindowBody(ToolWindowHeader(Icons.DependencySearch, Texts.CheckRequiredItems, status: _busy ? Progress.Busy : null), page, footer);
    }

    protected override void Cleanup()
    {
        _copyTimer?.Dispose();
        Progress.PropertyChanged -= ProgressChanged;
        Progress.Dispose();
        _images.Dispose();
    }
}

internal sealed partial class WorkshopPreview(LibrarySession session, ThumbnailCacheService images, string? url, int size, int radius) : AwAUI.UI.Component
{
    private CancellationTokenSource? _load;
    private ImageSource? _source;
    protected override async void OnMount()
    {
        if (session.Library.ProxyGenerations is not { } routes || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        _load = new();
        var token = _load.Token;
        try
        {
            var bytes = await PreviewDownload.UseAsync(routes, uri, session.Profile.CacheDirectory,
                (path, ct) => images.LoadScaledPngAsync(path, 96, ct), token);
            if (!token.IsCancellationRequested && bytes != null)
            {
                _source = ImageSource.FromBytes(bytes, uri.AbsoluteUri);
                Invalidate();
            }
        }
        catch (Exception) { /* Missing/unsupported remote previews leave the branch icon visible. */ }
    }
    protected override Node Build() => new Div
    {
        Class = "fa-workshop-preview",
        Style = $"width: {size}px; height: {size}px; border-radius: {radius}px;",
        Children = { _source == null ? Icons.Make(Icons.DependencyBranch, size == 44 ? 18 : 22, "var(--fa-text-secondary)") :
            new Image { Source = _source, Width = size, Height = size, Style = "object-fit: cover;" } }
    };
    protected override void OnUnmount() { _load?.Cancel(); _load?.Dispose(); }
}

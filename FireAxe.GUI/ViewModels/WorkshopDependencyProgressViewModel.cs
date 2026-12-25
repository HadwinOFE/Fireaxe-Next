using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LogKind = FireAxe.WorkshopProgressLogKind;
using Stage = FireAxe.WorkshopDependencyStage;
using State = FireAxe.WorkshopDependencyNodeState;

namespace FireAxe.ViewModels;

public sealed class WorkshopDependencyProgressViewModel : ViewModelBase,
    IProgress<WorkshopDependencyProgressSnapshot>, IDisposable
{
    private readonly object _gate = new();
    private readonly Guid _session;
    private readonly Timer _timer;
    private readonly Action<Action> _post;
    private readonly AddonRoot? _root;
    private readonly Dictionary<ulong, bool> _expandedOverrides = [];
    private readonly HashSet<Stage> _failedStages = [];
    private Stage? _lastActiveStage;
    private long _lastFlushedLogId, _lastReportedLogId;
    private readonly HashSet<Stage> _visitedStages = [];
    private readonly Dictionary<(ulong?, ulong, bool), WorkshopDependencyProgressRow> _entries = [];
    private Stage[] _stagePipeline = BuildPipeline(WorkshopMetadataSourcePriority.OfficialThenAnonymousThenThirdParty);
    private Stage _lastApiStage = Stage.QueryingSteamApiPublic;
    private CancellationTokenSource _images = new();
    private WorkshopDependencyProgressSnapshot? _pending;
    private int _attempt;
    private long _sequence;
    private bool _scheduled, _terminal, _disposed, _reportedFailure;

    private static Stage[] BuildPipeline(WorkshopMetadataSourcePriority priority) => priority switch
    {
        WorkshopMetadataSourcePriority.ThirdPartyFirst =>
        [
            Stage.Starting,
            Stage.QueryingThirdParty,
            Stage.QueryingSteamApiKey,
            Stage.QueryingSteamApiPublic,
            Stage.QueryingSteamAnonymous,
            Stage.ReadingWorkshopPage
        ],
        WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp =>
        [
            Stage.Starting,
            Stage.QueryingSteamApiKey,
            Stage.QueryingSteamAnonymous,
            Stage.QueryingSteamApiPublic,
            Stage.QueryingThirdParty,
            Stage.ReadingWorkshopPage
        ],
        _ =>
        [
            Stage.Starting,
            Stage.QueryingSteamApiKey,
            Stage.QueryingSteamApiPublic,
            Stage.QueryingSteamAnonymous,
            Stage.QueryingThirdParty,
            Stage.ReadingWorkshopPage
        ]
    };

    public WorkshopDependencyProgressViewModel(Guid session, AddonRoot? root = null, Action<Action>? post = null)
    {
        _session = session;
        _root = root;
        _post = post ?? (action => Dispatcher.UIThread.Post(action));
        _timer = new Timer(_ => _post(Flush));
        RebuildStages();
    }

    private void RebuildStages()
    {
        _stagePipeline = BuildPipeline(_root?.WorkshopMetadataSourcePriority ?? WorkshopMetadataSourcePriority.OfficialThenAnonymousThenThirdParty);
        Stages.Clear();
        for (int i = 0; i < _stagePipeline.Length; i++)
            Stages.Add(new WorkshopDependencyStageStep(_stagePipeline[i], i > 0, i < _stagePipeline.Length - 1));
        UpdateStages();
    }

    public ObservableCollection<WorkshopDependencyStageStep> Stages { get; } = [];
    public ObservableCollection<WorkshopDependencyProgressRow> Rows { get; } = [];
    public WorkshopDependencyProgressSnapshot? Snapshot { get; private set; }
    public string Counts => Texts.DiscoveryCounts.FormatNoThrow(Snapshot?.DiscoveredCount ?? 0,
        Snapshot?.ProcessedCount ?? 0, Snapshot?.ActiveCount ?? 0, Snapshot?.WaitingCount ?? 0);
    public string Busy => Texts.DiscoveryBusy.FormatNoThrow(Snapshot?.ActiveCount ?? 0);
    public bool IsDiscoveringMore => Snapshot?.IsDiscoveringMore == true;
    public bool HasActiveItems => (Snapshot?.ActiveCount ?? 0) > 0;
    public bool ShowIndeterminateProgress => Snapshot is not { IsCompleted: true } and not { IsCancelled: true }
        && (Snapshot?.ProcessedCount ?? 0) == 0;
    public bool ShowDeterminateProgress => !ShowIndeterminateProgress;
    public ObservableCollection<string> LogLines { get; } = [];
    public bool HasLogs => LogLines.Count > 0;
    public int DroppedLogCount { get; private set; }
    public bool HasDroppedLogs => DroppedLogCount > 0;
    public string DroppedLogsText => Texts.DiscoveryLogTruncated.FormatNoThrow(DroppedLogCount);

    private static string FormatLog(WorkshopProgressLogEntry entry) => entry.Kind switch
    {
        LogKind.ConnectingSteam3 => Texts.DiscoveryLogConnectingSteam3,
        LogKind.ReusingSteam3Session => Texts.DiscoveryLogReusingSteam3Session,
        LogKind.WaitingSharedSteam3Query => Texts.DiscoveryLogWaitingSharedSteam3Query.FormatNoThrow(entry.Count),
        LogKind.ConnectedLoggingOn => Texts.DiscoveryLogConnectedLoggingOn,
        LogKind.AnonymousLogonSucceeded => Texts.DiscoveryLogAnonymousLogonSucceeded,
        LogKind.AnonymousLogonFailed => string.IsNullOrEmpty(entry.Code)
            ? Texts.DiscoveryLogAnonymousLogonFailedGeneric : Texts.DiscoveryLogAnonymousLogonFailed.FormatNoThrow(entry.Code),
        LogKind.QueryingSteam3Items => Texts.DiscoveryLogQueryingSteam3Items.FormatNoThrow(entry.Count),
        LogKind.Steam3ReturnedItems => Texts.DiscoveryLogSteam3ReturnedItems.FormatNoThrow(entry.Count),
        LogKind.Steam3Disconnected => Texts.DiscoveryLogSteam3Disconnected,
        LogKind.Steam3RetryingOnce => Texts.DiscoveryLogSteam3RetryingOnce,
        LogKind.Steam3Cooldown => Texts.DiscoveryLogSteam3Cooldown,
        LogKind.Steam3CircuitBreakerActive => Texts.DiscoveryLogSteam3CircuitBreakerActive,
        _ => string.Empty
    };

    public double ProcessedRatio => Snapshot is { DiscoveredCount: > 0 } s
        ? Math.Clamp((double)s.ProcessedCount / s.DiscoveredCount, 0d, 1d) : 0d;
    public double ActiveEndRatio => Snapshot is { DiscoveredCount: > 0 } s
        ? Math.Clamp((double)(s.ProcessedCount + s.ActiveCount) / s.DiscoveredCount, 0d, 1d) : 0d;
    private GridLength Segment(int count) => new((double)count / Math.Max(1, Snapshot?.DiscoveredCount ?? 0), GridUnitType.Star);
    public GridLength Processed => Segment(Snapshot?.ProcessedCount ?? 0);
    public GridLength Active => Segment(Snapshot?.ActiveCount ?? 0);
    public GridLength Waiting => Segment((Snapshot?.WaitingCount ?? 1) + (Snapshot?.CancelledCount ?? 0));
    public string StageText => Snapshot?.Stage switch
    {
        Stage.QueryingThirdParty => Texts.DiscoveryQueryingThirdParty,
        Stage.QueryingSteamAnonymous => Texts.DiscoveryQueryingSteamAnonymous,
        Stage.QueryingSteamApiKey => Texts.DiscoveryQueryingSteamApiKey,
        Stage.QueryingSteamApiPublic => Texts.DiscoveryQueryingSteamApiPublic,
        Stage.QueryingSteamApi => Texts.DiscoveryQueryingSteamApi,
        Stage.ReadingWorkshopPage => Texts.DiscoveryReadingWorkshopPage,
        Stage.WaitingRetry => Texts.DiscoveryWaitingRetry,
        Stage.Finalizing => Texts.DiscoveryFinalizing,
        Stage.Completed => Texts.DiscoveryCompleted,
        Stage.Cancelled => Texts.DiscoveryCancelled,
        _ => Texts.DiscoveryStarting
    };

    public void BeginAttempt(int attempt)
    {
        lock (_gate)
        {
            if (_disposed || attempt <= _attempt) return;
            _attempt = attempt;
            _sequence = -1;
            _terminal = _reportedFailure = false;
            _pending = null;
            _visitedStages.Clear();
            _failedStages.Clear();
            _lastActiveStage = null;
            _lastFlushedLogId = _lastReportedLogId = 0;
            _scheduled = false;
            _lastApiStage = Stage.QueryingSteamApiPublic;
        }
        LogLines.Clear();
        DroppedLogCount = 0;
        ClearRows();
        _images = new();
        Snapshot = null;
        RebuildStages();
        this.RaisePropertyChanged(string.Empty);
    }

    private Stage NormalizeStage(Stage stage) => stage switch
    {
        Stage.WaitingRetry => _lastApiStage,
        Stage.QueryingSteamApi => Stage.QueryingSteamApiPublic,
        Stage.Finalizing or Stage.Completed => stage,
        _ => stage
    };

    public void Report(WorkshopDependencyProgressSnapshot value)
    {
        lock (_gate)
        {
            if (_disposed || _terminal || value.SessionId != _session ||
                value.AttemptId != _attempt || value.Sequence <= _sequence) return;
            _sequence = value.Sequence;
            _pending = value;
            if (value.Stage is Stage.QueryingSteamApiKey or Stage.QueryingSteamApiPublic)
                _lastApiStage = value.Stage;
            else if (value.Stage == Stage.QueryingSteamApi)
                _lastApiStage = Stage.QueryingSteamApiPublic;
            var normalized = NormalizeStage(value.Stage);
            if (normalized is not (Stage.Finalizing or Stage.Completed or Stage.Cancelled))
            {
                _visitedStages.Add(normalized);
                _lastActiveStage = normalized;
            }
            if (value.FailedStages is { } failed) _failedStages.UnionWith(failed);
            _terminal = value.IsCompleted || value.IsCancelled;
            bool failure = !_reportedFailure && value.Nodes.Any(n =>
                n.Id == value.RootId && (n.FailureReason != null || n.State == State.Unavailable));
            _reportedFailure |= failure;
            long newest = value.Logs is { Count: > 0 } logs ? logs.Max(entry => entry.Id) : 0;
            bool newLog = newest > _lastReportedLogId;
            if (newLog) _lastReportedLogId = newest;
            if (!_terminal && !failure && !newLog)
            {
                if (!_scheduled) _timer.Change(70, Timeout.Infinite);
                _scheduled = true;
                return;
            }
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        _post(Flush);
    }

    // Called on the UI thread, including just before showing a slow review.
    public void Flush()
    {
        lock (_gate)
        {
            _scheduled = false;
            if (_disposed || _pending is null) return;
            Snapshot = _pending;
            _pending = null;
        }
        DroppedLogCount = Snapshot.DroppedLogCount;
        if (Snapshot.Logs is { } logs)
        {
            foreach (var entry in logs.Where(e => e.Id > _lastFlushedLogId).OrderBy(e => e.Id))
            {
                if (LogLines.Count == 100) LogLines.RemoveAt(0);
                LogLines.Add(FormatLog(entry));
                _lastFlushedLogId = entry.Id;
            }
        }
        Project();
        UpdateStages();
        this.RaisePropertyChanged(string.Empty);
    }

    private WorkshopDependencyStageStepState InactiveState(Stage stage, bool passedOrFinished)
    {
        if (stage == Stage.QueryingSteamApiKey && string.IsNullOrWhiteSpace(_root?.SteamApiKey))
            return WorkshopDependencyStageStepState.NotConfigured;
        if (stage == Stage.QueryingSteamAnonymous && _root?.UseSteamAnonymousWorkshopApi != true)
            return WorkshopDependencyStageStepState.Disabled;
        if (stage == Stage.QueryingThirdParty && _root?.UseThirdPartyWorkshopApi != true)
            return WorkshopDependencyStageStepState.Disabled;
        return passedOrFinished ? WorkshopDependencyStageStepState.Skipped : WorkshopDependencyStageStepState.Pending;
    }

    private void UpdateStages()
    {
        HashSet<Stage> visited, failed;
        Stage? current;
        lock (_gate)
        {
            visited = [.. _visitedStages];
            failed = [.. _failedStages];
            current = Snapshot?.Stage switch
            {
                Stage.Cancelled => _lastActiveStage,
                { } stage => NormalizeStage(stage),
                null => null
            };
        }
        bool finished = Snapshot?.IsCompleted == true || current == Stage.Finalizing;
        bool cancelled = Snapshot?.IsCancelled == true;
        int currentIndex = current is { } c ? Array.IndexOf(_stagePipeline, c) : -1;
        int frontierIndex = finished || cancelled
            ? Array.FindLastIndex(_stagePipeline, s => visited.Contains(s) || failed.Contains(s))
            : currentIndex;

        for (int i = 0; i < Stages.Count; i++)
        {
            var step = Stages[i];
            var state = step.Stage == current && !finished && !cancelled ? WorkshopDependencyStageStepState.Active
                : failed.Contains(step.Stage) ? WorkshopDependencyStageStepState.Failed
                : visited.Contains(step.Stage) ? (cancelled && step.Stage == current
                    ? WorkshopDependencyStageStepState.Pending : WorkshopDependencyStageStepState.Completed)
                : InactiveState(step.Stage, finished || cancelled || currentIndex > i);
            step.SetState(state, i <= frontierIndex);
            step.SetConnectors(i > 0 && step.IsPassed, i < Stages.Count - 1 && i < frontierIndex);
        }
    }

    private void SetExpanded(ulong id, bool expanded)
    {
        if (_disposed) return;
        _expandedOverrides[id] = expanded;
        Project();
    }

    private void Project()
    {
        if (Snapshot is null) return;
        var nodes = Snapshot.Nodes.ToDictionary(n => n.Id);
        var path = new HashSet<ulong>();
        // A back edge can also join sibling branches. Classify it even when a branch is collapsed.
        var visited = new HashSet<ulong>();
        var backEdges = new HashSet<(ulong, ulong)>();
        void FindCycles(ulong id)
        {
            if (!visited.Add(id)) return;
            path.Add(id);
            foreach (var child in nodes[id].ChildIds)
            {
                if (path.Contains(child)) backEdges.Add((id, child));
                else FindCycles(child);
            }
            path.Remove(id);
        }
        FindCycles(Snapshot.RootId);
        var existing = Rows.ToHashSet();
        int index = 0, entrances = 0;
        void Visit(ulong? parent, ulong id, bool last, bool[] ancestors, bool notice = false)
        {
            var node = nodes[id];
            bool cycle = !notice && parent is { } from && (path.Contains(id) ||
                (node.ParentIds.FirstOrDefault() != from && backEdges.Contains((from, id))));
            bool shared = !notice && !cycle && parent.HasValue && node.ParentIds.FirstOrDefault() != parent;
            bool branch = !notice && !cycle && !shared && (node.ChildIds.Count > 0 || node.HasTruncatedChildren);
            var key = (parent, id, notice);
            if (!_entries.TryGetValue(key, out var row) || row.IsCycle != cycle)
                _entries[key] = row = new(id, cycle, shared, notice, entrances++ < 8, LoadVisibleAsync, SetExpanded);
            bool expanded = _expandedOverrides.TryGetValue(id, out bool overridden) ? overridden : node.Depth == 0;
            row.Update(node, last, ancestors, branch, expanded);
            if (index == Rows.Count || Rows[index] != row)
            {
                if (existing.Contains(row))
                    while (Rows[index] != row) Rows.RemoveAt(index);
                else Rows.Insert(index, row);
            }
            index++;
            if (!branch || !row.IsExpanded) return;
            path.Add(id);
            bool[] next = parent.HasValue ? [.. ancestors, !last] : [];
            foreach (var child in node.ChildIds)
                Visit(id, child, child == node.ChildIds[^1] && !node.HasTruncatedChildren, next);
            if (node.HasTruncatedChildren) Visit(id, id, true, next, true);
            path.Remove(id);
        }
        Visit(null, Snapshot.RootId, true, []);
        while (Rows.Count > index) Rows.RemoveAt(Rows.Count - 1);
    }

    private async Task LoadVisibleAsync(WorkshopDependencyProgressRow row)
    {
        if (_disposed || _root is null || row.Requested || row.IsReference ||
            !Uri.TryCreate(row.PreviewUrl, UriKind.Absolute, out var uri)) return;
        row.Requested = true;
        var token = _images.Token;
        try
        {
            var image = await PreviewLoader.LoadCachedAsync(_root, $"url|{PreviewFiles.Hash(uri.AbsoluteUri)}|96", token);
            if (token.IsCancellationRequested) image?.Dispose();
            else row.Image = image;
        }
        catch (Exception) { /* A missing or unreadable cached preview leaves the placeholder. */ }
    }

    private void ClearRows()
    {
        _images.Cancel();
        _images.Dispose();
        foreach (var row in _entries.Values) row.CachedImage?.Dispose();
        _entries.Clear();
        _expandedOverrides.Clear();
        Rows.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pending = null;
            _timer.Dispose();
        }
        ClearRows();
    }
}

public sealed class WorkshopDependencyProgressRow(ulong id, bool cycle, bool shared, bool notice, bool animate,
    Func<WorkshopDependencyProgressRow, Task> loadVisible, Action<ulong, bool> setExpanded) : ViewModelBase
{
    public ulong Id => id;
    public bool IsCycle => cycle;
    public bool IsShared => shared;
    public bool IsNotice => notice;
    public bool IsReference => cycle || shared || notice;
    public bool Animate { get; internal set; } = animate;
    public int Depth { get; private set; }
    public bool IsLastSibling { get; private set; }
    public bool[] AncestorHasMore { get; private set; } = [];
    public bool HasChildren { get; private set; }
    private bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (HasChildren && value != _expanded) setExpanded(id, value);
        }
    }
    public string ToggleLabel => IsExpanded ? Texts.DiscoveryCollapse : Texts.DiscoveryExpand;
    public Thickness IndentMargin => new(Depth * 22, 0, 0, 0);
    public bool ShowGuide => Depth > 0;
    public int ChildCount => HasChildren ? _node?.ChildIds.Count ?? 0 : 0;
    public bool ShowCount => ChildCount > 0;
    public bool IsResolved => !IsReference && _node?.State == State.Resolved;
    public bool IsActive => !IsReference && _node?.State is State.Querying or State.ResolvingDependencies;
    public bool IsBlocked => notice || (!IsReference && _node?.State == State.Unverified);
    public bool IsUnavailable => !IsReference && _node?.State == State.Unavailable;
    public bool IsMuted => !IsResolved && !IsActive && !IsBlocked && !IsUnavailable;
    public bool ShowWarning => IsBlocked || IsUnavailable;
    public string StatusTip => notice ? Texts.RequiredLimit : Failure ?? Status;
    public string Title { get; private set; } = "";
    public string Status { get; private set; } = "";
    public string StepSubtitle { get; private set; } = "";
    public string? Failure => _node?.FailureReason is { } reason
        ? ProxyDraft.Explain(reason, _node.FailureStatus)
        : _node?.FailureStatus is { } code ? $"HTTP {(int)code}" : null;
    public string Accessible => $"{Title} {Id} {Status} {Failure}";
    public string? PreviewUrl { get; private set; }
    internal bool Requested { get; set; }
    internal Bitmap? CachedImage;
    // Avalonia reads this binding only for realized rows, including when a late URL arrives.
    public Bitmap? Image
    {
        get
        {
            if (!Requested && PreviewUrl is not null) _ = loadVisible(this);
            return CachedImage;
        }
        internal set => this.RaiseAndSetIfChanged(ref CachedImage, value);
    }

    private WorkshopDependencyNodeProgress? _node;

    internal void Update(WorkshopDependencyNodeProgress node, bool last, bool[] ancestors, bool branch, bool expanded)
    {
        if (ReferenceEquals(_node, node) && IsLastSibling == last && IsExpanded == (branch && expanded)
            && AncestorHasMore.SequenceEqual(ancestors)) return;
        _node = node;
        Depth = notice ? node.Depth + 1 : cycle || shared ? ancestors.Length + 1 : node.Depth;
        IsLastSibling = last;
        AncestorHasMore = ancestors;
        HasChildren = branch;
        _expanded = branch && expanded;
        PreviewUrl = node.PreviewUrl;
        Title = notice ? Texts.DiscoveryLimit : node.Title ?? Id.ToString();
        Status = notice ? Texts.Warning : cycle ? Texts.DiscoveryCycle : shared ? Texts.DiscoveryShared :
            node.State switch
            {
                State.Discovered => Texts.DiscoveryDiscovered,
                State.Queued => Texts.DiscoveryQueued,
                State.Querying => Texts.DiscoveryQuerying,
                State.ResolvingDependencies => Texts.DiscoveryResolvingDependencies,
                State.Resolved => Texts.DiscoveryResolved,
                State.Unverified => Texts.DiscoveryUnverified,
                State.Unavailable => Texts.DiscoveryUnavailable,
                _ => Texts.DiscoveryCancelled
            };
        StepSubtitle = IsNotice ? ""
            : IsActive ? $"{Id} · {Status}"
            : HasChildren && IsResolved ? $"{Id} · {Texts.DiscoveryChildrenCount.FormatNoThrow(ChildCount)}"
            : Id.ToString();
        this.RaisePropertyChanged(string.Empty);
    }
}

public enum WorkshopDependencyStageStepState
{
    Pending,
    Active,
    Completed,
    NotConfigured,
    Disabled,
    Skipped,
    Failed
}

public sealed class WorkshopDependencyStageStep(Stage stage, bool showLeftConnector, bool showRightConnector) : ViewModelBase
{
    public Stage Stage => stage;
    public bool ShowLeftConnector => showLeftConnector;
    public bool ShowRightConnector => showRightConnector;
    public bool IsLeftConnectorFilled { get; private set; }
    public bool IsRightConnectorFilled { get; private set; }
    public string Title => stage switch
    {
        Stage.Starting => Texts.DiscoveryStageInit,
        Stage.QueryingSteamApiKey => Texts.DiscoveryStageSteamApiKey,
        Stage.QueryingSteamApiPublic => Texts.DiscoveryStageSteamApiPublic,
        Stage.QueryingSteamApi => Texts.DiscoveryStageSteamApi,
        Stage.QueryingSteamAnonymous => Texts.DiscoveryStageAnonymous,
        Stage.QueryingThirdParty => Texts.DiscoveryStageThirdParty,
        Stage.ReadingWorkshopPage => Texts.DiscoveryStagePage,
        Stage.Finalizing => Texts.DiscoveryStageFinalize,
        _ => stage.ToString()
    };

    public WorkshopDependencyStageStepState State { get; private set; } = WorkshopDependencyStageStepState.Pending;
    public bool IsPassed { get; private set; }
    public bool IsFailed => State == WorkshopDependencyStageStepState.Failed;
    public bool IsSweptInactive => IsPassed && IsInactiveDim;
    public bool IsWaitingInactive => !IsPassed && (IsNotConfigured || IsDisabled);
    public bool IsPending => State == WorkshopDependencyStageStepState.Pending;
    public bool IsActive => State == WorkshopDependencyStageStepState.Active;
    public bool IsCompleted => State == WorkshopDependencyStageStepState.Completed;
    public bool IsNotConfigured => State == WorkshopDependencyStageStepState.NotConfigured;
    public bool IsDisabled => State == WorkshopDependencyStageStepState.Disabled;
    public bool IsSkipped => State == WorkshopDependencyStageStepState.Skipped;
    public bool IsInactiveDim => IsNotConfigured || IsDisabled || IsSkipped;
    public string StateLabel => State switch
    {
        WorkshopDependencyStageStepState.Failed => Texts.DiscoveryStateFailed,
        WorkshopDependencyStageStepState.Active => Texts.DiscoveryStateActive,
        WorkshopDependencyStageStepState.Completed => Texts.DiscoveryStateDone,
        WorkshopDependencyStageStepState.NotConfigured => Texts.DiscoveryStateNotConfigured,
        WorkshopDependencyStageStepState.Disabled => Texts.DiscoveryStateDisabled,
        WorkshopDependencyStageStepState.Skipped => Texts.DiscoveryStateSkipped,
        _ => Texts.DiscoveryStatePending
    };

    internal void SetState(WorkshopDependencyStageStepState state, bool reached)
    {
        bool passed = reached || state is WorkshopDependencyStageStepState.Active
            or WorkshopDependencyStageStepState.Completed or WorkshopDependencyStageStepState.Failed;
        if (State == state && IsPassed == passed) return;
        State = state;
        IsPassed = passed;
        this.RaisePropertyChanged(string.Empty);
    }

    internal void SetConnectors(bool leftFilled, bool rightFilled)
    {
        if (IsLeftConnectorFilled != leftFilled)
        {
            IsLeftConnectorFilled = leftFilled;
            this.RaisePropertyChanged(nameof(IsLeftConnectorFilled));
        }
        if (IsRightConnectorFilled != rightFilled)
        {
            IsRightConnectorFilled = rightFilled;
            this.RaisePropertyChanged(nameof(IsRightConnectorFilled));
        }
    }
}

using System.Net;
using State = FireAxe.WorkshopDependencyNodeState;
using Stage = FireAxe.WorkshopDependencyStage;

namespace FireAxe;

public enum WorkshopProviderOutcomeKind { Succeeded, Partial, Unverified, Skipped, CoolingDown, Failed, Restricted, Cancelled }
public enum WorkshopProviderSkipReason { None, NotConfigured, Disabled, AlreadyComplete, SessionAffinity, CoolingDown }
public sealed record WorkshopProgressSourceConfig(WorkshopMetadataSourcePriority Priority, bool HasApiKey, bool UseAnonymous, bool UseThirdParty);

public sealed record WorkshopProviderEvent(long EventId, Guid SessionId, int AttemptId, Stage Stage, int Depth, int BatchId,
    WorkshopProviderOutcomeKind Outcome, WorkshopProviderSkipReason SkipReason, int RequestedCount, int CompletedCount,
    int PartialCount, int FailedCount, int UnverifiedCount, int RestrictedCount, IReadOnlyList<ulong> AffectedIds,
    long ElapsedMs, NetworkError? Error = null, HttpStatusCode? HttpStatus = null, string? SteamResultCode = null,
    int? RetryAfterSeconds = null, Stage? FallbackStage = null, bool IsRetry = false)
{
    public string? SteamResultCode { get; } = SteamResultCode is not null &&
        Enum.IsDefined(typeof(SteamKit2.EResult), SteamResultCode) ? SteamResultCode : null;
}

public enum WorkshopProgressLogKind
{
    ConnectingSteam3, ReusingSteam3Session, WaitingSharedSteam3Query, ConnectedLoggingOn,
    AnonymousLogonSucceeded, AnonymousLogonFailed, QueryingSteam3Items, Steam3ReturnedItems,
    Steam3Disconnected, Steam3RetryingOnce, Steam3Cooldown, Steam3CircuitBreakerActive
}

public delegate void WorkshopProgressLogHandler(WorkshopProgressLogKind kind, int count = 0, string? code = null);

public sealed record WorkshopProgressLogEntry(long Id, WorkshopProgressLogKind Kind, int Count = 0, string? Code = null);

public enum WorkshopDependencyNodeState
{
    Discovered, Queued, Querying, ResolvingDependencies, Resolved, Unverified, Unavailable, Cancelled
}

public enum WorkshopDependencyStage
{
    Starting, QueryingSteamApi, QueryingSteamApiKey, QueryingSteamApiPublic,
    QueryingSteamAnonymous, QueryingThirdParty, ReadingWorkshopPage,
    WaitingRetry, Finalizing, Completed, Cancelled
}

public sealed record WorkshopDependencyNodeProgress(
    ulong Id, State State, string? Title, string? PreviewUrl, bool Verified, bool Available,
    NetworkError? FailureReason, HttpStatusCode? FailureStatus, int Depth,
    IReadOnlyList<ulong> ParentIds, IReadOnlyList<ulong> ChildIds, bool HasTruncatedChildren);

public sealed record WorkshopDependencyProgressSnapshot(
    Guid SessionId, int AttemptId, long Sequence, ulong RootId, WorkshopDependencyStage Stage,
    string? StageDetail, bool IsDiscoveringMore, bool IsCompleted, bool IsCancelled, bool Truncated,
    IReadOnlyList<WorkshopDependencyNodeProgress> Nodes,
    IReadOnlyList<WorkshopProgressLogEntry>? Logs = null, int DroppedLogCount = 0,
    IReadOnlyList<WorkshopDependencyStage>? FailedStages = null,
    IReadOnlyList<WorkshopProviderEvent>? ProviderEvents = null, int CurrentDepth = 0, int CurrentBatchSize = 0,
    Stage? RetrySourceStage = null, WorkshopProgressSourceConfig? FrozenConfig = null)
{
    public int DiscoveredCount => Nodes.Count;
    public int WaitingCount => Nodes.Count(n => n.State is State.Discovered or State.Queued);
    public int ActiveCount => Nodes.Count(n => n.State is State.Querying or State.ResolvingDependencies);
    public int ProcessedCount => ResolvedCount + UnverifiedCount + UnavailableCount;
    public int ResolvedCount => Nodes.Count(n => n.State == State.Resolved);
    public int UnverifiedCount => Nodes.Count(n => n.State == State.Unverified);
    public int UnavailableCount => Nodes.Count(n => n.State == State.Unavailable);
    public int CancelledCount => Nodes.Count(n => n.State == State.Cancelled);
}

// Parallel page reads publish immutable node versions. Only the BFS coordinator admits new IDs.
internal sealed class DependencyReporter(ulong root, Guid session, int attempt,
    IProgress<WorkshopDependencyProgressSnapshot> sink)
{
    private readonly Dictionary<ulong, WorkshopDependencyNodeProgress> _nodes = new()
    {
        [root] = new(root, State.Discovered, null, null, false, false, null, null, 0, [], [], false)
    };
    private const int MaxLogEntries = 100;
    private readonly Queue<WorkshopProgressLogEntry> _logs = new();
    private readonly HashSet<Stage> _failedStages = [];
    private int _droppedLogCount;
    private long _nextLogId;
    private readonly List<WorkshopProviderEvent> _events = [];
    private Stage? _retrySource;
    private int _depth, _batchSize;
    public WorkshopProgressSourceConfig? FrozenConfig { get; set; }

    public void BeginBatch(int depth, int size)
    {
        lock (_nodes)
        {
            _depth = depth;
            _batchSize = size;
        }
    }

    public void Provider(WorkshopProviderEvent entry)
    {
        lock (_nodes)
        {
            if (_stage is Stage.Cancelled or Stage.Completed || entry.SessionId != session || entry.AttemptId != attempt) return;
            _events.Add(entry with { EventId = ++_nextLogId });
            Publish();
        }
    }
    private long _sequence;
    private Stage _stage;
    private bool _truncated;

    private void Publish()
    {
        sink.Report(new(session, attempt, ++_sequence, root, _stage, null,
            _stage is not (Stage.Finalizing or Stage.Completed or Stage.Cancelled),
            _stage == Stage.Completed, _stage == Stage.Cancelled, _truncated, _nodes.Values.ToArray(),
            Array.AsReadOnly(_logs.ToArray()), _droppedLogCount, Array.AsReadOnly(_failedStages.ToArray()),
            Array.AsReadOnly(_events.ToArray()), _depth, _batchSize, _retrySource, FrozenConfig));
    }

    public void Switch(Stage stage)
    {
        lock (_nodes)
        {
            _retrySource = stage == Stage.WaitingRetry ? _stage : null;
            _stage = stage;
            if (stage == Stage.Cancelled)
                foreach (var n in _nodes.Values.ToArray())
                    if (n.State is State.Discovered or State.Queued or State.Querying or State.ResolvingDependencies)
                        _nodes[n.Id] = n with { State = State.Cancelled };
            Publish();
        }
    }

    public void AppendLog(WorkshopProgressLogKind kind, int count = 0, string? code = null)
    {
        lock (_nodes)
        {
            if (_stage is Stage.Cancelled or Stage.Completed) return;
            if (kind != WorkshopProgressLogKind.AnonymousLogonFailed || code is null ||
                !Enum.IsDefined(typeof(SteamKit2.EResult), code)) code = null;
            _logs.Enqueue(new(++_nextLogId, kind, count, code));
            if (_logs.Count > MaxLogEntries)
            {
                _logs.Dequeue();
                _droppedLogCount++;
            }
            Publish();
        }
    }

    public void MarkStageFailed(Stage stage)
    {
        lock (_nodes)
        {
            if (_stage is not (Stage.Cancelled or Stage.Completed) && _failedStages.Add(stage)) Publish();
        }
    }

    public void Batch(IEnumerable<ulong> ids, State state)
    {
        lock (_nodes)
        {
            foreach (var id in ids) _nodes[id] = _nodes[id] with { State = state };
            Publish();
        }
    }

    public void Update(WorkshopDependency item, bool reading = false)
    {
        lock (_nodes)
        {
            SetNode(item, reading);
            Publish();
        }
    }

    public void CompleteLevel(IEnumerable<(WorkshopDependency item, ulong[] children, IReadOnlyDictionary<ulong, string> titles)> resolved,
        HashSet<ulong> seen, Dictionary<ulong, string> titles)
    {
        lock (_nodes)
        {
            foreach (var (item, children, _) in resolved)
            {
                SetNode(item, false);
                Children(item.Id, children, seen, titles);
            }
            Publish();
        }
    }

    private void SetNode(WorkshopDependency item, bool reading)
    {
        if (reading) _stage = Stage.ReadingWorkshopPage;
        var n = _nodes[item.Id];
        _nodes[item.Id] = n with
        {
            State = reading ? State.ResolvingDependencies
                : item.LookupStatus == WorkshopDependencyLookupStatus.Unavailable ? State.Unavailable
                : item.Verified && item.Available ? State.Resolved : State.Unverified,
            Title = item.Details?.Title ?? item.FallbackTitle ?? n.Title,
            PreviewUrl = item.Details?.PreviewUrl, Verified = item.Verified, Available = item.Available,
            FailureReason = item.FailureReason, FailureStatus = item.FailureStatus
        };
    }

    private void Children(ulong parent, ulong[] ids, HashSet<ulong> seen, Dictionary<ulong, string> titles)
    {
        lock (_nodes)
        {
            if (ids.Length == 0) return;
            var children = ids.Where(seen.Contains).Distinct().ToArray();
            bool cut = ids.Any(id => !seen.Contains(id));
            _truncated |= cut;
            _nodes[parent] = _nodes[parent] with { ChildIds = children, HasTruncatedChildren = cut };
            foreach (var id in children)
            {
                if (!_nodes.TryGetValue(id, out var node))
                    node = new(id, State.Discovered, titles.GetValueOrDefault(id), null, false, false,
                        null, null, _nodes[parent].Depth + 1, [], [], false);
                _nodes[id] = node with { ParentIds = [.. node.ParentIds, parent] };
            }
        }
    }
}

namespace FireAxe;

public enum WorkshopMetadataSourcePriority
{
    OfficialThenAnonymousThenThirdParty = 0,
    ThirdPartyFirst = 1,
    AnonymousBeforeKeylessHttp = 2
}

public sealed record WorkshopMetadataQueryOptions(
    bool UseSteamAnonymous = false,
    bool UseThirdParty = false,
    WorkshopMetadataSourcePriority Priority = WorkshopMetadataSourcePriority.OfficialThenAnonymousThenThirdParty,
    ISteamAnonymousWorkshopMetadataClient? AnonymousClient = null,
    IProxyLease? Lease = null,
    WorkshopSourceGeneration? SourceGeneration = null)
{
    public WorkshopQueryPurpose Purpose { get; init; } = WorkshopQueryPurpose.Metadata;
}

public enum WorkshopQueryPurpose { Metadata, Download, Dependencies }
internal enum WorkshopFieldState { Unknown, Known, ConfirmedEmpty, Invalid }

public sealed record WorkshopSourceGeneration(long GenerationId, WorkshopMetadataSourcePriority Priority,
    bool UseAnonymous, bool UseThirdParty, string KeyIdentityHash);

internal sealed class DependencyQueryContext(Guid sessionId, int attemptId, WorkshopMetadataQueryOptions options,
    string? key, WorkshopQueryPurpose purpose, DependencyReporter? reporter)
{
    public Guid SessionId { get; } = sessionId;
    public int AttemptId { get; } = attemptId;
    public WorkshopMetadataSourcePriority Priority { get; } = options.SourceGeneration?.Priority ?? options.Priority;
    public bool UseAnonymous { get; } = options.SourceGeneration?.UseAnonymous ?? options.UseSteamAnonymous;
    public bool UseThirdParty { get; } = options.SourceGeneration?.UseThirdParty ?? options.UseThirdParty;
    public bool HasApiKey { get; } = !string.IsNullOrWhiteSpace(key);
    public string KeyIdentityHash { get; } = options.SourceGeneration?.KeyIdentityHash ?? PublishedFileUtils.ComputeSteamApiKeyHash(key ?? "");
    public long ProxyGenerationId { get; } = options.Lease?.GenerationId.Value ?? 0;
    public long SourceGenerationId { get; } = options.SourceGeneration?.GenerationId ?? 0;
    public WorkshopQueryPurpose Purpose { get; } = purpose;
    public bool RequireSteamFileUrl { get; } = options.Lease != null;
    public DependencyReporter? Reporter { get; } = reporter;
    public WorkshopProgressSourceConfig Config => new(Priority, HasApiKey, UseAnonymous, UseThirdParty);
    public int Depth { get; private set; }
    public int BatchSequence { get; private set; }
    public bool CanUseAnonymousAffinity => Depth > 0 && !_anonymousBroken && UseAnonymous
        && options.AnonymousClient != null && options.Lease != null
        && Priority is WorkshopMetadataSourcePriority.OfficialThenAnonymousThenThirdParty
            or WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp;
    public bool PreferAnonymousAffinity { get; private set; }
    private bool _anonymousBroken;
    private readonly HashSet<ulong> _anonymousVerifiedParents = [];
    private readonly HashSet<ulong> _anonymousPreferredIds = [];
    private readonly Dictionary<ulong, int> _batches = [];

    public void BeginLayer(int depth)
    {
        Depth = depth;
        PreferAnonymousAffinity = false;
    }

    public void SetBatchAnonymousAffinity(bool prefer)
        => PreferAnonymousAffinity = prefer && CanUseAnonymousAffinity;

    public void MarkAnonymousVerifiedParent(ulong id) => _anonymousVerifiedParents.Add(id);

    public bool IsAnonymousVerifiedParent(ulong id) => _anonymousVerifiedParents.Contains(id);

    public void PreferAnonymousForChildren(IEnumerable<ulong> childIds)
    {
        foreach (var childId in childIds)
            _anonymousPreferredIds.Add(childId);
    }

    public bool ShouldPreferAnonymous(ulong id) => CanUseAnonymousAffinity && _anonymousPreferredIds.Contains(id);

    public void AnonymousResult(bool success, bool failed)
    {
        if (failed)
        {
            _anonymousBroken = true;
            PreferAnonymousAffinity = false;
        }
    }

    public void BeginBatch(ulong[] ids)
    {
        BatchSequence++;
        foreach (var id in ids) _batches[id] = BatchSequence;
        Reporter?.BeginBatch(Depth, ids.Length);
    }

    public void Record(WorkshopDependencyStage stage, WorkshopProviderOutcomeKind outcome, ulong[] ids,
        long started, int completed = 0, int partial = 0, int failed = 0, int restricted = 0,
        NetworkError? error = null, System.Net.HttpStatusCode? status = null,
        WorkshopProviderSkipReason skip = WorkshopProviderSkipReason.None, int? retryAfter = null,
        WorkshopDependencyStage? fallback = null, bool retry = false, string? code = null)
    {
        if (Reporter == null) return;
        int requested = outcome is WorkshopProviderOutcomeKind.Skipped or WorkshopProviderOutcomeKind.CoolingDown ? 0 : ids.Length;
        Reporter.Provider(new(0, SessionId, AttemptId, stage, Depth, _batches[ids[0]], outcome, skip,
            requested, completed, partial, failed, Math.Max(0, requested - completed - partial - failed - restricted),
            restricted, Array.AsReadOnly(ids), Environment.TickCount64 - started, error, status, code, retryAfter, fallback, retry));
    }
}

internal sealed class WorkshopMetadataAccumulator(WorkshopQueryPurpose purpose)
{
    internal PublishedFileDetails? Details { get; private set; }

    private static bool HasFile(PublishedFileDetails d) =>
        Uri.TryCreate(d.FileUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https";

    internal static bool Downloadable(PublishedFileDetails d) =>
        HasFile(d) && d.TimeUpdated > 0 && d.FileSize is > 0 and <= long.MaxValue;

    private static WorkshopFieldState Children(PublishedFileDetails d) =>
        d.ChildCount is null || d.ChildIds is null ? WorkshopFieldState.Unknown :
        d.ChildIds.Count != d.ChildCount ? WorkshopFieldState.Invalid :
        d.ChildCount == 0 ? WorkshopFieldState.ConfirmedEmpty : WorkshopFieldState.Known;

    internal bool Complete => Details is { } d && (purpose switch
    {
        WorkshopQueryPurpose.Download => d.IsCollection || Downloadable(d),
        WorkshopQueryPurpose.Dependencies => (d.IsCollection || d.HasGameId && Downloadable(d))
            && Children(d) is WorkshopFieldState.Known or WorkshopFieldState.ConfirmedEmpty,
        _ => d.IsCollection || !string.IsNullOrWhiteSpace(d.Title) || HasFile(d)
    });

    internal void Merge(PublishedFileDetails next)
    {
        if (Details is not { } first)
        {
            Details = next;
            return;
        }

        // Version and child list each belong to one response, including absent fields.
        var version = next.IsCollection || !first.IsCollection && !Downloadable(first)
            && (Downloadable(next) || !HasFile(first) && HasFile(next)) ? next : first;
        var children = Children(first) is WorkshopFieldState.Known or WorkshopFieldState.ConfirmedEmpty
            || Children(next) is WorkshopFieldState.Unknown or WorkshopFieldState.Invalid ? first : next;
        Details = new()
        {
            FileUrl = version.FileUrl, FileName = version.FileName, FileSize = version.FileSize,
            TimeUpdated = version.TimeUpdated, IsCollection = version.IsCollection,
            FileType = version.FileType ?? first.FileType ?? next.FileType,
            HasGameId = first.HasGameId || next.HasGameId,
            Title = string.IsNullOrWhiteSpace(first.Title) ? next.Title : first.Title,
            Description = first.Description.Length == 0 ? next.Description : first.Description,
            PreviewUrl = first.PreviewUrl.Length == 0 ? next.PreviewUrl : first.PreviewUrl,
            Tags = first.Tags ?? next.Tags, ChildIds = children.ChildIds, ChildCount = children.ChildCount,
            TimeCreated = first.TimeCreated, Subscriptions = first.Subscriptions, Favorited = first.Favorited,
            LifetimeSubscriptions = first.LifetimeSubscriptions, LifetimeFavorited = first.LifetimeFavorited,
            Views = first.Views
        };
    }
}

public enum WorkshopMetadataFailureKind
{
    LegacyResultNotFound, SteamAnonymousFailed, ApiKeyRejected, SteamApiTimeout,
    ThirdPartyFailed, AccessRestricted, PendingDetails
}

public sealed record SteamAnonymousTestResult(bool Succeeded, long ElapsedMilliseconds,
    WorkshopMetadataFailureKind? FailureKind, NetworkError? NetworkError, string? DiagnosticCode, bool Cancelled);

public interface ISteamAnonymousWorkshopMetadataClient : IDisposable
{
    Task<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>> GetPublishedFileDetailsAsync(
        IEnumerable<ulong> publishedFileIds, IProxyLease lease, bool includeChildren, CancellationToken cancellationToken,
        WorkshopProgressLogHandler? onLog = null);
    Task<SteamAnonymousTestResult> TestConnectionAsync(IProxyGenerationProvider isolatedRoutes, CancellationToken cancellationToken);
}

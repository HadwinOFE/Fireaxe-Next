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
    IProxyLease? Lease = null)
{
    public WorkshopQueryPurpose Purpose { get; init; } = WorkshopQueryPurpose.Metadata;
}

public enum WorkshopQueryPurpose { Metadata, Download, Dependencies }
internal enum WorkshopFieldState { Unknown, Known, ConfirmedEmpty, Invalid }

public sealed record WorkshopSourceGeneration(long GenerationId, WorkshopMetadataSourcePriority Priority,
    bool UseAnonymous, bool UseThirdParty, string KeyIdentityHash);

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

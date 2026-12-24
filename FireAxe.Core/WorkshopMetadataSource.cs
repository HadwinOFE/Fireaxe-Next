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
    IProxyLease? Lease = null);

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
        Action<string>? onDetail = null);
    Task<SteamAnonymousTestResult> TestConnectionAsync(IProxyGenerationProvider isolatedRoutes, CancellationToken cancellationToken);
}

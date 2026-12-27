using System;

namespace FireAxe;

public class AddonDownloadFailedProblem : AddonProblem
{
    public AddonDownloadFailedProblem(AddonNode addon) : base(addon)
    {
    }

    public required string Url { get; init; }

    public required string FilePath { get; init; }

    public Exception? Exception { get; init; } = null;

    public bool BlocksAutoRedownload => Exception is WorkshopNonVpkArchiveException
        or NetworkFailure { Reason: NetworkError.ProxyAuthentication or NetworkError.Tls
            or NetworkError.Configuration or NetworkError.Resume };
}

public sealed class WorkshopNonVpkArchiveProblem(AddonNode addon) : AddonDownloadFailedProblem(addon);

public sealed class WorkshopNonVpkArchiveException(string archiveFormat, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string ArchiveFormat { get; } = archiveFormat;
}

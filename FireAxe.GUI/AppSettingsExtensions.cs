namespace FireAxe;

internal static class AppSettingsExtensions
{
    internal static string UserAgent => $"FireAxe-Next/{AppGlobal.VersionString} .NET";

    internal static DownloadService CreateDownloadService(this AppSettings settings)
        => new(new DownloadServiceSettings(), settings.Routes);
}

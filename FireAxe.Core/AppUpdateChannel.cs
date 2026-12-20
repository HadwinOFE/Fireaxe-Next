namespace FireAxe;

public enum GitHubMirrorMode { Official, GhProxyCom, GhFastTop, Custom }

public static class AppUpdateChannel
{
    public static string? GetPresetPrefix(GitHubMirrorMode mode) => mode switch
    {
        GitHubMirrorMode.GhProxyCom => "https://gh-proxy.com/",
        GitHubMirrorMode.GhFastTop => "https://ghfast.top/",
        _ => null
    };

    public static bool TryNormalizeCustomPrefix(string? input, out string? normalized)
    {
        normalized = null;
        string? text = input?.Trim();
        if (string.IsNullOrEmpty(text) || text.IndexOfAny(['?', '#', '\\']) >= 0
            || text.Any(char.IsControl) || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || !uri.IsWellFormedOriginalString() || !IsHttps(uri) || !ConnectionDiagnostics.IsPublicHost(uri))
            return false;

        normalized = uri.AbsoluteUri.TrimEnd('/') + "/";
        return true;
    }

    public static string? ResolveMirrorPrefix(GitHubMirrorMode mode, string? customPrefix)
        => mode == GitHubMirrorMode.Custom && TryNormalizeCustomPrefix(customPrefix, out var normalized)
            ? normalized : GetPresetPrefix(mode);

    public static Uri RewriteDownloadUrl(Uri officialUri, GitHubMirrorMode mode, string? customPrefix)
        => IsAllowedGitHubHost(officialUri) && ResolveMirrorPrefix(mode, customPrefix) is { } prefix
            && Uri.TryCreate(prefix + officialUri.AbsoluteUri, UriKind.Absolute, out var rewritten) ? rewritten : officialUri;

    internal static bool IsHttps(Uri uri)
        => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.Port != 0 && uri.UserInfo.Length == 0
            && !uri.AbsoluteUri.StartsWith("https://@", StringComparison.Ordinal);

    // Uri.Host canonicalizes DNS host names to lower case.
    public static bool IsAllowedGitHubHost(Uri uri)
        => IsHttps(uri) && uri.Host is "github.com" or "objects.githubusercontent.com"
            or "release-assets.githubusercontent.com" or "raw.githubusercontent.com" or "gist.githubusercontent.com";

    public static bool IsAllowedAnnouncementLink(Uri uri)
        => uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && uri.Port != 0 && uri.UserInfo.Length == 0
            && !uri.AbsoluteUri.StartsWith("https://@", StringComparison.Ordinal)
            && !uri.AbsoluteUri.StartsWith("http://@", StringComparison.Ordinal)
            && uri.AbsoluteUri.Length <= 2048 && !uri.AbsoluteUri.Any(char.IsControl)
            && !uri.OriginalString.Any(char.IsControl)
            && ConnectionDiagnostics.IsPublicHost(uri)
            && (uri.HostNameType != UriHostNameType.Dns || uri.IdnHost.TrimEnd('.').Contains('.'));

    internal static bool IsAllowedTarget(Uri uri, string? mirrorPrefix)
        => IsHttps(uri) && ConnectionDiagnostics.IsPublicHost(uri)
            && (IsAllowedGitHubHost(uri) || mirrorPrefix != null
                && uri.AbsoluteUri.StartsWith(mirrorPrefix, StringComparison.Ordinal));

    internal static Task<HttpResponseMessage> GetAsync(IProxyLease lease, Uri target,
        Func<Uri, bool> policy, CancellationToken token)
        => ConnectionDiagnostics.SendWithRedirectsAsync(ProxyGenerationProvider.NoRedirect(lease),
            HttpMethod.Get, target, policy, token, userAgent: lease.Http.DefaultRequestHeaders.UserAgent.ToString());
}

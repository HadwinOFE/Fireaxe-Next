using Newtonsoft.Json.Linq;
using Serilog;
using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

public readonly record struct AppVersion(int Major, int Minor, int Patch, string? Prerelease = null) : IComparable<AppVersion>
{
    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    public static bool TryParse(string? input, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string s = input.Trim();
        if (s[0] == 'v' || s[0] == 'V')
        {
            s = s[1..];
        }
        int plus = s.IndexOf('+');
        if (plus >= 0)
        {
            s = s[..plus];
        }

        string? prerelease = null;
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = s[(dash + 1)..];
            s = s[..dash];
            if (prerelease.Length == 0)
            {
                return false;
            }
            foreach (var part in prerelease.Split('.'))
            {
                if (part.Length == 0)
                {
                    return false;
                }
                foreach (char c in part)
                {
                    if (!(c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-'))
                    {
                        return false;
                    }
                }
            }
        }

        var segments = s.Split('.');
        if (segments.Length < 2 || segments.Length > 4)
        {
            return false;
        }
        var numbers = new int[4];
        for (int i = 0; i < segments.Length; i++)
        {
            if (!TryParseDigits(segments[i], out numbers[i]))
            {
                return false;
            }
        }
        if (segments.Length == 4 && numbers[3] != 0)
        {
            return false;
        }

        version = new AppVersion(numbers[0], numbers[1], numbers[2], prerelease);
        return true;
    }

    private static bool TryParseDigits(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }
        foreach (char c in text)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }
        return int.TryParse(text, out value);
    }

    public int CompareTo(AppVersion other)
    {
        int result = Major.CompareTo(other.Major);
        if (result != 0) return result;
        result = Minor.CompareTo(other.Minor);
        if (result != 0) return result;
        result = Patch.CompareTo(other.Patch);
        if (result != 0) return result;

        if (!IsPrerelease && !other.IsPrerelease) return 0;
        if (!IsPrerelease) return 1;
        if (!other.IsPrerelease) return -1;

        var a = Prerelease!.Split('.');
        var b = other.Prerelease!.Split('.');
        int count = Math.Min(a.Length, b.Length);
        for (int i = 0; i < count; i++)
        {
            int c = ComparePrereleaseSegment(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    private static int ComparePrereleaseSegment(string x, string y)
    {
        bool xNum = IsAllDigits(x);
        bool yNum = IsAllDigits(y);
        if (xNum && yNum)
        {
            string xt = x.TrimStart('0');
            string yt = y.TrimStart('0');
            if (xt.Length != yt.Length) return xt.Length.CompareTo(yt.Length);
            return Math.Sign(string.CompareOrdinal(xt, yt));
        }
        if (xNum) return -1;
        if (yNum) return 1;
        return Math.Sign(string.CompareOrdinal(x, y));
    }

    private static bool IsAllDigits(string text)
    {
        foreach (char c in text)
        {
            if (c < '0' || c > '9') return false;
        }
        return text.Length > 0;
    }

    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    public bool Equals(AppVersion other) => CompareTo(other) == 0;

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease);

    public override string ToString() => IsPrerelease ? $"{Major}.{Minor}.{Patch}-{Prerelease}" : $"{Major}.{Minor}.{Patch}";
}

public enum AppUpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Failed,
}

public enum AppUpdateFailure
{
    InvalidResponse,
    Network,
    Timeout,
    Http,
    Unexpected,
}

public sealed record AppUpdateCheckResult(
    AppUpdateCheckStatus Status,
    string? LatestTagName = null,
    AppVersion? LatestVersion = null,
    string? ReleaseHtmlUrl = null,
    string? ReleaseBody = null,
    string? PackageDownloadUrl = null,
    long? PackageSizeBytes = null,
    string? PackageSha256 = null,
    string? Sha256AssetUrl = null,
    bool IsMetadataFromOfficialSource = true)
{
    // Never pass response bodies, request headers or exception messages to notifications.
    public AppUpdateFailure? Failure { get; init; }
    public HttpStatusCode? ResponseStatus { get; init; }
}

public static class AppUpdateChecker
{
    public static bool IsVersionSuppressed(string? latestTagName, string? suppressedVersion)
    {
        if (string.IsNullOrWhiteSpace(latestTagName) || string.IsNullOrWhiteSpace(suppressedVersion))
        {
            return false;
        }
        if (AppVersion.TryParse(latestTagName, out var a) && AppVersion.TryParse(suppressedVersion, out var b))
        {
            return a == b;
        }
        return string.Equals(latestTagName.Trim(), suppressedVersion.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static AppUpdateCheckResult SelectFromLatestReleaseJson(string json, AppVersion currentVersion)
    {
        ArgumentNullException.ThrowIfNull(json);

        try
        {
            var jobj = JObject.Parse(json);
            if ((bool?)jobj["draft"] == true || (bool?)jobj["prerelease"] == true)
            {
                return new(AppUpdateCheckStatus.UpToDate);
            }
            string? tagName = (string?)jobj["tag_name"];
            if (!AppVersion.TryParse(tagName, out var candidate))
            {
                return new(AppUpdateCheckStatus.Failed) { Failure = AppUpdateFailure.InvalidResponse };
            }
            if (candidate > currentVersion)
            {
                return CreateUpdate(jobj, tagName!, candidate);
            }
            return new(AppUpdateCheckStatus.UpToDate);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to parse the latest release JSON.");
            return new(AppUpdateCheckStatus.Failed) { Failure = AppUpdateFailure.InvalidResponse };
        }
    }

    public static AppUpdateCheckResult SelectFromReleasesListJson(string json, AppVersion currentVersion, bool includePrerelease)
    {
        ArgumentNullException.ThrowIfNull(json);

        try
        {
            var array = JArray.Parse(json);
            string? bestTag = null;
            AppVersion bestVersion = default;
            JObject? bestRelease = null;
            foreach (var token in array)
            {
                if (token is not JObject release)
                {
                    continue;
                }
                if ((bool?)release["draft"] == true)
                {
                    continue;
                }
                if (!includePrerelease && (bool?)release["prerelease"] == true)
                {
                    continue;
                }
                string? tagName = (string?)release["tag_name"];
                if (!AppVersion.TryParse(tagName, out var candidate))
                {
                    continue;
                }
                if (bestTag is null || candidate > bestVersion)
                {
                    bestTag = tagName;
                    bestVersion = candidate;
                    bestRelease = release;
                }
            }
            if (bestRelease != null && bestTag is not null && bestVersion > currentVersion)
            {
                return CreateUpdate(bestRelease, bestTag, bestVersion);
            }
            return new(AppUpdateCheckStatus.UpToDate);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to parse the releases list JSON.");
            return new(AppUpdateCheckStatus.Failed) { Failure = AppUpdateFailure.InvalidResponse };
        }
    }

    private static AppUpdateCheckResult CreateUpdate(JObject release, string tag, AppVersion candidate)
    {
        var result = new AppUpdateCheckResult(AppUpdateCheckStatus.UpdateAvailable, tag, candidate,
            NormalizeReleaseUrl(release["html_url"]), LimitUtf8(Text(release["body"]), 64 * 1024));
        if (release["assets"] is not JArray assets) return result;

        string tagged = $"FireAxe-Next-{tag.Trim().TrimStart('v', 'V')}-win-x64.zip";
        string canonical = $"FireAxe-Next-{candidate}-win-x64.zip";
        foreach (var asset in assets.OfType<JObject>())
        {
            string? name = Text(asset["name"]);
            if (name != tagged && name != canonical) continue;
            string? url = NormalizeReleaseUrl(asset["browser_download_url"]);
            if (url == null) continue;

            string? digest = Text(asset["digest"]);
            string? hash = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
                && IsSha256(digest[7..]) ? digest[7..].ToLowerInvariant() : null;
            string? checksum = assets.OfType<JObject>()
                .Where(a => Text(a["name"]) == name + ".sha256")
                .Select(a => NormalizeReleaseUrl(a["browser_download_url"]))
                .FirstOrDefault(u => u != null);
            return result with
            {
                PackageDownloadUrl = url,
                PackageSizeBytes = asset["size"] is JValue { Value: long size } && size >= 0 ? size : null,
                PackageSha256 = hash,
                Sha256AssetUrl = checksum
            };
        }
        return result;
    }

    private static string? Text(JToken? token) => (token as JValue)?.Value as string;

    private static string? NormalizeReleaseUrl(JToken? value)
    {
        string? url = Text(value);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && AppUpdateChannel.IsHttps(uri)
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }
        return null;
    }

    private static string? LimitUtf8(string? text, int maxBytes)
    {
        if (text == null || Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
        Encoding.UTF8.GetEncoder().Convert(text, new byte[maxBytes], true, out int charsUsed, out _, out _);
        return text[..charsUsed];
    }

    private static readonly Regex LanguageHeading = new(
        @"^##[ \t]+(?:(?<zh>中文|简体中文|更新亮点|更新内容|变更)|English|Highlights|What's Changed|Changelog)[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Images = new(@"!\[[^\]\r\n]*\]\((?:[^()\r\n]|\([^()\r\n]*\))*\)|<img\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static string? ExtractLocalizedReleaseNotes(string? rawBody, bool preferChinese)
    {
        if (string.IsNullOrWhiteSpace(rawBody)) return null;
        string text = LimitUtf8(rawBody, 64 * 1024)!;
        var headings = LanguageHeading.Matches(text);
        var preferred = headings.FirstOrDefault(m => m.Groups["zh"].Success == preferChinese);
        if (preferred != null && headings.Any(m => m.Groups["zh"].Success != preferChinese))
        {
            int start = preferred.Index + preferred.Length;
            var next = headings.FirstOrDefault(m => m.Index >= start && m.Groups["zh"].Success != preferChinese);
            text = text[start..(next?.Index ?? text.Length)];
        }
        text = Images.Replace(text, "").Trim();
        return text.Length == 0 ? null : LimitUtf8(text, 16 * 1024);
    }

    internal static bool IsSha256(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    public static bool TryParseSha256File(string content, string expectedFileName, out string sha256Hex)
    {
        sha256Hex = "";
        string line = content.Trim().TrimStart('\uFEFF');
        if (line.Length < 64 || !IsSha256(line[..64]) || line.IndexOfAny(['\r', '\n']) >= 0) return false;
        if (line.Length > 64)
        {
            if (line[64] is not (' ' or '\t')) return false;
            string name = line[64..].TrimStart();
            if (name.StartsWith('*')) name = name[1..];
            name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
            if (name.Length == 0 || !name.Equals(expectedFileName, StringComparison.OrdinalIgnoreCase)) return false;
        }
        sha256Hex = line[..64].ToLowerInvariant();
        return true;
    }

    internal static string Endpoint(string githubApiBaseUrl, bool includePrerelease)
        => githubApiBaseUrl.TrimEnd('/') + (includePrerelease ? "/releases?per_page=20" : "/releases/latest");

    public static Task<AppUpdateCheckResult> CheckAsync(
        HttpClient httpClient,
        string githubApiBaseUrl,
        AppVersion currentVersion,
        bool includePrerelease,
        CancellationToken cancellationToken)
        => CheckAsync(httpClient, githubApiBaseUrl, currentVersion, includePrerelease,
            GitHubMirrorMode.Official, null, cancellationToken);

    public static async Task<AppUpdateCheckResult> CheckAsync(
        HttpClient httpClient, string githubApiBaseUrl, AppVersion currentVersion, bool includePrerelease,
        GitHubMirrorMode mirrorMode, string? customMirrorPrefix, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(githubApiBaseUrl);

        string endpoint = Endpoint(githubApiBaseUrl, includePrerelease);
        var result = await RequestAsync(httpClient, endpoint, currentVersion, includePrerelease, cancellationToken)
            .ConfigureAwait(false);
        if (result.Failure is not (AppUpdateFailure.Network or AppUpdateFailure.Timeout or AppUpdateFailure.Http)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var official)) return result;

        // A download-only mirror cannot be assumed to support api.github.com.
        var mirror = AppUpdateChannel.RewriteDownloadUrl(official, mirrorMode, customMirrorPrefix);
        if (mirror == official) return result;
        var fallback = await RequestAsync(httpClient, mirror.AbsoluteUri, currentVersion, includePrerelease, cancellationToken, isMirror: true)
            .ConfigureAwait(false);
        return fallback.Status == AppUpdateCheckStatus.Failed ? result : fallback;
    }

    private static async Task<AppUpdateCheckResult> RequestAsync(HttpClient httpClient, string endpoint,
        AppVersion currentVersion, bool includePrerelease, CancellationToken cancellationToken, bool isMirror = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(httpClient.Timeout);
            using var response = await httpClient.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!isMirror && response.StatusCode == HttpStatusCode.NotFound)
            {
                // No stable release exists yet (only pre-releases): nothing to offer.
                return new(AppUpdateCheckStatus.UpToDate);
            }
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("The update check failed with HTTP status {StatusCode}.", (int)response.StatusCode);
                return new(AppUpdateCheckStatus.Failed)
                {
                    Failure = AppUpdateFailure.Http,
                    ResponseStatus = response.StatusCode,
                };
            }
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var result = includePrerelease
                ? SelectFromReleasesListJson(json, currentVersion, true)
                : SelectFromLatestReleaseJson(json, currentVersion);
            var source = response.RequestMessage?.RequestUri;
            if (source == null) Uri.TryCreate(httpClient.BaseAddress, endpoint, out source);
            return result with
            {
                IsMetadataFromOfficialSource = !isMirror && source is { IsAbsoluteUri: true, Host: "api.github.com", IsDefaultPort: true }
                    && AppUpdateChannel.IsHttps(source)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning("Update check failed ({Error})", NetworkFailure.Classify(ex).Reason);
            return new(AppUpdateCheckStatus.Failed)
            {
                Failure = ex switch
                {
                    OperationCanceledException or TimeoutException => AppUpdateFailure.Timeout,
                    NetworkFailure or HttpRequestException or System.IO.IOException => AppUpdateFailure.Network,
                    _ => AppUpdateFailure.Unexpected,
                },
            };
        }
    }
}

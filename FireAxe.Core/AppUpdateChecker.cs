using Newtonsoft.Json.Linq;
using Serilog;
using System;
using System.Net;
using System.Net.Http;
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
    string? ReleaseHtmlUrl = null)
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
                return new(AppUpdateCheckStatus.UpdateAvailable, tagName, candidate, NormalizeReleaseUrl((string?)jobj["html_url"]));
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
            string? bestUrl = null;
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
                    bestUrl = (string?)release["html_url"];
                }
            }
            if (bestTag is not null && bestVersion > currentVersion)
            {
                return new(AppUpdateCheckStatus.UpdateAvailable, bestTag, bestVersion, NormalizeReleaseUrl(bestUrl));
            }
            return new(AppUpdateCheckStatus.UpToDate);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to parse the releases list JSON.");
            return new(AppUpdateCheckStatus.Failed) { Failure = AppUpdateFailure.InvalidResponse };
        }
    }

    private static string? NormalizeReleaseUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }
        return null;
    }

    internal static string Endpoint(string githubApiBaseUrl, bool includePrerelease)
        => githubApiBaseUrl.TrimEnd('/') + (includePrerelease ? "/releases?per_page=20" : "/releases/latest");

    public static async Task<AppUpdateCheckResult> CheckAsync(
        HttpClient httpClient,
        string githubApiBaseUrl,
        AppVersion currentVersion,
        bool includePrerelease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(githubApiBaseUrl);

        string endpoint = Endpoint(githubApiBaseUrl, includePrerelease);
        try
        {
            using var response = await httpClient.GetAsync(endpoint, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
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
            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return includePrerelease
                ? SelectFromReleasesListJson(json, currentVersion, true)
                : SelectFromLatestReleaseJson(json, currentVersion);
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

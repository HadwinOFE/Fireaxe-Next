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

public sealed record ReleaseNoteEntry(string? Title, string Body, bool IsBullet);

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
    RateLimited,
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
    bool IsMetadataFromOfficialSource = true,
    bool IsNotesUnavailableDueToRateLimit = false)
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

    private static readonly Regex Heading = new(@"^(#{1,3})[ \t]+(.+?)[ \t]*#*[ \t]*$", RegexOptions.NonBacktracking);
    private static readonly Regex Separator = new(@"^(?:\*\*(?:English\b|中文\b|Full Changelog\*\*)|-{3,}$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Links = new(@"\[([^\]]+)\]\((?:[^()]|\([^()]*\))*\)", RegexOptions.NonBacktracking);
    private static readonly Regex BoldTitle = new(@"^(?:\*\*(.+?)\*\*|__(.+?)__)(.*)$", RegexOptions.NonBacktracking);
    private static readonly Regex Images = new(@"!\[[^\]\r\n]*\]\((?:[^()\r\n]|\([^()\r\n]*\))*\)|<img\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static IEnumerable<string> SelectNotes(string[] lines, bool chinese)
    {
        int best = 4, start = 0, level = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var heading = Heading.Match(lines[i].Trim());
            if (!heading.Success) continue;
            int rank = heading.Groups[2].Value.ToLowerInvariant() switch
            {
                "本版亮点" or "更新亮点" or "主要更新" or "更新内容" or "本版更新" or "版本亮点" => chinese ? 0 : 2,
                "highlights" or "what's changed" or "what's new" or "key changes" => chinese ? 2 : 0,
                "中文" or "简体中文" or "变更" => chinese ? 1 : 3,
                "english" or "changelog" => chinese ? 3 : 1,
                _ => 4
            };
            if (rank >= best) continue;
            best = rank;
            start = i + 1;
            level = heading.Groups[1].Length;
            if (best == 0) break;
        }

        foreach (string line in lines.Skip(start))
        {
            string trimmed = line.Trim();
            var next = Heading.Match(trimmed);
            if (level > 0 && (Separator.IsMatch(trimmed) || next.Success && next.Groups[1].Length <= level)) yield break;
            if (level == 0 && Separator.IsMatch(trimmed)) continue;
            yield return line;
        }
    }

    private static string PlainText(string text)
    {
        text = Links.Replace(text, "$1").Replace("`", "").Replace("**", "").Replace("~~", "");
        text = Regex.Replace(text, @"(?<!\w)__(.+?)__(?!\w)", "$1");
        return Regex.Replace(text, @"\*([^*]+)\*", "$1").Trim();
    }

    public static IReadOnlyList<ReleaseNoteEntry> ExtractLocalizedReleaseNoteEntries(string? rawBody, bool preferChinese)
    {
        if (string.IsNullOrEmpty(rawBody)) return [];
        var lines = LimitUtf8(rawBody, 64 * 1024)!.ReplaceLineEndings("\n").Split('\n');
        var entries = new List<ReleaseNoteEntry>();
        var body = new StringBuilder();
        string? title = null;
        bool bullet = false, blank = false;

        void Flush()
        {
            if (body.Length > 0 || title != null) entries.Add(new(title, body.ToString(), bullet));
            body.Clear();
            title = null;
            bullet = false;
        }

        foreach (string line in SelectNotes(lines, preferChinese))
        {
            string text = Regex.Replace(Images.Replace(line, "").Trim(), @"^(?:>\s*|#{1,6}\s+)+", "", RegexOptions.NonBacktracking);
            if (text.StartsWith("```", StringComparison.Ordinal)) continue;
            if (text.Length == 0)
            {
                blank = true;
                continue;
            }

            if (text is ['-' or '*' or '+', ' ' or '\t', ..])
            {
                Flush();
                bullet = true;
                text = text[2..].TrimStart();
                var match = BoldTitle.Match(text);
                if (match.Success)
                {
                    title = PlainText(match.Groups[1].Value + match.Groups[2].Value);
                    text = match.Groups[3].Value;
                }
            }
            else if (bullet ? !char.IsWhiteSpace(line[0]) : blank) Flush();

            text = PlainText(text);
            if (text.Length > 0)
            {
                if (body.Length > 0) body.Append(blank ? "\n\n" : " ");
                body.Append(text);
            }
            blank = false;
        }
        Flush();
        return entries;
    }

    public static string? ExtractLocalizedReleaseNotes(string? rawBody, bool preferChinese)
    {
        return FormatReleaseNotes(ExtractLocalizedReleaseNoteEntries(rawBody, preferChinese));
    }

    public static string? FormatReleaseNotes(IReadOnlyList<ReleaseNoteEntry> entries)
    {
        string notes = string.Join("\n\n", entries.Select(entry =>
            (entry.IsBullet ? "• " : "") + $"{entry.Title} {entry.Body}".Trim()));
        return entries.Count == 0 ? null : LimitUtf8(notes, 16 * 1024);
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

    private sealed record CachedRelease(string ETag, string Json);
    private static readonly Dictionary<string, CachedRelease> s_cache = new(StringComparer.Ordinal);

    internal static void ClearETagCache()
    {
        lock (s_cache) s_cache.Clear();
    }

    internal static bool IsRateLimitResponse(HttpResponseMessage response)
        => response.StatusCode == HttpStatusCode.TooManyRequests ||
           (response.StatusCode == HttpStatusCode.Forbidden &&
            response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
            remaining.Any(value => value.Trim() == "0"));

    public static Task<AppUpdateCheckResult> CheckAsync(
        IProxyLease lease, string githubApiBaseUrl, AppVersion currentVersion, bool includePrerelease,
        GitHubMirrorMode mirrorMode, string? customMirrorPrefix, CancellationToken cancellationToken)
        => CheckCoreAsync(lease.Http, lease, githubApiBaseUrl, currentVersion, includePrerelease,
            mirrorMode, customMirrorPrefix, cancellationToken);

    public static Task<AppUpdateCheckResult> CheckAsync(
        HttpClient httpClient, string githubApiBaseUrl, AppVersion currentVersion, bool includePrerelease,
        GitHubMirrorMode mirrorMode, string? customMirrorPrefix, CancellationToken cancellationToken)
        => CheckCoreAsync(httpClient, null, githubApiBaseUrl, currentVersion, includePrerelease,
            mirrorMode, customMirrorPrefix, cancellationToken);

    private static async Task<AppUpdateCheckResult> CheckCoreAsync(
        HttpClient httpClient, IProxyLease? lease, string githubApiBaseUrl, AppVersion currentVersion, bool includePrerelease,
        GitHubMirrorMode mirrorMode, string? customMirrorPrefix, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(githubApiBaseUrl);

        string endpoint = Endpoint(githubApiBaseUrl, includePrerelease);
        var result = await RequestAsync(httpClient, endpoint, currentVersion, includePrerelease, cancellationToken)
            .ConfigureAwait(false);
        if (result.Failure == AppUpdateFailure.RateLimited && !includePrerelease)
            return await TryLatestAsync(httpClient, lease, githubApiBaseUrl, currentVersion, cancellationToken)
                .ConfigureAwait(false) ?? result;
        if (result.Failure is not (AppUpdateFailure.Network or AppUpdateFailure.Timeout or AppUpdateFailure.Http)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var official)) return result;

        // A download-only mirror cannot be assumed to support api.github.com.
        var mirror = AppUpdateChannel.RewriteDownloadUrl(official, mirrorMode, customMirrorPrefix);
        if (mirror == official) return result;
        var fallback = await RequestAsync(httpClient, mirror.AbsoluteUri, currentVersion, includePrerelease, cancellationToken, isMirror: true)
            .ConfigureAwait(false);
        return fallback.Status == AppUpdateCheckStatus.Failed ? result : fallback;
    }

    private static async Task<AppUpdateCheckResult?> TryLatestAsync(HttpClient client, IProxyLease? lease,
        string api, AppVersion current, CancellationToken token)
    {
        var match = Regex.Match(api,
            @"\Ahttps://api\.github\.com(?::443)?/repos/([a-z0-9](?:-?[a-z0-9]){0,38})/([a-z0-9._-]{1,100})\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        if (!match.Success || match.Groups[2].Value is "." or "..") return null;
        string releases = $"https://github.com/{match.Groups[1].Value}/{match.Groups[2].Value}/releases";
        var latest = new Uri(releases + "/latest");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(client.Timeout == Timeout.InfiniteTimeSpan ? TimeSpan.FromSeconds(30) : client.Timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, latest);
            request.Headers.UserAgent.ParseAdd("FireAxe-Next");
            // The raw invoker returns on headers without HttpClient's response buffering.
            using var response = lease == null
                ? await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false)
                : await ProxyGenerationProvider.NoRedirect(lease).SendAsync(request, timeout.Token).ConfigureAwait(false);
            Uri? target;
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(latest, location, out target)) return null;
            }
            else if (response.StatusCode == HttpStatusCode.OK) target = response.RequestMessage?.RequestUri;
            else return null;

            string prefix = releases + "/tag/";
            if (target is not { IsAbsoluteUri: true } ||
                !target.AbsoluteUri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string tag = target.AbsoluteUri[prefix.Length..];
            if (!Regex.IsMatch(tag, @"\A[vV]?[0-9.]+(?:-[a-zA-Z0-9.-]+)?(?:\+[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)*)?\z")
                || !AppVersion.TryParse(tag, out var candidate)) return null;
            if (candidate <= current) return new(AppUpdateCheckStatus.UpToDate, tag, candidate);
            string rawVer = tag.Trim().TrimStart('v', 'V');
            string assetName = $"FireAxe-Next-{rawVer}-win-x64.zip";
            string package = $"{releases}/download/{tag}/{assetName}";
            return new(AppUpdateCheckStatus.UpdateAvailable, tag, candidate, target.AbsoluteUri,
                PackageDownloadUrl: package, Sha256AssetUrl: package + ".sha256",
                IsNotesUnavailableDueToRateLimit: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log.Warning("Latest release redirect failed ({Error})", NetworkFailure.Classify(ex).Reason);
            return null;
        }
    }

    private static async Task<AppUpdateCheckResult> RequestAsync(HttpClient httpClient, string endpoint,
        AppVersion currentVersion, bool includePrerelease, CancellationToken cancellationToken, bool isMirror = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(httpClient.Timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            CachedRelease? cached = null;
            bool official = !isMirror && request.RequestUri is { IsAbsoluteUri: true, Host: "api.github.com",
                IsDefaultPort: true } uri && AppUpdateChannel.IsHttps(uri);
            if (official)
            {
                lock (s_cache) s_cache.TryGetValue(endpoint, out cached);
                if (cached != null) request.Headers.IfNoneMatch.ParseAdd(cached.ETag);
            }
            AppUpdateCheckResult Parse(string content) => includePrerelease
                ? SelectFromReleasesListJson(content, currentVersion, true)
                : SelectFromLatestReleaseJson(content, currentVersion);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var source = response.RequestMessage?.RequestUri;
            if (source == null) Uri.TryCreate(httpClient.BaseAddress, endpoint, out source);
            bool trusted = !isMirror && source is { IsAbsoluteUri: true, Host: "api.github.com", IsDefaultPort: true }
                && AppUpdateChannel.IsHttps(source);
            if (trusted && response.StatusCode == HttpStatusCode.NotModified && cached != null)
                return Parse(cached.Json) with { IsMetadataFromOfficialSource = true };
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
                    Failure = IsRateLimitResponse(response) ? AppUpdateFailure.RateLimited : AppUpdateFailure.Http,
                    ResponseStatus = response.StatusCode,
                };
            }
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var result = Parse(json);
            if (official && trusted && response.StatusCode == HttpStatusCode.OK &&
                result.Status != AppUpdateCheckStatus.Failed && response.Headers.ETag is { } etag)
            {
                lock (s_cache)
                {
                    if (s_cache.Count >= 8 && !s_cache.ContainsKey(endpoint)) s_cache.Remove(s_cache.Keys.First());
                    s_cache[endpoint] = new(etag.ToString(), json);
                }
            }
            return result with { IsMetadataFromOfficialSource = trusted };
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

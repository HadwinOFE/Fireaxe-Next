using Serilog;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace FireAxe;

public sealed record AppAnnouncement(string Id, string Severity, string Title, string Body, string? LinkUrl, string? LinkText);

public sealed record AppAnnouncementFetchResult(
    bool Succeeded,
    IReadOnlyList<AppAnnouncement> Announcements,
    AppUpdateFailure? Failure = null,
    HttpStatusCode? ResponseStatus = null);

public static class AppAnnouncementService
{
    public const string DefaultAnnouncementsUrl = "https://gist.githubusercontent.com/HadwinOFE/9f7b681cb9ff15ae260feb06f839ddb4/raw/announcements.json";

    public static IReadOnlyList<AppAnnouncement> ParseAnnouncements(
        string json, AppVersion currentVersion, DateTimeOffset nowUtc, bool preferChinese)
    {
        TryParseAnnouncements(json, currentVersion, nowUtc, preferChinese, out var announcements);
        return announcements;
    }

    internal static bool TryParseAnnouncements(
        string json, AppVersion currentVersion, DateTimeOffset nowUtc, bool preferChinese,
        out IReadOnlyList<AppAnnouncement> announcements)
    {
        announcements = [];
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number
                || !schema.TryGetInt32(out int version) || version != 1
                || !root.TryGetProperty("announcements", out var items) || items.ValueKind != JsonValueKind.Array)
                return false;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<AppAnnouncement>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("enabled", out var enabled)
                    || enabled.ValueKind != JsonValueKind.True || Text(item, "id") is not { Length: <= 128 } id
                    || !InRange(item, currentVersion, nowUtc)) continue;

                string? title = Localized("title");
                string? body = Localized("body");
                if (title == null && body == null || !seen.Add(id)) continue;
                string severity = string.Equals(Text(item, "severity"), "warning", StringComparison.OrdinalIgnoreCase)
                    ? "warning" : "info";
                string? link = Text(item, "linkUrl");
                if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || !AppUpdateChannel.IsAllowedAnnouncementLink(uri))
                    link = null;
                result.Add(new(id, severity, title ?? "", body ?? "", link, link == null ? null : Localized("linkText")));

                string? Localized(string key) => Text(item, key + (preferChinese ? "Zh" : "En"))
                    ?? Text(item, key + (preferChinese ? "En" : "Zh"));
            }
            announcements = result;
            return true;
        }
        catch (JsonException)
        {
            Log.Debug("Invalid announcements JSON.");
            return false;
        }
    }

    private static string? Text(JsonElement item, string key)
        => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString()?.Trim() is { Length: > 0 } text ? text : null;

    private static bool InRange(JsonElement item, AppVersion current, DateTimeOffset now)
    {
        foreach (string key in new[] { "minVersion", "maxVersion", "expiresAt" })
        {
            if (!item.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) continue;
            if (value.ValueKind != JsonValueKind.String) return false;
            string text = value.GetString()!.Trim();
            if (text.Length == 0) continue;

            if (key == "expiresAt")
            {
                if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                        out var expires) || expires <= now) return false;
            }
            else if (!AppVersion.TryParse(text, out var bound) || (key == "minVersion" ? current < bound : current > bound))
                return false;
        }
        return true;
    }

    public static async Task<IReadOnlyList<AppAnnouncement>> FetchAsync(
        IProxyGenerationProvider routes, AppVersion currentVersion, bool preferChinese, GitHubMirrorMode mirrorMode,
        string? customMirrorPrefix, CancellationToken cancellationToken, string? urlOverride = null)
    {
        var result = await FetchDetailedAsync(routes, currentVersion, preferChinese, mirrorMode,
            customMirrorPrefix, cancellationToken, urlOverride).ConfigureAwait(false);
        return result.Announcements;
    }

    public static async Task<AppAnnouncementFetchResult> FetchDetailedAsync(
        IProxyGenerationProvider routes, AppVersion currentVersion, bool preferChinese, GitHubMirrorMode mirrorMode,
        string? customMirrorPrefix, CancellationToken cancellationToken, string? urlOverride = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(urlOverride ?? DefaultAnnouncementsUrl, UriKind.Absolute, out var official)
            || !AppUpdateChannel.IsAllowedGitHubHost(official))
            return new(false, [], AppUpdateFailure.InvalidResponse);

        try
        {
            var mirror = AppUpdateChannel.RewriteDownloadUrl(official, mirrorMode, customMirrorPrefix);
            using var lease = routes.Acquire();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                using var direct = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                if (mirror != official) direct.CancelAfter(TimeSpan.FromSeconds(5));
                var result = await FetchFromAsync(official, null, direct.Token).ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested();
                if (result.Succeeded || mirror == official) return result;
            }
            catch (Exception ex) when (mirror != official && !timeout.IsCancellationRequested)
            {
                Log.Debug("Announcement request failed ({Reason}), retrying via mirror.", NetworkFailure.Classify(ex).Reason);
            }
            timeout.Token.ThrowIfCancellationRequested();
            return await FetchFromAsync(mirror, AppUpdateChannel.ResolveMirrorPrefix(mirrorMode, customMirrorPrefix),
                timeout.Token).ConfigureAwait(false);

            async Task<AppAnnouncementFetchResult> FetchFromAsync(Uri target, string? prefix, CancellationToken token)
            {
                using var response = await AppUpdateChannel.GetAsync(lease, target,
                    uri => AppUpdateChannel.IsAllowedTarget(uri, prefix), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!response.IsSuccessStatusCode)
                    return new(false, [], AppUpdateFailure.Http, response.StatusCode);
                await response.Content.LoadIntoBufferAsync(256 * 1024, token).ConfigureAwait(false);
                string json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                bool parsed = TryParseAnnouncements(json, currentVersion, DateTimeOffset.UtcNow, preferChinese, out var items);
                token.ThrowIfCancellationRequested();
                return parsed ? new(true, items) : new(false, [], AppUpdateFailure.InvalidResponse);
            }
        }
        catch (Exception ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failure = ex switch
            {
                OperationCanceledException or TimeoutException => AppUpdateFailure.Timeout,
                NetworkFailure or HttpRequestException or IOException => AppUpdateFailure.Network,
                _ => AppUpdateFailure.Unexpected
            };
            Log.Debug("Could not retrieve announcements ({Reason}).", failure);
            return new(false, [], failure);
        }
    }
}

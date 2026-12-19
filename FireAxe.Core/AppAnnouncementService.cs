using Serilog;
using System.Globalization;
using System.Text.Json;

namespace FireAxe;

public sealed record AppAnnouncement(string Id, string Severity, string Title, string Body, string? LinkUrl, string? LinkText);

public static class AppAnnouncementService
{
    public const string DefaultAnnouncementsUrl = "https://gist.githubusercontent.com/HadwinOFE/9f7b681cb9ff15ae260feb06f839ddb4/raw/announcements.json";

    public static IReadOnlyList<AppAnnouncement> ParseAnnouncements(
        string json, AppVersion currentVersion, DateTimeOffset nowUtc, bool preferChinese)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number
                || !schema.TryGetInt32(out int version) || version != 1
                || !root.TryGetProperty("announcements", out var items) || items.ValueKind != JsonValueKind.Array)
                return [];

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
            return result;
        }
        catch (JsonException)
        {
            Log.Debug("Invalid announcements JSON.");
            return [];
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
        if (!Uri.TryCreate(urlOverride ?? DefaultAnnouncementsUrl, UriKind.Absolute, out var official)
            || !AppUpdateChannel.IsAllowedGitHubHost(official)) return [];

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
                return await FetchFromAsync(official, null, direct.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (mirror != official && !timeout.IsCancellationRequested)
            {
                Log.Debug("Announcement request failed ({Reason}), retrying via mirror.", NetworkFailure.Classify(ex).Reason);
                return await FetchFromAsync(mirror, AppUpdateChannel.ResolveMirrorPrefix(mirrorMode, customMirrorPrefix),
                    timeout.Token).ConfigureAwait(false);
            }

            async Task<IReadOnlyList<AppAnnouncement>> FetchFromAsync(Uri target, string? prefix, CancellationToken token)
            {
                using var response = await AppUpdateChannel.GetAsync(lease, target,
                    uri => AppUpdateChannel.IsAllowedTarget(uri, prefix), token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(256 * 1024, token).ConfigureAwait(false);
                string json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                return ParseAnnouncements(json, currentVersion, DateTimeOffset.UtcNow, preferChinese);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("Could not retrieve announcements ({Reason}).", NetworkFailure.Classify(ex).Reason);
            return [];
        }
    }
}

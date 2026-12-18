using System.Text;
using System.Text.RegularExpressions;

namespace FireAxe;

public sealed record WorkshopDependency(ulong Id, PublishedFileDetails? Details, bool Verified)
{
    public bool Available => Details is { HasGameId: true, IsCollection: false, FileType: null or 0 }
        && !string.IsNullOrWhiteSpace(Details.FileUrl);
}

public sealed record WorkshopDependencies(IReadOnlyList<WorkshopDependency> Items, bool Truncated)
{
    public const int MaxItems = 100;
    public const int MaxDepth = 5;
    private const int PageLimit = 512 * 1024;
    private static readonly SemaphoreSlim PageGate = new(3);
    public bool Incomplete => Truncated || Items.Any(item => !item.Verified || !item.Available);

    public static async Task<WorkshopDependencies> ResolveAsync(ulong id, HttpClient client, string? key, CancellationToken token, bool useThirdParty = false)
    {
        var seen = new HashSet<ulong> { id };
        var items = new List<WorkshopDependency>();
        List<ulong> level = [id];
        bool truncated = false;
        for (int depth = 0; level.Count != 0; depth++)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult> results;
            try
            {
                results = await PublishedFileUtils.GetPublishedFileDetailsAsync(level, client, key, token, includeChildren: true, useThirdParty: useThirdParty)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NetworkFailure or HttpRequestException or IOException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                foreach (ulong pending in level) items.Add(new(pending, null, false));
                break;
            }

            var resolved = await Task.WhenAll(level.Select(async current =>
            {
                var result = results[current];
                var details = result.IsSucceeded ? result.Content : null;
                var item = new WorkshopDependency(current, details, false);
                if (!item.Available) return (item, children: Array.Empty<ulong>());
                var ids = details!.ChildIds ?? [];
                if (details.ChildCount == ids.Count)
                    return (item with { Verified = true }, children: ids.ToArray());

                var page = await ReadPageAsync(current, client, token).ConfigureAwait(false);
                bool verified = page is not null && (details.ChildCount is null || details.ChildCount == page.Count)
                    && ids.All(page.Contains);
                return (item with { Verified = verified }, children: ids.Union(page ?? []).ToArray());
            })).ConfigureAwait(false);

            level = [];
            foreach (var (item, children) in resolved)
            {
                items.Add(item);
                foreach (ulong child in children)
                {
                    if (seen.Contains(child)) continue;
                    if (depth >= MaxDepth || seen.Count >= MaxItems)
                    {
                        truncated = true;
                        break;
                    }
                    seen.Add(child);
                    level.Add(child);
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return new(items, truncated);
    }

    private static async Task<IReadOnlyList<ulong>?> ReadPageAsync(ulong id, HttpClient client, CancellationToken token)
    {
        await PageGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}&l=english");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/126.0.0.0 Safari/537.36");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Host is not (null or "steamcommunity.com"))
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            byte[] buffer = new byte[PageLimit];
            int read = await stream.ReadAtLeastAsync(buffer, PageLimit, false, timeout.Token).ConfigureAwait(false);
            return ParsePage(Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (Exception ex) when (ex is NetworkFailure or HttpRequestException or IOException or OperationCanceledException or RegexMatchTimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
        finally { PageGate.Release(); }
    }

    private static readonly Regex Tags = new(
        """<!--[\s\S]*?-->|<(?:script|style)\b[^>]*>[\s\S]*?</(?:script|style)>|</?(?:div|a)\b[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
    private static readonly Regex Link = new(
        """\shref\s*=\s*["']https://steamcommunity\.com/(?:workshop|sharedfiles)/filedetails/\?id=(\d+)["']""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static IReadOnlyList<ulong>? ParsePage(string html)
    {
        // Only the bounded RequiredItems section is authoritative. Descriptions
        // and related collections can contain arbitrary workshop links.
        int depth = 0;
        bool title = false, sidebar = false, suspicious = false;
        List<ulong> ids = [];
        foreach (Match match in Tags.Matches(html))
        {
            string tag = match.Value.Replace('\'', '"');
            if (tag.StartsWith("<div", StringComparison.OrdinalIgnoreCase))
            {
                if (depth > 0) { depth++; continue; }
                title |= tag.Contains("class=\"workshopItemTitle\"");
                sidebar |= tag.Contains("class=\"creatorsBlock\"") || tag.Contains("class=\"workshopItemDetails\"");
                bool container = tag.Contains(" class=\"requiredItemsContainer\"");
                bool section = tag.Contains(" id=\"RequiredItems\"");
                if (container && section) depth = 1;
                else suspicious |= tag.Contains("requiredItem", StringComparison.OrdinalIgnoreCase);
            }
            else if (depth > 0 && tag.StartsWith("</div", StringComparison.OrdinalIgnoreCase))
            {
                if (--depth == 0) return ids.Count > 0 ? ids.Distinct().ToArray() : null;
            }
            else if (depth > 0 && tag.StartsWith("<a", StringComparison.OrdinalIgnoreCase))
            {
                if (!ulong.TryParse(Link.Match(tag).Groups[1].Value, out ulong child) || child == 0) return null;
                ids.Add(child);
            }
        }
        return depth == 0 && !suspicious && title && sidebar && html.Contains("</html>", StringComparison.OrdinalIgnoreCase)
            ? [] : null;
    }
}

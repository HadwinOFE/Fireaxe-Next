using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace FireAxe;

public enum WorkshopDependencyVerificationReason
{
    None = 0, Verified, FieldsMissing, PageTimeout, NetworkUnreachable, ChildCountMismatch, PageUnparseable, Truncated, PendingDetails, VersionChanged
}

public enum WorkshopDependencyLookupStatus { Succeeded, Unverified, Unavailable }

public sealed record WorkshopDependency(
    ulong Id,
    PublishedFileDetails? Details,
    bool Verified,
    WorkshopDependencyLookupStatus LookupStatus = WorkshopDependencyLookupStatus.Succeeded,
    string? FallbackTitle = null,
    NetworkError? FailureReason = null,
    HttpStatusCode? FailureStatus = null)
{
    public WorkshopDependencyVerificationReason VerificationReason { get; init; }
    public WorkshopMetadataFailureKind? FailureKind { get; init; }
    public bool Available => Details is { HasGameId: true, IsCollection: false, FileType: null or 0 }
        && WorkshopMetadataAccumulator.Downloadable(Details);
    public bool CanAdd => Available || LookupStatus == WorkshopDependencyLookupStatus.Unverified;
    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(Details?.Title) ? Details.Title.Trim()
        : !string.IsNullOrWhiteSpace(FallbackTitle) ? FallbackTitle
        : Id.ToString();
}

public sealed record WorkshopDependencies(IReadOnlyList<WorkshopDependency> Items, bool Truncated)
{
    public const int MaxItems = 100;
    public const int MaxDepth = 5;
    internal const int MaxFallbackTitleLength = 120;
    private const int PageLimit = 512 * 1024;
    private static readonly SemaphoreSlim PageGate = new(3);
    private static readonly IReadOnlyDictionary<ulong, string> EmptyTitles = new Dictionary<ulong, string>();
    public bool Incomplete => Truncated || Items.Any(item => !item.Verified || !item.Available);

    public static async Task<WorkshopDependencies> ResolveAsync(ulong id, HttpClient client, string? key, CancellationToken token, bool useThirdParty = false,
        IProgress<WorkshopDependencyProgressSnapshot>? progress = null, Guid sessionId = default, int attemptId = 1,
        WorkshopMetadataQueryOptions? metadataOptions = null)
    {
        if (sessionId == default) sessionId = Guid.NewGuid();
        metadataOptions ??= new(UseThirdParty: useThirdParty, Priority: WorkshopMetadataSourcePriority.ThirdPartyFirst);
        var reporter = progress is null ? null : new DependencyReporter(id, sessionId, attemptId, progress);
        var context = new DependencyQueryContext(sessionId, attemptId, metadataOptions, key, WorkshopQueryPurpose.Dependencies, reporter);
        if (reporter != null) reporter.FrozenConfig = context.Config;
        reporter?.Switch(WorkshopDependencyStage.Starting);
        try
        {
            var result = await DiscoverAsync(id, client, key, token, useThirdParty, reporter, metadataOptions, context,
                reporter is null ? null : reporter.MarkStageFailed).ConfigureAwait(false);
            reporter?.Switch(WorkshopDependencyStage.Finalizing);
            token.ThrowIfCancellationRequested();
            reporter?.Switch(WorkshopDependencyStage.Completed);
            return result;
        }
        catch (OperationCanceledException)
        {
            reporter?.Switch(WorkshopDependencyStage.Cancelled);
            throw;
        }
    }

    private static async Task<WorkshopDependencies> DiscoverAsync(ulong id, HttpClient client, string? key,
        CancellationToken token, bool useThirdParty, DependencyReporter? reporter, WorkshopMetadataQueryOptions? metadataOptions, DependencyQueryContext context,
        Action<WorkshopDependencyStage>? onStageFailed = null)
    {
        var seen = new HashSet<ulong> { id };
        var items = new List<WorkshopDependency>();
        var discoveredTitles = new Dictionary<ulong, string>();
        List<ulong> level = [id];
        bool truncated = false;
        for (int depth = 0; level.Count != 0; depth++)
        {
            token.ThrowIfCancellationRequested();
            context.BeginLayer(depth);
            reporter?.Batch(level, WorkshopDependencyNodeState.Querying);
            var results = new Dictionary<ulong, GetPublishedFileDetailsResult>(level.Count);
            var batches = context.CanUseAnonymousAffinity
                ? level.GroupBy(context.ShouldPreferAnonymous).Select(g => (Ids: g.ToArray(), PreferAnonymous: g.Key)).ToArray()
                : [(Ids: level.ToArray(), PreferAnonymous: false)];
            bool levelFailed = false;
            for (int batchIndex = 0; batchIndex < batches.Length; batchIndex++)
            {
                var (batchIds, preferAnon) = batches[batchIndex];
                context.SetBatchAnonymousAffinity(preferAnon);
                try
                {
                    var batchResults = await PublishedFileUtils.GetPublishedFileDetailsForDependenciesAsync(batchIds, client, key, token, includeChildren: true, useThirdParty: useThirdParty,
                        metadataOptions: metadataOptions,
                        onStage: reporter is null ? null : reporter.Switch,
                        onProbe: current => reporter?.Update(new(current, null, false), reading: true),
                        onLog: reporter is null ? null : reporter.AppendLog, onStageFailed: onStageFailed, context: context)
                        .ConfigureAwait(false);
                    foreach (var pair in batchResults)
                        results[pair.Key] = pair.Value;
                }
                catch (Exception ex) when (ex is NetworkFailure or HttpRequestException or IOException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    var nf = ex as NetworkFailure ?? NetworkFailure.Classify(ex);
                    foreach (var remaining in batches.Skip(batchIndex))
                    {
                        foreach (ulong pending in remaining.Ids)
                        {
                            items.Add(new(pending, null, false, WorkshopDependencyLookupStatus.Unverified,
                                discoveredTitles.GetValueOrDefault(pending), nf.Reason, nf.Status));
                            reporter?.Update(items[^1]);
                        }
                    }
                    levelFailed = true;
                    break;
                }
            }
            if (levelFailed) break;

            async Task<(WorkshopDependency item, ulong[] children, IReadOnlyDictionary<ulong, string> childTitles, bool anonVerifiedChildren)> ResolveItemAsync(ulong current)
            {
                var result = results[current];
                long started = Environment.TickCount64;
                void PageEvent(bool verified, NetworkError? error, HttpStatusCode? status)
                {
                    bool failed = error is not null and not NetworkError.InvalidContent;
                    context.Record(WorkshopDependencyStage.ReadingWorkshopPage,
                        failed ? WorkshopProviderOutcomeKind.Failed : verified ? WorkshopProviderOutcomeKind.Succeeded
                            : WorkshopProviderOutcomeKind.Unverified, [current], started,
                        completed: verified ? 1 : 0, failed: failed ? 1 : 0, error: error, status: status);
                }
                var details = result.IsSucceeded ? result.Content : null;
                var fallbackTitle = discoveredTitles.GetValueOrDefault(current);
                var item = new WorkshopDependency(current, details, false) { FailureKind = result.FailureKind };
                if (result.IsSucceeded)
                {
                    if (details is not { HasGameId: true, IsCollection: false, FileType: null or 0 })
                        return (item with { LookupStatus = WorkshopDependencyLookupStatus.Unavailable }, children: Array.Empty<ulong>(), childTitles: EmptyTitles, anonVerifiedChildren: false);

                    if (!item.Available)
                        item = item with
                        {
                            LookupStatus = WorkshopDependencyLookupStatus.Unverified,
                            FailureKind = result.FailureKind ?? WorkshopMetadataFailureKind.PendingDetails
                        };

                    var ids = details.ChildIds ?? [];
                    if (details.ChildIds != null && details.ChildCount == ids.Count)
                        return (item with { Verified = true, VerificationReason = WorkshopDependencyVerificationReason.Verified }, children: ids.ToArray(), childTitles: EmptyTitles,
                            anonVerifiedChildren: context.IsAnonymousVerifiedParent(current));

                    reporter?.Update(item, reading: true);
                    var pageResult = await ReadPageAsync(current, client, token).ConfigureAwait(false);
                    var page = pageResult.Parsed?.Children;
                    bool verified = page is not null && (details.ChildCount is null || details.ChildCount == page.Count)
                        && ids.All(page.Contains);
                    PageEvent(verified, pageResult.FailureReason, pageResult.FailureStatus);
                    if (page is null || pageResult.FailureReason != null)
                        onStageFailed?.Invoke(WorkshopDependencyStage.ReadingWorkshopPage);
                    return (item with
                    {
                        Verified = verified,
                        VerificationReason = verified ? WorkshopDependencyVerificationReason.Verified
                            : page != null ? WorkshopDependencyVerificationReason.ChildCountMismatch
                            : PageFailure(pageResult),
                        FailureReason = pageResult.FailureReason, FailureStatus = pageResult.FailureStatus
                    }, children: ids.Union(page ?? []).ToArray(),
                        childTitles: pageResult.Parsed?.ChildTitles ?? EmptyTitles, anonVerifiedChildren: false);
                }

                if (result.FailureReason is NetworkError.Configuration or NetworkError.ProxyAuthentication or NetworkError.ProxyConnection)
                    return (item with { LookupStatus = WorkshopDependencyLookupStatus.Unverified, FallbackTitle = fallbackTitle,
                        FailureReason = result.FailureReason }, children: Array.Empty<ulong>(), childTitles: EmptyTitles, anonVerifiedChildren: false);

                if (result.Status == GetPublishedFileDetailsResultStatus.InvalidPublishedFileId
                    || result.FailureKind == WorkshopMetadataFailureKind.AccessRestricted)
                    return (item with { LookupStatus = WorkshopDependencyLookupStatus.Unavailable, FallbackTitle = fallbackTitle,
                        FailureStatus = result.FailureStatus },
                        children: Array.Empty<ulong>(), childTitles: EmptyTitles, anonVerifiedChildren: false);

                // Reuse the workshop page HTML already fetched during the result-9
                // probe so we never hit Steam Community twice for the same item.
                if (result.WorkshopPageChecked)
                {
                    if (result.WorkshopPageHtml is not { } html)
                        return (item with
                        {
                            LookupStatus = WorkshopDependencyLookupStatus.Unverified,
                            VerificationReason = PageFailure(new(null, false, result.FailureReason, result.FailureStatus)),
                            FallbackTitle = fallbackTitle,
                            FailureReason = result.FailureReason,
                            FailureStatus = result.FailureStatus
                        }, children: Array.Empty<ulong>(), childTitles: EmptyTitles, anonVerifiedChildren: false);

                    var parsed = ParsePageDetails(html);
                    PageEvent(parsed.Children != null, result.FailureReason, result.FailureStatus);
                    if (parsed.Children == null) onStageFailed?.Invoke(WorkshopDependencyStage.ReadingWorkshopPage);
                    return (item with
                    {
                        LookupStatus = WorkshopDependencyLookupStatus.Unverified,
                        VerificationReason = parsed.Children == null ? WorkshopDependencyVerificationReason.PageUnparseable
                            : WorkshopDependencyVerificationReason.FieldsMissing,
                        FallbackTitle = parsed.Title ?? fallbackTitle,
                        FailureReason = result.FailureReason,
                        FailureStatus = result.FailureStatus
                    }, children: (parsed.Children ?? []).ToArray(), childTitles: parsed.ChildTitles, anonVerifiedChildren: false);
                }

                // Details lookup failed without running the page probe (e.g., HTTP 500):
                // fetch the page once to extract RequiredItems and a fallback title.
                reporter?.Update(item, reading: true);
                var fallbackPage = await ReadPageAsync(current, client, token).ConfigureAwait(false);
                PageEvent(fallbackPage.Parsed?.Children != null, fallbackPage.FailureReason, fallbackPage.FailureStatus);
                if (fallbackPage.Parsed?.Children is null || fallbackPage.FailureReason != null)
                    onStageFailed?.Invoke(WorkshopDependencyStage.ReadingWorkshopPage);
                if (fallbackPage.ConfirmedMissing)
                    return (item with { LookupStatus = WorkshopDependencyLookupStatus.Unavailable, FallbackTitle = fallbackTitle,
                        FailureStatus = fallbackPage.FailureStatus },
                        children: Array.Empty<ulong>(), childTitles: EmptyTitles, anonVerifiedChildren: false);

                return (item with
                {
                    LookupStatus = WorkshopDependencyLookupStatus.Unverified,
                    VerificationReason = fallbackPage.Parsed?.Children is null ? PageFailure(fallbackPage)
                        : WorkshopDependencyVerificationReason.FieldsMissing,
                    FallbackTitle = fallbackPage.Parsed?.Title ?? fallbackTitle,
                    FailureReason = fallbackPage.FailureReason ?? result.FailureReason,
                    FailureStatus = fallbackPage.FailureStatus ?? result.FailureStatus
                }, children: (fallbackPage.Parsed?.Children ?? []).ToArray(),
                    childTitles: fallbackPage.Parsed?.ChildTitles ?? EmptyTitles, anonVerifiedChildren: false);
            }

            var resolved = await Task.WhenAll(level.Select(ResolveItemAsync)).ConfigureAwait(false);

            level = [];
            foreach (var (item, children, childTitles, anonVerifiedChildren) in resolved)
            {
                items.Add(item);
                foreach (var (childId, childTitle) in childTitles)
                    discoveredTitles.TryAdd(childId, childTitle);
                if (anonVerifiedChildren)
                    context.PreferAnonymousForChildren(children);
                foreach (ulong child in children)
                {
                    if (seen.Contains(child)) continue;
                    if (depth >= MaxDepth || seen.Count >= MaxItems)
                    {
                        truncated = true;
                        items[^1] = item with { VerificationReason = WorkshopDependencyVerificationReason.Truncated };
                        break;
                    }
                    seen.Add(child);
                    level.Add(child);
                }
            }
            reporter?.CompleteLevel(resolved.Select(entry => (entry.item, entry.children, entry.childTitles)).ToArray(), seen, discoveredTitles);
            if (level.Count > 0) reporter?.Batch(level, WorkshopDependencyNodeState.Queued);
        }
        token.ThrowIfCancellationRequested();
        return new(items, truncated);
    }

    internal sealed record WorkshopPageParseResult(
        IReadOnlyList<ulong>? Children,
        string? Title,
        IReadOnlyDictionary<ulong, string> ChildTitles);

    private readonly record struct PageReadResult(
        WorkshopPageParseResult? Parsed,
        bool ConfirmedMissing,
        NetworkError? FailureReason = null,
        HttpStatusCode? FailureStatus = null);

    private static WorkshopDependencyVerificationReason PageFailure(PageReadResult page) => page.FailureReason switch
    {
        NetworkError.Timeout => WorkshopDependencyVerificationReason.PageTimeout,
        NetworkError.Network or NetworkError.Tls or NetworkError.ProxyConnection or NetworkError.ProxyAuthentication
            or NetworkError.Service or NetworkError.Configuration or NetworkError.RateLimited =>
            WorkshopDependencyVerificationReason.NetworkUnreachable,
        NetworkError.InvalidContent => WorkshopDependencyVerificationReason.PageUnparseable,
        _ when page.Parsed != null => WorkshopDependencyVerificationReason.PageUnparseable,
        _ when page.FailureStatus != null => WorkshopDependencyVerificationReason.NetworkUnreachable,
        _ => WorkshopDependencyVerificationReason.FieldsMissing
    };

    private static async Task<PageReadResult> ReadPageAsync(ulong id, HttpClient client, CancellationToken token)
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
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(null, ConfirmedMissing: true, FailureStatus: response.StatusCode);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                return new(null, ConfirmedMissing: false, NetworkError.ProxyAuthentication, response.StatusCode);
            if (!response.IsSuccessStatusCode)
                return new(null, ConfirmedMissing: false, NetworkError.Service, response.StatusCode);
            if (response.RequestMessage?.RequestUri?.Host is not (null or "steamcommunity.com"))
                return new(null, ConfirmedMissing: false, NetworkError.InvalidContent);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            byte[] buffer = new byte[PageLimit];
            int read = await stream.ReadAtLeastAsync(buffer, PageLimit, false, timeout.Token).ConfigureAwait(false);
            string html = Encoding.UTF8.GetString(buffer, 0, read);
            if (html.Contains("error_ctn", StringComparison.Ordinal))
                return new(null, ConfirmedMissing: true);
            return new(ParsePageDetails(html), ConfirmedMissing: false);
        }
        catch (Exception ex) when (ex is NetworkFailure or HttpRequestException or IOException or OperationCanceledException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            if (ex is RegexMatchTimeoutException)
                return new(null, ConfirmedMissing: false, NetworkError.InvalidContent);
            var nf = ex as NetworkFailure ?? NetworkFailure.Classify(ex);
            return new(null, ConfirmedMissing: false, nf.Reason, nf.Status);
        }
        finally { PageGate.Release(); }
    }

    private static readonly Regex Tags = new(
        """<!--[\s\S]*?-->|<(?:script|style)\b[^>]*>[\s\S]*?</(?:script|style)>|</?(?:div|a)\b[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));
    private static readonly Regex Link = new(
        """\shref\s*=\s*["']https://steamcommunity\.com/(?:workshop|sharedfiles)/filedetails/\?id=(\d+)["']""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PageTitleRegex = new(
        """<div\b[^>]*\bclass\s*=\s*["'][^"']*\bworkshopItemTitle\b[^"']*["'][^>]*>([\s\S]*?)</div>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    private static readonly Regex HtmlTagRegex = new(
        """<[^>]+>""",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static string? SanitizeTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string stripped;
        try
        {
            stripped = HtmlTagRegex.Replace(raw, " ");
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
        string decoded = WebUtility.HtmlDecode(stripped);
        var builder = new StringBuilder(Math.Min(decoded.Length, MaxFallbackTitleLength + 1));
        bool pendingSpace = false;
        foreach (char c in decoded)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                if (builder.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                if (builder.Length >= MaxFallbackTitleLength) break;
                builder.Append(' ');
                pendingSpace = false;
            }
            if (builder.Length >= MaxFallbackTitleLength) break;
            builder.Append(c);
        }
        string result = builder.ToString().TrimEnd();
        return result.Length == 0 ? null : result;
    }

    internal static IReadOnlyList<ulong>? ParsePage(string html) => ParsePageDetails(html).Children;

    internal static WorkshopPageParseResult ParsePageDetails(string html)
    {
        string? pageTitle = null;
        try
        {
            var titleMatch = PageTitleRegex.Match(html);
            if (titleMatch.Success)
                pageTitle = SanitizeTitle(titleMatch.Groups[1].Value);
        }
        catch (RegexMatchTimeoutException) { }

        // Only the bounded RequiredItems section is authoritative. Descriptions
        // and related collections can contain arbitrary workshop links.
        int depth = 0;
        bool title = false, sidebar = false, suspicious = false;
        List<ulong> ids = [];
        var childTitles = new Dictionary<ulong, string>();
        ulong? activeChildId = null;
        int activeLinkEnd = 0;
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
                if (--depth == 0)
                    return new(ids.Count > 0 ? ids.Distinct().ToArray() : null, pageTitle, childTitles);
            }
            else if (depth > 0 && tag.StartsWith("<a", StringComparison.OrdinalIgnoreCase))
            {
                if (!ulong.TryParse(Link.Match(tag).Groups[1].Value, out ulong child) || child == 0)
                    return new(null, pageTitle, childTitles);
                ids.Add(child);
                activeChildId = child;
                activeLinkEnd = match.Index + match.Length;
            }
            else if (depth > 0 && activeChildId is { } childId && tag.StartsWith("</a", StringComparison.OrdinalIgnoreCase))
            {
                if (match.Index > activeLinkEnd)
                {
                    string? clean = SanitizeTitle(html[activeLinkEnd..match.Index]);
                    if (clean is not null) childTitles.TryAdd(childId, clean);
                }
                activeChildId = null;
            }
        }
        IReadOnlyList<ulong>? empty = depth == 0 && !suspicious && title && sidebar && html.Contains("</html>", StringComparison.OrdinalIgnoreCase)
            ? [] : null;
        return new(empty, pageTitle, childTitles);
    }
}

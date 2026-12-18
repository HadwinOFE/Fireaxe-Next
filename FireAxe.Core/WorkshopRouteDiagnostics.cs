using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;

namespace FireAxe;

public enum RouteProbeStage
{
    SteamApi,
    WorkshopPage,
    PreviewCdn,
    VpkCdn,
    ThirdPartyApi
}

public enum RouteProbeOutcomeKind
{
    Succeeded,
    Failed,
    Skipped,
    Cancelled
}

public enum RouteDiagnosticsRunMode
{
    Both,
    Direct,
    Proxy
}

public sealed record StageProbeResult(
    RouteProbeStage Stage,
    RouteProbeOutcomeKind Kind,
    long Milliseconds,
    NetworkError? Error = null,
    HttpStatusCode? Status = null,
    int BytesRead = 0);

public sealed record WorkshopItemRouteResult(
    ulong PublishedFileId,
    StageProbeResult SteamApi,
    StageProbeResult WorkshopPage,
    StageProbeResult PreviewCdn,
    StageProbeResult VpkCdn,
    StageProbeResult? ThirdPartyApi = null)
{
    public StageProbeResult GetStage(RouteProbeStage stage) => stage switch
    {
        RouteProbeStage.SteamApi => SteamApi,
        RouteProbeStage.WorkshopPage => WorkshopPage,
        RouteProbeStage.PreviewCdn => PreviewCdn,
        RouteProbeStage.VpkCdn => VpkCdn,
        RouteProbeStage.ThirdPartyApi => ThirdPartyApi ?? new StageProbeResult(RouteProbeStage.ThirdPartyApi, RouteProbeOutcomeKind.Skipped, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
    };
}

public sealed record RouteProfileResult(
    string Label,
    ProxyMode Mode,
    IReadOnlyList<WorkshopItemRouteResult> Items);

public sealed record WorkshopRouteDiagnosticReport(
    DateTimeOffset TimestampUtc,
    string? IspLabel,
    IReadOnlyList<ulong> SampleIds,
    IReadOnlyList<RouteProfileResult> Profiles);

public sealed record RouteDiagnosticsCliOptions(
    RouteDiagnosticsRunMode RunMode,
    ProxyMode ProxyProfileMode,
    Uri? CustomProxyEndpoint,
    string? IspLabel,
    IReadOnlyList<ulong> SampleIds,
    string? OutputPath,
    bool IncludeThirdParty = false);

public static class RouteDiagnosticsCliParser
{
    public static bool TryParse(
        string[] args,
        out RouteDiagnosticsCliOptions? options,
        out bool showHelp,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        options = null;
        showHelp = false;
        error = null;

        var runMode = RouteDiagnosticsRunMode.Both;
        ProxyMode? explicitProxyMode = null;
        Uri? customProxyEndpoint = null;
        string? ispLabel = null;
        IReadOnlyList<ulong> sampleIds = WorkshopRouteDiagnostics.DefaultSampleIds;
        string? outputPath = null;
        bool includeThirdParty = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h" or "/?")
            {
                showHelp = true;
                return true;
            }
            if (string.Equals(arg, "--include-thirdparty", StringComparison.OrdinalIgnoreCase))
            {
                includeThirdParty = true;
                continue;
            }

            if (!TryReadOptionValue(args, ref i, arg, out string? value, out error))
            {
                return false;
            }

            switch (arg.ToLowerInvariant())
            {
                case "--isp":
                    ispLabel = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                    break;

                case "--ids":
                    if (!TryParseIds(value!, out var parsedIds, out error))
                    {
                        return false;
                    }
                    sampleIds = parsedIds;
                    break;

                case "--mode":
                    if (string.Equals(value, "both", StringComparison.OrdinalIgnoreCase))
                    {
                        runMode = RouteDiagnosticsRunMode.Both;
                    }
                    else if (string.Equals(value, "direct", StringComparison.OrdinalIgnoreCase))
                    {
                        runMode = RouteDiagnosticsRunMode.Direct;
                    }
                    else if (string.Equals(value, "proxy", StringComparison.OrdinalIgnoreCase))
                    {
                        runMode = RouteDiagnosticsRunMode.Proxy;
                    }
                    else
                    {
                        error = $"不支持的 --mode 值：{value}（可选：both | direct | proxy）。";
                        return false;
                    }
                    break;

                case "--proxy-mode":
                    if (string.Equals(value, "system", StringComparison.OrdinalIgnoreCase))
                    {
                        explicitProxyMode = ProxyMode.System;
                    }
                    else if (string.Equals(value, "custom", StringComparison.OrdinalIgnoreCase))
                    {
                        explicitProxyMode = ProxyMode.Custom;
                    }
                    else
                    {
                        error = $"不支持的 --proxy-mode 值：{value}（可选：system | custom）。";
                        return false;
                    }
                    break;

                case "--proxy":
                    if (!ProxyRoute.TryParse(value, out var endpoint) || endpoint is null)
                    {
                        error = "无效的 --proxy 地址：仅支持 http://host[:port]/，且不得包含内嵌凭据、查询参数或片段。";
                        return false;
                    }
                    customProxyEndpoint = endpoint;
                    break;

                case "--out":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        error = "--out 输出路径不能为空。";
                        return false;
                    }
                    outputPath = value.Trim();
                    break;

                default:
                    error = $"未知参数：{arg}";
                    return false;
            }
        }

        ProxyMode resolvedProxyMode;
        if (explicitProxyMode == ProxyMode.System && customProxyEndpoint is not null)
        {
            error = "--proxy-mode system 与 --proxy 不能同时指定。";
            return false;
        }
        if (explicitProxyMode == ProxyMode.Custom && customProxyEndpoint is null)
        {
            error = "指定 --proxy-mode custom 时必须同时提供 --proxy <http://host[:port]>。";
            return false;
        }
        if (customProxyEndpoint is not null)
        {
            resolvedProxyMode = ProxyMode.Custom;
        }
        else
        {
            resolvedProxyMode = explicitProxyMode ?? ProxyMode.System;
        }

        options = new RouteDiagnosticsCliOptions(
            runMode,
            resolvedProxyMode,
            customProxyEndpoint,
            ispLabel,
            sampleIds,
            outputPath,
            includeThirdParty);
        return true;
    }

    private static bool TryReadOptionValue(string[] args, ref int index, string optionName, out string? value, out string? error)
    {
        value = null;
        error = null;
        if (index + 1 >= args.Length)
        {
            error = $"参数 {optionName} 缺少取值。";
            return false;
        }
        value = args[++index];
        return true;
    }

    private static bool TryParseIds(string raw, out IReadOnlyList<ulong> ids, out string? error)
    {
        ids = [];
        error = null;
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            error = "--ids 至少需要提供一个有效的正整数工坊 ID。";
            return false;
        }

        var list = new List<ulong>(parts.Length);
        var seen = new HashSet<ulong>();
        foreach (var part in parts)
        {
            if (!ulong.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0)
            {
                error = $"无效的工坊 ID：{part}";
                return false;
            }
            if (seen.Add(id))
            {
                list.Add(id);
            }
        }
        ids = list;
        return true;
    }
}

public static class WorkshopRouteDiagnostics
{
    public const int ProbePrefixBytes = 65536;

    public static IReadOnlyList<ulong> DefaultSampleIds { get; } =
    [
        PublishedFileUtils.SteamApiKeyTestPublishedFileId
    ];

    internal static readonly TimeSpan SteamApiBudget = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan WorkshopPageBudget = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan PreviewCdnBudget = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan VpkCdnBudget = TimeSpan.FromSeconds(20);

    internal static bool IsSteamPreviewImage(Uri uri) =>
        uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo == "" &&
        (uri.Host.Equals("images.steamusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".steamusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("steamuserimages-a.akamaihd.net", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase));

    public static Task<RouteProfileResult> RunProfileAsync(
        string label,
        ProxyMode mode,
        IProxyGenerationProvider provider,
        IReadOnlyList<ulong>? sampleIds = null,
        CancellationToken ct = default)
        => RunProfileAsync(label, mode, provider, sampleIds, includeThirdParty: false, ct);

    public static async Task<RouteProfileResult> RunProfileAsync(
        string label,
        ProxyMode mode,
        IProxyGenerationProvider provider,
        IReadOnlyList<ulong>? sampleIds,
        bool includeThirdParty,
        CancellationToken ct = default)
    {
        using var transport = new DownloaderTransport(new());
        return await RunProfileAsync(
            label,
            mode,
            provider,
            sampleIds ?? DefaultSampleIds,
            transport,
            PublishedFileUtils.LegacyEndpoint,
            id => $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}",
            IsSteamPreviewImage,
            ConnectionDiagnostics.IsSteamFile,
            ct,
            includeThirdParty,
            SteamWorkshopDownloaderMetadataSource.DefaultEndpoint).ConfigureAwait(false);
    }

    internal static async Task<RouteProfileResult> RunProfileAsync(
        string label,
        ProxyMode mode,
        IProxyGenerationProvider provider,
        IReadOnlyList<ulong> sampleIds,
        IVpkTransport transport,
        string steamApiEndpoint,
        Func<ulong, string> workshopPageUrlFactory,
        Func<Uri, bool> previewPolicy,
        Func<Uri, bool> vpkPolicy,
        CancellationToken ct,
        bool includeThirdParty = false,
        string? thirdPartyEndpoint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(sampleIds);
        ArgumentNullException.ThrowIfNull(transport);

        var items = new List<WorkshopItemRouteResult>(sampleIds.Count);
        foreach (ulong id in sampleIds)
        {
            ct.ThrowIfCancellationRequested();
            var itemResult = await ProbeItemAsync(
                id,
                provider,
                transport,
                steamApiEndpoint,
                workshopPageUrlFactory(id),
                previewPolicy,
                vpkPolicy,
                includeThirdParty,
                thirdPartyEndpoint ?? SteamWorkshopDownloaderMetadataSource.DefaultEndpoint,
                ct).ConfigureAwait(false);
            items.Add(itemResult);
        }
        return new RouteProfileResult(label, mode, items);
    }

    private static async Task<WorkshopItemRouteResult> ProbeItemAsync(
        ulong publishedFileId,
        IProxyGenerationProvider provider,
        IVpkTransport transport,
        string steamApiEndpoint,
        string workshopPageUrl,
        Func<Uri, bool> previewPolicy,
        Func<Uri, bool> vpkPolicy,
        bool includeThirdParty,
        string thirdPartyEndpoint,
        CancellationToken ct)
    {
        using var lease = provider.Acquire();

        var (steamResult, previewUrlRaw, fileUrlRaw) = await ProbeSteamApiAsync(
            publishedFileId, lease, steamApiEndpoint, ct).ConfigureAwait(false);

        var pageResult = await ProbeWorkshopPageAsync(
            publishedFileId, lease, workshopPageUrl, ct).ConfigureAwait(false);

        var previewResult = string.IsNullOrWhiteSpace(previewUrlRaw) || steamResult.Kind != RouteProbeOutcomeKind.Succeeded
            ? new StageProbeResult(RouteProbeStage.PreviewCdn, RouteProbeOutcomeKind.Skipped, 0)
            : await ProbePreviewCdnAsync(previewUrlRaw, lease, previewPolicy, ct).ConfigureAwait(false);

        var vpkResult = string.IsNullOrWhiteSpace(fileUrlRaw) || steamResult.Kind != RouteProbeOutcomeKind.Succeeded
            ? new StageProbeResult(RouteProbeStage.VpkCdn, RouteProbeOutcomeKind.Skipped, 0)
            : await ProbeVpkCdnAsync(fileUrlRaw, lease, transport, vpkPolicy, ct).ConfigureAwait(false);

        StageProbeResult? thirdPartyResult = includeThirdParty
            ? await ProbeThirdPartyApiAsync(publishedFileId, lease, thirdPartyEndpoint, previewPolicy, ct).ConfigureAwait(false)
            : null;

        return new WorkshopItemRouteResult(publishedFileId, steamResult, pageResult, previewResult, vpkResult, thirdPartyResult);
    }

    private static async Task<(StageProbeResult Result, string? PreviewUrl, string? FileUrl)> ProbeSteamApiAsync(
        ulong publishedFileId,
        IProxyLease lease,
        string steamApiEndpoint,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SteamApiBudget);
        var token = timeout.Token;
        try
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["itemcount"] = "1",
                ["publishedfileids[0]"] = publishedFileId.ToString(CultureInfo.InvariantCulture)
            });
            using var response = await lease.Http.PostAsync(steamApiEndpoint, body, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return (new(RouteProbeStage.SteamApi, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.ProxyAuthentication, response.StatusCode), null, null);
            }
            if (!response.IsSuccessStatusCode)
            {
                return (new(RouteProbeStage.SteamApi, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.Service, response.StatusCode), null, null);
            }

            string jsonText = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var json = JObject.Parse(jsonText);
            var data = json.SelectToken("response.publishedfiledetails[0]") as JObject;
            if (data is null
                || (ulong?)data["publishedfileid"] != publishedFileId
                || (int?)data["result"] != 1)
            {
                return (new(RouteProbeStage.SteamApi, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.InvalidContent), null, null);
            }

            var appToken = data.GetValue("consumer_app_id") ?? data.GetValue("consumer_appid");
            if (appToken is not null && (appToken.Type != JTokenType.Integer || (int)appToken != 550))
            {
                return (new(RouteProbeStage.SteamApi, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.InvalidContent), null, null);
            }

            string? previewUrl = data["preview_url"]?.ToString();
            string? fileUrl = data["file_url"]?.ToString();
            if (string.IsNullOrEmpty(fileUrl))
            {
                fileUrl = data["url"]?.ToString();
            }

            return (
                new(RouteProbeStage.SteamApi, RouteProbeOutcomeKind.Succeeded, clock.ElapsedMilliseconds, BytesRead: Encoding.UTF8.GetByteCount(jsonText)),
                previewUrl,
                fileUrl);
        }
        catch (Exception ex)
        {
            return (ClassifyFailure(RouteProbeStage.SteamApi, ex, clock.ElapsedMilliseconds, timeout.IsCancellationRequested, ct), null, null);
        }
    }

    private static async Task<StageProbeResult> ProbeWorkshopPageAsync(
        ulong publishedFileId,
        IProxyLease lease,
        string workshopPageUrl,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(WorkshopPageBudget);
        var token = timeout.Token;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, workshopPageUrl);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            using var response = await lease.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return new(RouteProbeStage.WorkshopPage, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.ProxyAuthentication, response.StatusCode);
            }
            if (!response.IsSuccessStatusCode)
            {
                return new(RouteProbeStage.WorkshopPage, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.Service, response.StatusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var (bytes, totalRead) = await ReadUpToAsync(stream, ProbePrefixBytes, token).ConfigureAwait(false);
            string html = Encoding.UTF8.GetString(bytes, 0, totalRead);
            if (html.Contains("error_ctn", StringComparison.Ordinal)
                || !html.Contains($"sharedfiles/filedetails/?id={publishedFileId}", StringComparison.Ordinal))
            {
                return new(RouteProbeStage.WorkshopPage, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.InvalidContent);
            }

            return new(RouteProbeStage.WorkshopPage, RouteProbeOutcomeKind.Succeeded, clock.ElapsedMilliseconds, BytesRead: totalRead);
        }
        catch (Exception ex)
        {
            return ClassifyFailure(RouteProbeStage.WorkshopPage, ex, clock.ElapsedMilliseconds, timeout.IsCancellationRequested, ct);
        }
    }

    private static async Task<StageProbeResult> ProbePreviewCdnAsync(
        string previewUrlRaw,
        IProxyLease lease,
        Func<Uri, bool> previewPolicy,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        if (!Uri.TryCreate(previewUrlRaw, UriKind.Absolute, out var uri) || !previewPolicy(uri))
        {
            return new(RouteProbeStage.PreviewCdn, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.InvalidContent);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PreviewCdnBudget);
        var token = timeout.Token;
        try
        {
            using var response = await lease.Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return new(RouteProbeStage.PreviewCdn, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.ProxyAuthentication, response.StatusCode);
            }
            if (!response.IsSuccessStatusCode)
            {
                return new(RouteProbeStage.PreviewCdn, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.Service, response.StatusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var (_, totalRead) = await ReadUpToAsync(stream, ProbePrefixBytes, token).ConfigureAwait(false);
            if (totalRead <= 0)
            {
                return new(RouteProbeStage.PreviewCdn, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.InvalidContent);
            }

            return new(RouteProbeStage.PreviewCdn, RouteProbeOutcomeKind.Succeeded, clock.ElapsedMilliseconds, BytesRead: totalRead);
        }
        catch (Exception ex)
        {
            return ClassifyFailure(RouteProbeStage.PreviewCdn, ex, clock.ElapsedMilliseconds, timeout.IsCancellationRequested, ct);
        }
    }

    private static async Task<StageProbeResult> ProbeVpkCdnAsync(
        string fileUrlRaw,
        IProxyLease lease,
        IVpkTransport transport,
        Func<Uri, bool> vpkPolicy,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        if (!Uri.TryCreate(fileUrlRaw, UriKind.Absolute, out var uri) || !vpkPolicy(uri))
        {
            return new(RouteProbeStage.VpkCdn, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.InvalidContent);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(VpkCdnBudget);
        var token = timeout.Token;
        try
        {
            int read = await transport.ReadSampleAsync(lease, uri, ProbePrefixBytes, token).ConfigureAwait(false);
            if (read <= 0)
            {
                return new(RouteProbeStage.VpkCdn, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.InvalidContent);
            }
            return new(RouteProbeStage.VpkCdn, RouteProbeOutcomeKind.Succeeded, clock.ElapsedMilliseconds, BytesRead: read);
        }
        catch (Exception ex)
        {
            return ClassifyFailure(RouteProbeStage.VpkCdn, ex, clock.ElapsedMilliseconds, timeout.IsCancellationRequested, ct);
        }
    }

    private static async Task<StageProbeResult> ProbeThirdPartyApiAsync(
        ulong publishedFileId,
        IProxyLease lease,
        string thirdPartyEndpoint,
        Func<Uri, bool> previewPolicy,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SteamApiBudget);
        var token = timeout.Token;
        try
        {
            string payload = string.Create(CultureInfo.InvariantCulture, $"[{publishedFileId}]");
            using var request = new HttpRequestMessage(HttpMethod.Post, thirdPartyEndpoint)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var response = await lease.Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return new(RouteProbeStage.ThirdPartyApi, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.ProxyAuthentication, response.StatusCode);
            }
            if (!response.IsSuccessStatusCode)
            {
                return new(RouteProbeStage.ThirdPartyApi, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, NetworkError.Service, response.StatusCode);
            }

            string jsonText = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var parsed = SteamWorkshopDownloaderMetadataSource.ParseResponse(jsonText, publishedFileId, previewPolicy);
            if (parsed.Status != OptionalMetadataFetchStatus.Succeeded)
            {
                return new(RouteProbeStage.ThirdPartyApi, RouteProbeOutcomeKind.Failed, clock.ElapsedMilliseconds, parsed.Error ?? NetworkError.InvalidContent);
            }

            return new(RouteProbeStage.ThirdPartyApi, RouteProbeOutcomeKind.Succeeded, clock.ElapsedMilliseconds, BytesRead: Encoding.UTF8.GetByteCount(jsonText));
        }
        catch (Exception ex)
        {
            return ClassifyFailure(RouteProbeStage.ThirdPartyApi, ex, clock.ElapsedMilliseconds, timeout.IsCancellationRequested, ct);
        }
    }

    private static async Task<(byte[] Buffer, int TotalRead)> ReadUpToAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[maxBytes];
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            totalRead += read;
        }
        return (buffer, totalRead);
    }

    private static StageProbeResult ClassifyFailure(
        RouteProbeStage stage,
        Exception ex,
        long elapsedMs,
        bool stageTimedOut,
        CancellationToken callerCt)
    {
        if (callerCt.IsCancellationRequested)
        {
            return new(stage, RouteProbeOutcomeKind.Cancelled, elapsedMs);
        }
        if (stageTimedOut)
        {
            return new(stage, RouteProbeOutcomeKind.Failed, elapsedMs, NetworkError.Timeout);
        }
        if (ex is Newtonsoft.Json.JsonException or FormatException or OverflowException)
        {
            return new(stage, RouteProbeOutcomeKind.Failed, elapsedMs, NetworkError.InvalidContent);
        }
        var nf = NetworkFailure.Classify(ex);
        return new(stage, RouteProbeOutcomeKind.Failed, elapsedMs, nf.Reason, nf.Status);
    }

    public static string FormatMarkdownReport(WorkshopRouteDiagnosticReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var utc8 = report.TimestampUtc.ToOffset(TimeSpan.FromHours(8));
        string isp = string.IsNullOrWhiteSpace(report.IspLabel) ? "未指定" : report.IspLabel.Trim();
        string idList = string.Join(", ", report.SampleIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));

        sb.AppendLine("# FireAxe Next 国内工坊四维度网络诊断报告");
        sb.AppendLine();
        sb.AppendLine($"- **采样时间 (UTC+8)**：`{utc8:yyyy-MM-dd HH:mm:ss}`");
        sb.AppendLine($"- **运营商 / 网络环境**：{isp}");
        sb.AppendLine($"- **公开样本 ID（共 {report.SampleIds.Count} 项）**：`{idList}`");
        sb.AppendLine("- **脱敏声明**：本报告仅记录公开样本 ID、路由模式、HTTP 状态码、错误分类与耗时，不包含代理地址、账号密码、Steam API 密钥或完整 URL。");
        sb.AppendLine();
        sb.AppendLine("## 一、四维度汇总对比");
        sb.AppendLine();
        sb.AppendLine("| 路线 | 阶段 | 成功 / 总数 | 跳过 | P50 耗时 (ms) | 平均耗时 (ms) | 失败原因分布 |");
        sb.AppendLine("|---|---|---:|---:|---:|---:|---|");

        bool hasThirdParty = report.Profiles.Any(p => p.Items.Any(i => i.ThirdPartyApi is not null));
        RouteProbeStage[] stages = hasThirdParty
            ? [
                RouteProbeStage.SteamApi,
                RouteProbeStage.WorkshopPage,
                RouteProbeStage.PreviewCdn,
                RouteProbeStage.VpkCdn,
                RouteProbeStage.ThirdPartyApi
              ]
            : [
                RouteProbeStage.SteamApi,
                RouteProbeStage.WorkshopPage,
                RouteProbeStage.PreviewCdn,
                RouteProbeStage.VpkCdn
              ];

        foreach (var profile in report.Profiles)
        {
            foreach (var stage in stages)
            {
                var results = profile.Items.Select(item => item.GetStage(stage)).ToList();
                int total = results.Count;
                int succeeded = results.Count(r => r.Kind == RouteProbeOutcomeKind.Succeeded);
                int skipped = results.Count(r => r.Kind == RouteProbeOutcomeKind.Skipped);
                var measured = results.Where(r => r.Kind is RouteProbeOutcomeKind.Succeeded or RouteProbeOutcomeKind.Failed)
                    .Select(r => r.Milliseconds)
                    .OrderBy(ms => ms)
                    .ToList();

                string p50 = measured.Count == 0 ? "-" : Percentile50(measured).ToString(CultureInfo.InvariantCulture);
                string avg = measured.Count == 0 ? "-" : Math.Round(measured.Average()).ToString(CultureInfo.InvariantCulture);

                var failures = results
                    .Where(r => r.Kind == RouteProbeOutcomeKind.Failed)
                    .GroupBy(r => FormatSafeError(r.Error, r.Status))
                    .Select(g => $"{g.Key} ×{g.Count()}");
                string failSummary = string.Join("; ", failures);
                if (string.IsNullOrEmpty(failSummary))
                {
                    failSummary = results.Any(r => r.Kind == RouteProbeOutcomeKind.Cancelled) ? "已取消" : "-";
                }

                sb.AppendLine($"| {profile.Label} | {StageName(stage)} | {succeeded}/{total} | {skipped} | {p50} | {avg} | {failSummary} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## 二、分阶段诊断结论");
        sb.AppendLine();
        foreach (var profile in report.Profiles)
        {
            sb.AppendLine($"- **{profile.Label}**：{BuildProfileVerdict(profile)}");
        }

        sb.AppendLine();
        sb.AppendLine("## 三、逐项探测明细");
        sb.AppendLine();
        sb.AppendLine(hasThirdParty
            ? "| 路线 | 工坊 ID | Steam API | 工坊网页 | 封面 CDN | VPK CDN (64 KiB) | 第三方 API |"
            : "| 路线 | 工坊 ID | Steam API | 工坊网页 | 封面 CDN | VPK CDN (64 KiB) |");
        sb.AppendLine(hasThirdParty
            ? "|---|---|---|---|---|---|---|"
            : "|---|---|---|---|---|---|");

        foreach (var profile in report.Profiles)
        {
            foreach (var item in profile.Items)
            {
                sb.AppendLine(hasThirdParty
                    ? $"| {profile.Label} | `{item.PublishedFileId}` | {FormatCell(item.SteamApi)} | {FormatCell(item.WorkshopPage)} | {FormatCell(item.PreviewCdn)} | {FormatCell(item.VpkCdn)} | {FormatCell(item.GetStage(RouteProbeStage.ThirdPartyApi))} |"
                    : $"| {profile.Label} | `{item.PublishedFileId}` | {FormatCell(item.SteamApi)} | {FormatCell(item.WorkshopPage)} | {FormatCell(item.PreviewCdn)} | {FormatCell(item.VpkCdn)} |");
            }
        }

        return sb.ToString();
    }

    private static string BuildProfileVerdict(RouteProfileResult profile)
    {
        int total = profile.Items.Count;
        if (total == 0)
        {
            return "无测试样本。";
        }

        int apiOk = profile.Items.Count(i => i.SteamApi.Kind == RouteProbeOutcomeKind.Succeeded);
        int pageOk = profile.Items.Count(i => i.WorkshopPage.Kind == RouteProbeOutcomeKind.Succeeded);
        int previewOk = profile.Items.Count(i => i.PreviewCdn.Kind == RouteProbeOutcomeKind.Succeeded);
        int vpkOk = profile.Items.Count(i => i.VpkCdn.Kind == RouteProbeOutcomeKind.Succeeded);
        int vpkFail = profile.Items.Count(i => i.VpkCdn.Kind == RouteProbeOutcomeKind.Failed);
        bool vpkTimeout = profile.Items.Any(i => i.VpkCdn.Kind == RouteProbeOutcomeKind.Failed && i.VpkCdn.Error == NetworkError.Timeout);

        if (apiOk == total && pageOk == total && previewOk == total && vpkOk == total)
        {
            return $"四阶段全部畅通（{total}/{total}）。";
        }

        if (apiOk > 0 && vpkFail > 0)
        {
            string vpkDesc = vpkTimeout ? "VPK CDN 存在超时或失败" : "VPK CDN 传输失败";
            return $"已查到详情（Steam API {apiOk}/{total}），但 {vpkDesc}（VPK CDN {vpkOk}/{total}，封面 CDN {previewOk}/{total}，工坊网页 {pageOk}/{total}）。";
        }

        if (apiOk == 0 && pageOk > 0)
        {
            return $"Steam API 完全不可达（0/{total}），但工坊网页仍可访问（{pageOk}/{total}）；无法取得 CDN 链接故封面与 VPK 阶段跳过。";
        }

        if (apiOk == 0 && pageOk == 0)
        {
            return $"Steam API（0/{total}）与工坊网页（0/{total}）均受阻，请重点对比代理路线或排查网络出口。";
        }

        return $"Steam API {apiOk}/{total}、工坊网页 {pageOk}/{total}、封面 CDN {previewOk}/{total}、VPK CDN {vpkOk}/{total}。";
    }

    private static string StageName(RouteProbeStage stage) => stage switch
    {
        RouteProbeStage.SteamApi => "Steam API",
        RouteProbeStage.WorkshopPage => "工坊网页",
        RouteProbeStage.PreviewCdn => "封面 CDN",
        RouteProbeStage.VpkCdn => "VPK CDN",
        RouteProbeStage.ThirdPartyApi => "第三方 API",
        _ => stage.ToString()
    };

    private static string FormatCell(StageProbeResult result) => result.Kind switch
    {
        RouteProbeOutcomeKind.Succeeded => $"成功 ({result.Milliseconds} ms)",
        RouteProbeOutcomeKind.Skipped => "跳过",
        RouteProbeOutcomeKind.Cancelled => "已取消",
        _ => $"失败: {FormatSafeError(result.Error, result.Status)} ({result.Milliseconds} ms)"
    };

    private static string FormatSafeError(NetworkError? error, HttpStatusCode? status)
    {
        string name = error?.ToString() ?? "Unknown";
        return status is { } code ? $"{name}({(int)code})" : name;
    }

    private static long Percentile50(IReadOnlyList<long> sorted)
    {
        int mid = sorted.Count / 2;
        if ((sorted.Count & 1) == 1)
        {
            return sorted[mid];
        }
        return (sorted[mid - 1] + sorted[mid]) / 2;
    }
}

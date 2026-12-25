using System;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace FireAxe;

public static class PublishedFileUtils
{
    private static readonly Regex s_publishedFileIdLinkRegex = new(@"steamcommunity\.com/(?:sharedfiles|workshop)/filedetails/\?.*id=(\d+)");

    public const int MaxDetailsBatchSize = 50;
    private const int WorkshopPageProbeMaxBytes = 256 * 1024;
    private const int WorkshopPageProbeChunkBytes = 16 * 1024;
    private const int WorkshopPageProbeOverlapBytes = 256;

    private static readonly SemaphoreSlim s_steamApiGate = new(4, 4);
    private static readonly SemaphoreSlim s_workshopPageGate = new(3, 3);

    internal static TimeSpan TransientRetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    public static async Task<GetPublishedFileDetailsResult> GetPublishedFileDetailsAsync(ulong publishedFileId, HttpClient httpClient, CancellationToken cancellationToken, bool useThirdParty = false)
    {
        return await GetPublishedFileDetailsAsync(publishedFileId, httpClient, null, cancellationToken, useThirdParty).ConfigureAwait(false);
    }

    public static async Task<GetPublishedFileDetailsResult> GetPublishedFileDetailsAsync(ulong publishedFileId, HttpClient httpClient, string? steamApiKey, CancellationToken cancellationToken, bool useThirdParty = false,
        WorkshopMetadataQueryOptions? metadataOptions = null)
    {
        var results = await GetPublishedFileDetailsAsync([publishedFileId], httpClient, steamApiKey, cancellationToken, useThirdParty: useThirdParty, metadataOptions: metadataOptions).ConfigureAwait(false);
        return results[publishedFileId];
    }

    public static Task<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>> GetPublishedFileDetailsAsync(
        IEnumerable<ulong> publishedFileIds,
        HttpClient httpClient,
        CancellationToken cancellationToken,
        bool useThirdParty = false)
    {
        return GetPublishedFileDetailsAsync(publishedFileIds, httpClient, null, cancellationToken, useThirdParty: useThirdParty);
    }

    public static Task<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>> GetPublishedFileDetailsAsync(
        IEnumerable<ulong> publishedFileIds,
        HttpClient httpClient,
        string? steamApiKey,
        CancellationToken cancellationToken,
        bool includeChildren = false,
        bool useThirdParty = false,
        WorkshopMetadataQueryOptions? metadataOptions = null)
    {
        return GetPublishedFileDetailsCoreAsync(publishedFileIds, httpClient, steamApiKey, cancellationToken,
            includeChildren: includeChildren, useThirdParty: useThirdParty, captureFailedPageHtml: false, metadataOptions);
    }

    internal static Task<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>> GetPublishedFileDetailsForDependenciesAsync(
        IEnumerable<ulong> publishedFileIds,
        HttpClient httpClient,
        string? steamApiKey,
        CancellationToken cancellationToken,
        bool includeChildren = true,
        bool useThirdParty = false,
        WorkshopMetadataQueryOptions? metadataOptions = null,
        Action<WorkshopDependencyStage>? onStage = null,
        Action<ulong>? onProbe = null,
        WorkshopProgressLogHandler? onLog = null,
        Action<WorkshopDependencyStage>? onStageFailed = null)
    {
        return GetPublishedFileDetailsCoreAsync(publishedFileIds, httpClient, steamApiKey, cancellationToken,
            includeChildren: includeChildren, useThirdParty: useThirdParty, captureFailedPageHtml: true, metadataOptions, onStage, onProbe, onLog, onStageFailed);
    }

    private static async Task<IReadOnlyDictionary<ulong, GetPublishedFileDetailsResult>> GetPublishedFileDetailsCoreAsync(
        IEnumerable<ulong> publishedFileIds,
        HttpClient httpClient,
        string? steamApiKey,
        CancellationToken cancellationToken,
        bool includeChildren,
        bool useThirdParty,
        bool captureFailedPageHtml,
        WorkshopMetadataQueryOptions? metadataOptions = null,
        Action<WorkshopDependencyStage>? onStage = null,
        Action<ulong>? onProbe = null,
        WorkshopProgressLogHandler? onLog = null,
        Action<WorkshopDependencyStage>? onStageFailed = null)
    {
        ArgumentNullException.ThrowIfNull(publishedFileIds);
        ArgumentNullException.ThrowIfNull(httpClient);

        var uniqueIds = publishedFileIds.Distinct().ToArray();
        var results = new Dictionary<ulong, GetPublishedFileDetailsResult>(uniqueIds.Length);
        if (uniqueIds.Length == 0)
        {
            return results;
        }

        var options = metadataOptions ?? new(UseThirdParty: useThirdParty, Priority: WorkshopMetadataSourcePriority.ThirdPartyFirst);
        foreach (var batch in uniqueIds.Chunk(MaxDetailsBatchSize))
        {
            var attempted = new HashSet<WorkshopDependencyStage>();
            void ReportStage(WorkshopDependencyStage stage)
            {
                attempted.Add(stage);
                onStage?.Invoke(stage);
            }
            void Failed(WorkshopDependencyStage stage)
            {
                if (attempted.Contains(stage)) onStageFailed?.Invoke(stage);
            }

            var restricted = new HashSet<ulong>();
            var failures = new Dictionary<ulong, GetPublishedFileDetailsResult>();
            var missing = new HashSet<ulong>();
            NetworkFailure? keyedFailure = null;
            var purpose = includeChildren ? WorkshopQueryPurpose.Dependencies : options.Purpose;
            var accumulated = batch.ToDictionary(id => id, _ => new WorkshopMetadataAccumulator(purpose));
            ulong[] Pending() => batch.Where(id => !accumulated[id].Complete && !restricted.Contains(id)).ToArray();

            void Merge(Dictionary<ulong, (PublishedFileDetails? Content, bool ApiSaysInvalid)> parsed)
            {
                foreach (var (id, value) in parsed)
                {
                    if (restricted.Contains(id)) continue;
                    if (value.Content != null) accumulated[id].Merge(value.Content);
                    else if (value.ApiSaysInvalid) missing.Add(id);
                }
            }

            async Task AnonymousAsync()
            {
                if (!options.UseSteamAnonymous || options.AnonymousClient == null || options.Lease == null) return;
                var ids = Pending();
                if (ids.Length == 0) return;
                ReportStage(WorkshopDependencyStage.QueryingSteamAnonymous);
                var replies = await options.AnonymousClient.GetPublishedFileDetailsAsync(ids, options.Lease,
                    includeChildren, cancellationToken, onLog).ConfigureAwait(false);
                if (ids.Any(id => !replies.TryGetValue(id, out var reply) ||
                    reply.FailureKind == WorkshopMetadataFailureKind.SteamAnonymousFailed || reply.FailureReason != null))
                    Failed(WorkshopDependencyStage.QueryingSteamAnonymous);
                foreach (var id in ids)
                {
                    if (!replies.TryGetValue(id, out var reply)) continue;
                    if (reply.FailureKind == WorkshopMetadataFailureKind.AccessRestricted) restricted.Add(id);
                    else if (reply.IsSucceeded) accumulated[id].Merge(reply.Content);
                    else
                    {
                        failures[id] = reply;
                        if (reply.Status == GetPublishedFileDetailsResultStatus.InvalidPublishedFileId) missing.Add(id);
                        else if (reply.FailureKind == WorkshopMetadataFailureKind.PendingDetails) missing.Remove(id);
                    }
                }
            }

            async Task ThirdPartyAsync()
            {
                if (!options.UseThirdParty) return;
                var ids = Pending();
                if (ids.Length == 0) return;
                var replies = new Dictionary<ulong, GetPublishedFileDetailsResult>();
                await FetchThirdPartyAsync(ids, httpClient, replies, cancellationToken, onStage: ReportStage).ConfigureAwait(false);
                if (replies.Count < ids.Length) Failed(WorkshopDependencyStage.QueryingThirdParty);
                foreach (var (id, reply) in replies) accumulated[id].Merge(reply.Content);
            }

            if (options.Priority == WorkshopMetadataSourcePriority.ThirdPartyFirst)
                await ThirdPartyAsync().ConfigureAwait(false);
            var chunk = Pending();
            if (chunk.Length > 0 && !string.IsNullOrWhiteSpace(steamApiKey) && !IsSteamApiKeyRejected(steamApiKey))
            {
                try
                {
                    Merge(await FetchBatchDetailsWithApiKeyAsync(chunk, steamApiKey, httpClient, cancellationToken,
                        includeChildren, restricted, ReportStage).ConfigureAwait(false));
                    if (IsSteamApiKeyRejected(steamApiKey)) Failed(WorkshopDependencyStage.QueryingSteamApiKey);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    Failed(WorkshopDependencyStage.QueryingSteamApiKey);
                    keyedFailure = new NetworkFailure(NetworkError.Timeout);
                }
                catch (NetworkFailure nf)
                {
                    Failed(WorkshopDependencyStage.QueryingSteamApiKey);
                    if (nf.Reason is NetworkError.Configuration or NetworkError.ProxyAuthentication or NetworkError.ProxyConnection)
                    {
                        foreach (var id in uniqueIds)
                            results.TryAdd(id, new(null, GetPublishedFileDetailsResultStatus.Failed, nf.Reason, nf.Status, WorkshopFailureStage.DetailsApi));
                        return results;
                    }
                    keyedFailure = nf;
                    Log.Warning("Steam keyed details failed ({Error}), continuing enabled sources.", nf.Reason);
                }
            }

            bool early = options.Priority == WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp;
            if (early) await AnonymousAsync().ConfigureAwait(false);
            NetworkFailure? legacyFailure = null;
            var fallbackIds = Pending();
            if (fallbackIds.Length > 0)
            {
                var legacy = await FetchBatchDetailsLegacyAsync(fallbackIds, httpClient, cancellationToken, restricted, ReportStage).ConfigureAwait(false);
                if (legacy.Failure != null) Failed(WorkshopDependencyStage.QueryingSteamApiPublic);
                legacyFailure = legacy.Failure;
                missing.Clear();
                Merge(legacy.Parsed);
            }
            if (!early) await AnonymousAsync().ConfigureAwait(false);
            if (options.Priority != WorkshopMetadataSourcePriority.ThirdPartyFirst)
                await ThirdPartyAsync().ConfigureAwait(false);
            foreach (var id in restricted)
                results[id] = new(null, GetPublishedFileDetailsResultStatus.Failed, failureKind: WorkshopMetadataFailureKind.AccessRestricted);

            legacyFailure ??= keyedFailure;
            foreach (ulong id in batch)
            {
                if (restricted.Contains(id)) continue;
                // Preserve partial metadata for display and dependency page recovery.
                if (accumulated[id].Details is { } details)
                {
                    results[id] = new(details, GetPublishedFileDetailsResultStatus.Succeeded,
                        failureKind: purpose == WorkshopQueryPurpose.Download && !accumulated[id].Complete
                            ? WorkshopMetadataFailureKind.PendingDetails : null);
                    continue;
                }
                var anonymous = failures.GetValueOrDefault(id);
                bool apiSaysInvalid = missing.Contains(id) && anonymous?.FailureKind != WorkshopMetadataFailureKind.PendingDetails;
                var kind = anonymous?.FailureKind ?? (apiSaysInvalid ? WorkshopMetadataFailureKind.LegacyResultNotFound
                    : keyedFailure?.Reason == NetworkError.Timeout || legacyFailure?.Reason == NetworkError.Timeout ? WorkshopMetadataFailureKind.SteamApiTimeout
                    : !string.IsNullOrWhiteSpace(steamApiKey) && IsSteamApiKeyRejected(steamApiKey) ? WorkshopMetadataFailureKind.ApiKeyRejected
                    : options.UseThirdParty ? WorkshopMetadataFailureKind.ThirdPartyFailed : WorkshopMetadataFailureKind.PendingDetails);
                var status = GetPublishedFileDetailsResultStatus.Failed;
                if (apiSaysInvalid)
                {
                    status = GetPublishedFileDetailsResultStatus.InvalidPublishedFileId;
                }

                NetworkError? failureReason = null;
                HttpStatusCode? failureStatus = null;
                WorkshopFailureStage? failureStage = null;

                bool workshopPageChecked = false;
                string? workshopPageHtml = null;

                if (apiSaysInvalid)
                {
                    // NOTE: The Steam Web API reports some existing workshop items as
                    // result 9 (not found); see ktxiaok/FireAxe issue #21. Verify the
                    // item against its workshop page before calling the ID invalid.
                    bool? exists;
                    NetworkFailure? pageFailure;
                    if (captureFailedPageHtml)
                    {
                        onStage?.Invoke(WorkshopDependencyStage.ReadingWorkshopPage);
                        onProbe?.Invoke(id);
                        (exists, pageFailure, workshopPageHtml) = await FetchWorkshopPageForProbeAndParseAsync(id, httpClient, cancellationToken).ConfigureAwait(false);
                        workshopPageChecked = true;
                        if (pageFailure != null) onStageFailed?.Invoke(WorkshopDependencyStage.ReadingWorkshopPage);
                    }
                    else
                    {
                        (exists, pageFailure) = await CheckWorkshopPageExistsAsync(id, httpClient, cancellationToken).ConfigureAwait(false);
                    }
                    if (exists is false && captureFailedPageHtml)
                        failureStatus = pageFailure?.Status;
                    if (exists is not false)
                    {
                        status = GetPublishedFileDetailsResultStatus.Failed;
                        if (pageFailure is not null)
                        {
                            failureReason = pageFailure.Reason;
                            failureStatus = pageFailure.Status;
                            failureStage = WorkshopFailureStage.WorkshopPage;
                        }
                        Log.Information("The Steam Web API reported published file {PublishedFileId} as invalid, but the workshop page check did not confirm it (exists: {Exists}); treating the result as a failure instead.", id, exists);
                    }
                }
                else if (legacyFailure is not null)
                {
                    failureReason = legacyFailure.Reason;
                    failureStatus = legacyFailure.Status;
                    failureStage = WorkshopFailureStage.DetailsApi;
                }

                results[id] = new(null, status, failureReason ?? anonymous?.FailureReason, failureStatus, failureStage,
                    workshopPageChecked, workshopPageHtml, kind);
            }
        }

        return results;
    }

    public static async Task<bool> TestThirdPartyAsync(HttpClient client, CancellationToken token)
    {
        const ulong control = 2847580324;
        var results = new Dictionary<ulong, GetPublishedFileDetailsResult>();
        await FetchThirdPartyAsync([control], client, results, token, diagnostic: true).ConfigureAwait(false);
        return results.ContainsKey(control);
    }

    private static async Task FetchThirdPartyAsync(ulong[] ids, HttpClient client,
        Dictionary<ulong, GetPublishedFileDetailsResult> results, CancellationToken token,
        bool diagnostic = false, Action<WorkshopDependencyStage>? onStage = null)
    {
        // The application handler disables cookies. Never inherit credentials from a caller's defaults.
        var headers = client.DefaultRequestHeaders;
        if (headers.Contains("x-webapi-key") || headers.Contains("Cookie") || headers.Authorization != null) return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        JArray items;
        try
        {
            using var response = await SendWithTransientRetryAsync(client,
                () => new HttpRequestMessage(HttpMethod.Post, SteamWorkshopDownloaderMetadataSource.DefaultEndpoint)
                {
                    Content = new StringContent(JsonConvert.SerializeObject(ids), Encoding.UTF8, "application/json")
                }, HttpCompletionOption.ResponseHeadersRead, timeout.Token, onStage, WorkshopDependencyStage.QueryingThirdParty)
                .ConfigureAwait(false);
            if (diagnostic && response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                throw new NetworkFailure(NetworkError.ProxyAuthentication);
            if (!response.IsSuccessStatusCode) return;
            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
            items = JArray.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is NetworkFailure or HttpRequestException or IOException or OperationCanceledException
            or JsonException or InvalidOperationException)
        {
            token.ThrowIfCancellationRequested();
            if (diagnostic) throw NetworkFailure.Classify(ex);
            return;
        }

        ulong latestUpdate = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 86400;
        foreach (var item in items.OfType<JObject>())
        {
            token.ThrowIfCancellationRequested();
            if (!ulong.TryParse(item["publishedfileid"]?.ToString(), out var id) || !ids.Contains(id)
                || item["consumer_appid"]?.ToString() != "550"
                || !SteamWorkshopDownloaderMetadataSource.IsAllowedPublicOrUnlistedVisibility(item["visibility"])
                || item["banned"] is { } banned && (banned.Type != JTokenType.Boolean || (bool)banned))
                continue;

            try
            {
                var (details, _) = ParseDetailsElement(item);
                if (details is null || details.TimeUpdated == 0 || details.TimeUpdated > latestUpdate) continue;
                if (!details.IsCollection && (!Uri.TryCreate(details.FileUrl, UriKind.Absolute, out var file)
                    || !ConnectionDiagnostics.IsSteamFile(file))) continue;
                if (details.PreviewUrl.Length != 0 && (!Uri.TryCreate(details.PreviewUrl, UriKind.Absolute, out var preview)
                    || !ConnectionDiagnostics.IsPublicSteamPreview(preview))) continue;

                results.TryAdd(id, new(details, GetPublishedFileDetailsResultStatus.Succeeded));
            }
            catch (Exception ex) when (ex is JsonException or OverflowException or FormatException or ArgumentException or InvalidCastException)
            {
                // Leave just this malformed entry for Steam to resolve.
            }
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<WorkshopDependencyStage, long> s_cooldowns = new();

    internal static void ResetSourceCooldowns() => s_cooldowns.Clear();

    private static bool CoolingDown(WorkshopDependencyStage source) =>
        s_cooldowns.TryGetValue(source, out long until) && Environment.TickCount64 < until;

    private static async Task<HttpResponseMessage> SendWithTransientRetryAsync(
        HttpClient httpClient,
        Func<HttpRequestMessage> requestFactory,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken,
        Action<WorkshopDependencyStage>? onStage = null,
        WorkshopDependencyStage apiStage = WorkshopDependencyStage.QueryingSteamApi)
    {
        const int maxRetries = 2;
        for (int attempt = 0; ; attempt++)
        {
            HttpResponseMessage response;
            await s_steamApiGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (CoolingDown(apiStage)) throw new NetworkFailure(NetworkError.RateLimited, HttpStatusCode.TooManyRequests);
                onStage?.Invoke(apiStage);
                using var request = requestFactory();
                response = await httpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                s_steamApiGate.Release();
            }

            bool isTransient = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (!isTransient) return response;
            var retry = response.Headers.RetryAfter;
            var requested = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow;
            if (requested is { } wait && (wait > TimeSpan.FromSeconds(10) || attempt >= maxRetries && wait > TimeSpan.Zero))
            {
                long until = Environment.TickCount64 + (long)Math.Min(120000, wait.TotalMilliseconds);
                s_cooldowns.AddOrUpdate(apiStage, until, (_, old) => Math.Max(old, until));
                return response;
            }
            if (attempt >= maxRetries) return response;
            TimeSpan delay = requested is { } valid && valid > TimeSpan.Zero
                ? valid : TransientRetryBaseDelay * (1 << attempt);
            response.Dispose();
            if (delay > TimeSpan.Zero)
            {
                onStage?.Invoke(WorkshopDependencyStage.WaitingRetry);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static HttpRequestMessage CreateKeyedRequest(string url, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-webapi-key", key);
        return request;
    }

    private static async Task<Dictionary<ulong, (PublishedFileDetails? Content, bool ApiSaysInvalid)>> FetchBatchDetailsWithApiKeyAsync(
        IReadOnlyList<ulong> publishedFileIds,
        string steamApiKey,
        HttpClient httpClient,
        CancellationToken cancellationToken,
        bool includeChildren, HashSet<ulong> restricted,
        Action<WorkshopDependencyStage>? onStage = null)
    {
        try
        {
            var urlBuilder = new StringBuilder(256);
            urlBuilder.Append("https://api.steampowered.com/IPublishedFileService/GetDetails/v1/?includetags=true");
            if (includeChildren) urlBuilder.Append("&includechildren=true");
            for (int i = 0; i < publishedFileIds.Count; i++)
            {
                urlBuilder.Append("&publishedfileids[").Append(i).Append("]=").Append(publishedFileIds[i]);
            }
            string url = urlBuilder.ToString();

            using var response = await SendWithTransientRetryAsync(
                httpClient,
                () => CreateKeyedRequest(url, steamApiKey),
                HttpCompletionOption.ResponseContentRead,
                cancellationToken, onStage, WorkshopDependencyStage.QueryingSteamApiKey).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired) throw new NetworkFailure(NetworkError.ProxyAuthentication);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    // An invalid or revoked key gets 401/403 (often an HTML error page).
                    // Remember the rejection so this key is not retried item after item.
                    // The key itself is never logged.
                    MarkSteamApiKeyRejected(steamApiKey);
                    Log.Information("GetDetails via Steam API key failed with HTTP status {StatusCode}; the key route is disabled for this key.", (int)response.StatusCode);
                }
                else
                {
                    throw new NetworkFailure(response.StatusCode == HttpStatusCode.TooManyRequests
                        ? NetworkError.RateLimited : NetworkError.Service, response.StatusCode);
                }
                return [];
            }

            var responseContentStr = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var parsed = ParseBatchDetailsResponse(responseContentStr, publishedFileIds, restricted);
            if (parsed.Count == 0 && publishedFileIds.Count > 0)
            {
                Log.Information("GetDetails via Steam API key returned no usable details for batch ({Count} items).", publishedFileIds.Count);
            }
            return parsed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NetworkFailure) { throw; }
        catch (HttpRequestException ex) when (NetworkFailure.Classify(ex).Reason is NetworkError.Tls or NetworkError.ProxyAuthentication or NetworkError.ProxyConnection)
        {
            throw NetworkFailure.Classify(ex);
        }
        catch (Exception ex)
        {
            throw ex is JsonException ? new NetworkFailure(NetworkError.InvalidContent) : NetworkFailure.Classify(ex);
        }
    }

    internal const string LegacyEndpoint = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";

    private static async Task<(Dictionary<ulong, (PublishedFileDetails? Content, bool ApiSaysInvalid)> Parsed, NetworkFailure? Failure)> FetchBatchDetailsLegacyAsync(
        IReadOnlyList<ulong> publishedFileIds,
        HttpClient httpClient,
        CancellationToken cancellationToken, HashSet<ulong> restricted,
        Action<WorkshopDependencyStage>? onStage = null)
    {
        try
        {
            var bodyBuilder = new StringBuilder(128);
            bodyBuilder.Append("itemcount=").Append(publishedFileIds.Count);
            for (int i = 0; i < publishedFileIds.Count; i++)
            {
                bodyBuilder.Append("&publishedfileids[").Append(i).Append("]=").Append(publishedFileIds[i]);
            }
            string formBody = bodyBuilder.ToString();

            using var response = await SendWithTransientRetryAsync(
                httpClient,
                () => new HttpRequestMessage(HttpMethod.Post, LegacyEndpoint)
                {
                    Content = new StringContent(formBody, Encoding.UTF8, "application/x-www-form-urlencoded"),
                },
                HttpCompletionOption.ResponseContentRead,
                cancellationToken, onStage, WorkshopDependencyStage.QueryingSteamApiPublic).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return ([], new NetworkFailure(NetworkError.ProxyAuthentication));
            }
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Steam legacy details request returned HTTP status {StatusCode}.", (int)response.StatusCode);
                return ([], new NetworkFailure(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? NetworkError.RateLimited : NetworkError.Service, response.StatusCode));
            }

            var responseContentStr = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return (ParseBatchDetailsResponse(responseContentStr, publishedFileIds, restricted), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            Log.Warning("Steam request failed ({Error})", NetworkError.Timeout);
            return ([], new NetworkFailure(NetworkError.Timeout));
        }
        catch (JsonException)
        {
            Log.Warning("Steam request failed ({Error})", NetworkError.InvalidContent);
            return ([], new NetworkFailure(NetworkError.InvalidContent));
        }
        catch (Exception ex)
        {
            var nf = NetworkFailure.Classify(ex);
            Log.Warning("Steam request failed ({Error})", nf.Reason);
            return ([], nf);
        }
    }

    internal static (PublishedFileDetails? Content, bool ApiSaysInvalid) ParseDetailsResponse(string responseContentStr)
    {
        var json = JObject.Parse(responseContentStr);
        if (json.TryGetValue("response", out var responseToken) && responseToken is JObject responseObj
            && responseObj.TryGetValue("publishedfiledetails", out var detailsToken) && detailsToken is JArray detailsArray
            && detailsArray.Count == 1
            && detailsArray[0] is JObject element)
        {
            return ParseDetailsElement(element);
        }
        return (null, false);
    }

    internal static Dictionary<ulong, (PublishedFileDetails? Content, bool ApiSaysInvalid)> ParseBatchDetailsResponse(
        string responseContentStr,
        IReadOnlyList<ulong> requestedIds, HashSet<ulong>? restricted = null)
    {
        var results = new Dictionary<ulong, (PublishedFileDetails? Content, bool ApiSaysInvalid)>(requestedIds.Count);
        var json = JObject.Parse(responseContentStr);
        if (!(json.TryGetValue("response", out var responseToken) && responseToken is JObject responseObj
            && responseObj.TryGetValue("publishedfiledetails", out var detailsToken) && detailsToken is JArray detailsArray))
        {
            return results;
        }

        foreach (var elementToken in detailsArray)
        {
            if (elementToken is not JObject element)
            {
                continue;
            }

            ulong? itemId = null;
            var idToken = element.GetValue("publishedfileid");
            if (idToken is { Type: JTokenType.String } && ulong.TryParse((string?)idToken, out ulong parsedStrId))
            {
                itemId = parsedStrId;
            }
            else if (idToken is { Type: JTokenType.Integer })
            {
                try
                {
                    itemId = (ulong)idToken;
                }
                catch
                {
                }
            }
            else if (requestedIds.Count == 1 && detailsArray.Count == 1)
            {
                itemId = requestedIds[0];
            }

            if (itemId is { } id && requestedIds.Contains(id))
            {
                if (element["result"]?.ToString() is "15" or "24" or "17"
                    || element["visibility"]?.ToString() is "1" or "2"
                    || element["banned"]?.Type == JTokenType.Boolean && (bool)element["banned"]!)
                {
                    restricted?.Add(id);
                    continue;
                }
                results[id] = ParseDetailsElement(element);
            }
        }

        return results;
    }

    private static (PublishedFileDetails? Content, bool ApiSaysInvalid) ParseDetailsElement(JObject element)
    {
        PublishedFileDetails? content = null;
        bool apiSaysInvalid = false;

        if (element.TryGetValue("result", out var resultTypeToken) && resultTypeToken.Type == JTokenType.Integer)
        {
            int resultType = (int)resultTypeToken;
            if (resultType == 1)
            {
                // NOTE: The legacy endpoint names this field
                // "consumer_app_id"; the key-based GetDetails
                // endpoint names it "consumer_appid". Accept
                // both, and accept a missing field (nothing
                // to contradict the result).
                var consumerAppIdToken = element.GetValue("consumer_app_id") ?? element.GetValue("consumer_appid");
                if (consumerAppIdToken is null || (consumerAppIdToken.Type == JTokenType.Integer && (int)consumerAppIdToken == 550))
                {
                    if (element["description"] is null && element["file_description"] is { Type: JTokenType.String } description)
                        element["description"] = description;
                    content = element.ToObject<PublishedFileDetails>();
                    if (content is { IsCollection: true })
                    {
                        // A collection has no VPK: its
                        // file_url (legacy endpoint) or
                        // url points at a preview image.
                        // Never expose it as a download
                        // URL (upstream issue #4).
                        element["file_url"] = "";
                        content = element.ToObject<PublishedFileDetails>();
                        // Clearing file_url removes the
                        // detection signal on the legacy
                        // endpoint; keep the verdict.
                        if (content is not null)
                        {
                            content.IsCollection = true;
                        }
                    }
                    else
                    {
                        // GetDetails may carry the download
                        // URL in "url" instead of "file_url".
                        var fileUrlToken = element.GetValue("file_url");
                        if ((fileUrlToken is null || (fileUrlToken.Type == JTokenType.String && string.IsNullOrEmpty((string?)fileUrlToken)))
                            && element.GetValue("url") is { Type: JTokenType.String } urlToken
                            && !string.IsNullOrEmpty((string?)urlToken))
                        {
                            element["file_url"] = urlToken;
                            content = element.ToObject<PublishedFileDetails>();
                        }
                    }
                    if (content is not null)
                    {
                        content.HasGameId = consumerAppIdToken is not null;
                        if (int.TryParse(element["num_children"]?.ToString(), out int count))
                            content.ChildCount = count;
                        if (content.ChildCount == 0 && element["children"] is null) content.ChildIds = [];
                        if (element["children"] is JArray children)
                        {
                            content.ChildIds = children.OfType<JObject>()
                                .Where(child => child["file_type"]?.ToString() is null or "0")
                                .OrderBy(child => int.TryParse(child["sortorder"]?.ToString(), out int order) ? order : int.MaxValue)
                                .Select(child => ulong.TryParse(child["publishedfileid"]?.ToString(), out ulong id) ? id : 0)
                                .Where(id => id > 0).Distinct().ToArray();
                            // An array alone cannot confirm that the service returned every child.
                            if (content.ChildIds.Count != children.Count) content.ChildCount = null;
                        }
                    }
                }
                else
                {
                    apiSaysInvalid = true;
                }
            }
            else if (resultType == 9)
            {
                apiSaysInvalid = true;
            }
        }
        return (content, apiSaysInvalid);
    }

    internal static async Task<(bool? Exists, NetworkFailure? Failure)> CheckWorkshopPageExistsAsync(ulong publishedFileId, HttpClient httpClient, CancellationToken cancellationToken)
    {
        await s_workshopPageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://steamcommunity.com/sharedfiles/filedetails/?id={publishedFileId}");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (false, null);
            }
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return (null, new NetworkFailure(NetworkError.ProxyAuthentication));
            }
            if (!response.IsSuccessStatusCode)
            {
                return (null, new NetworkFailure(NetworkError.Service, response.StatusCode));
            }
            if (response.RequestMessage?.RequestUri?.Host is not (null or "steamcommunity.com"))
            {
                return (null, new NetworkFailure(NetworkError.InvalidContent));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[WorkshopPageProbeOverlapBytes + WorkshopPageProbeChunkBytes];
            int carry = 0;
            int totalRead = 0;
            while (totalRead < WorkshopPageProbeMaxBytes)
            {
                int toRead = Math.Min(WorkshopPageProbeChunkBytes, WorkshopPageProbeMaxBytes - totalRead);
                int read = await stream.ReadAsync(buffer.AsMemory(carry, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                totalRead += read;
                int windowLength = carry + read;
                var window = Encoding.UTF8.GetString(buffer, 0, windowLength);
                if (window.Contains("error_ctn", StringComparison.Ordinal))
                {
                    return (false, null);
                }
                if (HasSelfWorkshopLink(window, publishedFileId)
                    || window.Contains("class=\"workshopItemTitle\"", StringComparison.Ordinal)
                    || window.Contains("class='workshopItemTitle'", StringComparison.Ordinal)
                    || window.Contains("id=\"RequiredItems\"", StringComparison.Ordinal)
                    || window.Contains("id='RequiredItems'", StringComparison.Ordinal))
                {
                    return (true, null);
                }
                carry = Math.Min(WorkshopPageProbeOverlapBytes, windowLength);
                Buffer.BlockCopy(buffer, windowLength - carry, buffer, 0, carry);
            }

            return (null, new NetworkFailure(NetworkError.InvalidContent));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            Log.Warning("Steam request failed ({Error})", NetworkError.Timeout);
            return (null, new NetworkFailure(NetworkError.Timeout));
        }
        catch (Exception ex)
        {
            var nf = NetworkFailure.Classify(ex);
            Log.Warning("Steam request failed ({Error})", nf.Reason);
            return (null, nf);
        }
        finally
        {
            s_workshopPageGate.Release();
        }
    }

    private const int WorkshopPageParseMaxBytes = 512 * 1024;

    internal static async Task<(bool? Exists, NetworkFailure? Failure, string? Html)> FetchWorkshopPageForProbeAndParseAsync(
        ulong publishedFileId, HttpClient httpClient, CancellationToken cancellationToken)
    {
        await s_workshopPageGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://steamcommunity.com/sharedfiles/filedetails/?id={publishedFileId}&l=english");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (false, new NetworkFailure(NetworkError.Service, response.StatusCode), null);
            }
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return (null, new NetworkFailure(NetworkError.ProxyAuthentication), null);
            }
            if (!response.IsSuccessStatusCode)
            {
                return (null, new NetworkFailure(NetworkError.Service, response.StatusCode), null);
            }
            if (response.RequestMessage?.RequestUri?.Host is not (null or "steamcommunity.com"))
            {
                return (null, new NetworkFailure(NetworkError.InvalidContent), null);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            byte[] buffer = new byte[WorkshopPageParseMaxBytes];
            int read = await stream.ReadAtLeastAsync(buffer, WorkshopPageParseMaxBytes, false, timeout.Token).ConfigureAwait(false);
            string html = Encoding.UTF8.GetString(buffer, 0, read);
            if (html.Contains("error_ctn", StringComparison.Ordinal))
            {
                return (false, null, null);
            }
            if (HasSelfWorkshopLink(html, publishedFileId)
                || html.Contains("class=\"workshopItemTitle\"", StringComparison.Ordinal)
                || html.Contains("class='workshopItemTitle'", StringComparison.Ordinal)
                || html.Contains("id=\"RequiredItems\"", StringComparison.Ordinal)
                || html.Contains("id='RequiredItems'", StringComparison.Ordinal))
            {
                return (true, null, html);
            }
            return (null, new NetworkFailure(NetworkError.InvalidContent), html);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            Log.Warning("Steam request failed ({Error})", NetworkError.Timeout);
            return (null, new NetworkFailure(NetworkError.Timeout), null);
        }
        catch (Exception ex)
        {
            var nf = NetworkFailure.Classify(ex);
            Log.Warning("Steam request failed ({Error})", nf.Reason);
            return (null, nf, null);
        }
        finally
        {
            s_workshopPageGate.Release();
        }
    }

    private static bool HasSelfWorkshopLink(string html, ulong publishedFileId)
    {
        return ContainsExactWorkshopIdLink(html, $"sharedfiles/filedetails/?id={publishedFileId}")
            || ContainsExactWorkshopIdLink(html, $"workshop/filedetails/?id={publishedFileId}");
    }

    private static bool ContainsExactWorkshopIdLink(string html, string needle)
    {
        int index = 0;
        while ((index = html.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            int end = index + needle.Length;
            if (end >= html.Length || !char.IsAsciiDigit(html[end]))
            {
                return true;
            }
            index = end;
        }
        return false;
    }

    public static bool IsValidSteamApiKeyFormat(string? key)
    {
        // Steam Web API keys are 32-character hexadecimal strings, issued
        // at https://steamcommunity.com/dev/apikey.
        if (key is not { Length: 32 })
        {
            return false;
        }
        foreach (char c in key)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }
        return true;
    }

    private static string? s_rejectedSteamApiKeyHash;

    internal static string ComputeSteamApiKeyHash(string key)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static bool IsSteamApiKeyRejected(string key)
        => s_rejectedSteamApiKeyHash is { } rejectedHash
           && string.Equals(rejectedHash, ComputeSteamApiKeyHash(key), StringComparison.Ordinal);

    internal static void ResetRejectedKey(string key)
    {
        var rejected = Volatile.Read(ref s_rejectedSteamApiKeyHash);
        if (rejected == ComputeSteamApiKeyHash(key))
            Interlocked.CompareExchange(ref s_rejectedSteamApiKeyHash, null, rejected);
    }

    private static void MarkSteamApiKeyRejected(string key)
        => s_rejectedSteamApiKeyHash = ComputeSteamApiKeyHash(key);

    // A workshop item used to probe whether a key actually works, chosen
    // because it is very unlikely to become unavailable; a valid key
    // returns its full details.
    internal const ulong SteamApiKeyTestPublishedFileId = 2121557118;

    public static async Task<SteamApiKeyTestResult> TestSteamApiKeyAsync(string? steamApiKey, HttpClient httpClient, CancellationToken cancellationToken, bool diagnostic = false)
    {
        string key = (steamApiKey ?? "").Trim();
        if (!IsValidSteamApiKeyFormat(key))
        {
            return SteamApiKeyTestResult.InvalidFormat;
        }
        try
        {
            string url = $"https://api.steampowered.com/IPublishedFileService/GetDetails/v1/?publishedfileids[0]={SteamApiKeyTestPublishedFileId}&includetags=true";
            using var request = CreateKeyedRequest(url, key);
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                if (diagnostic && response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                    throw new NetworkFailure(NetworkError.ProxyAuthentication);
                Log.Information("Steam API key test failed with HTTP status {StatusCode}.", (int)response.StatusCode);
                if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                {
                    return SteamApiKeyTestResult.NetworkError;
                }
                return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? SteamApiKeyTestResult.Rejected : SteamApiKeyTestResult.Inconclusive;
            }
            var responseContentStr = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            PublishedFileDetails? content;
            try
            {
                (content, _) = ParseDetailsResponse(responseContentStr);
            }
            catch (Exception ex)
            {
                Log.Warning("Steam key test response parsing failed ({ErrorType}).", ex.GetType().Name);
                return SteamApiKeyTestResult.Inconclusive;
            }
            if (content is null) return SteamApiKeyTestResult.Inconclusive;
            ResetRejectedKey(key);
            return SteamApiKeyTestResult.Valid;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (diagnostic) throw NetworkFailure.Classify(ex);
            Log.Warning("Steam key test failed ({ErrorType}).", ex.GetType().Name);
            return SteamApiKeyTestResult.NetworkError;
        }
    }

    public static bool TryParsePublishedFileId(string input, out ulong id)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (ulong.TryParse(input, out id))
        {
            return true;
        }

        if (TryParsePublishedFileIdLink(input, out id))
        {
            return true;
        }

        return false;
    }

    public static bool TryParsePublishedFileIdLink(string input, out ulong id)
    {
        ArgumentNullException.ThrowIfNull(input);

        id = 0;

        var match = s_publishedFileIdLinkRegex.Match(input);
        if (match.Success)
        {
            if (ulong.TryParse(match.Groups[1].ValueSpan, out id))
            {
                return true;
            }
        }

        return false;
    }
}

public class GetPublishedFileDetailsResult
{
    private PublishedFileDetails? _content;
    private GetPublishedFileDetailsResultStatus _status;

    internal GetPublishedFileDetailsResult(
        PublishedFileDetails? content,
        GetPublishedFileDetailsResultStatus status,
        NetworkError? failureReason = null,
        HttpStatusCode? failureStatus = null,
        WorkshopFailureStage? failureStage = null,
        bool workshopPageChecked = false,
        string? workshopPageHtml = null,
        WorkshopMetadataFailureKind? failureKind = null)
    {
        FailureKind = failureKind;
        if (status == GetPublishedFileDetailsResultStatus.Succeeded && content == null)
        {
            throw new ArgumentNullException(nameof(content));
        }

        _content = content;
        _status = status;
        FailureReason = failureReason;
        FailureStatus = failureStatus;
        FailureStage = failureStage;
        WorkshopPageChecked = workshopPageChecked;
        WorkshopPageHtml = workshopPageHtml;
    }

    public PublishedFileDetails Content
    {
        get
        {
            if (!IsSucceeded)
            {
                throw new InvalidOperationException("The status isn't succeeded.");
            }
            return _content!;
        }
    }

    public GetPublishedFileDetailsResultStatus Status => _status;

    public bool IsSucceeded => _status == GetPublishedFileDetailsResultStatus.Succeeded;

    public WorkshopMetadataFailureKind? FailureKind { get; }
    public NetworkError? FailureReason { get; }

    public HttpStatusCode? FailureStatus { get; }

    public WorkshopFailureStage? FailureStage { get; }

    internal bool WorkshopPageChecked { get; }

    internal string? WorkshopPageHtml { get; }
}

public enum GetPublishedFileDetailsResultStatus
{
    Succeeded,
    Failed,
    InvalidPublishedFileId,
}

public enum SteamApiKeyTestResult
{
    Valid,
    InvalidFormat,
    Rejected,
    NetworkError,
    Inconclusive,
}

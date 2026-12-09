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

    public static async Task<GetPublishedFileDetailsResult> GetPublishedFileDetailsAsync(ulong publishedFileId, HttpClient httpClient, CancellationToken cancellationToken)
    {
        return await GetPublishedFileDetailsAsync(publishedFileId, httpClient, null, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<GetPublishedFileDetailsResult> GetPublishedFileDetailsAsync(ulong publishedFileId, HttpClient httpClient, string? steamApiKey, CancellationToken cancellationToken)
    {
        PublishedFileDetails? content = null;
        GetPublishedFileDetailsResultStatus status = GetPublishedFileDetailsResultStatus.Failed;
        bool apiSaysInvalid = false;

        bool keyApiSaysInvalid = false;
        if (!string.IsNullOrWhiteSpace(steamApiKey) && !IsSteamApiKeyRejected(steamApiKey))
        {
            // With a Steam API key, IPublishedFileService/GetDetails returns
            // details (including file_url and time_updated) for items that
            // the legacy keyless endpoint wrongly reports as not found
            // (see ktxiaok/FireAxe issue #21).
            (content, keyApiSaysInvalid) = await FetchDetailsWithApiKeyAsync(publishedFileId, steamApiKey, httpClient, cancellationToken).ConfigureAwait(false);
        }

        if (content is null)
        {
            // The key route produced nothing usable: fall back to the legacy
            // endpoint, whose verdict then decides. The key route is purely
            // additive and must never make an item less reachable than the
            // legacy endpoint alone would.
            apiSaysInvalid = keyApiSaysInvalid;
            try
            {
                using var postContent = new StringContent($"itemcount=1&publishedfileids[0]={publishedFileId}", Encoding.UTF8, "application/x-www-form-urlencoded");
                using var response = await httpClient.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", postContent, cancellationToken).ConfigureAwait(false);
                var responseContentStr = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                (content, apiSaysInvalid) = ParseDetailsResponse(responseContentStr);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, $"Exception occurred during {nameof(PublishedFileUtils)}.{nameof(GetPublishedFileDetailsAsync)}.");
            }
        }
        else
        {
            apiSaysInvalid = keyApiSaysInvalid;
        }

        if (apiSaysInvalid)
        {
            status = GetPublishedFileDetailsResultStatus.InvalidPublishedFileId;
        }

        if (content is null && apiSaysInvalid)
        {
            // NOTE: The Steam Web API reports some existing workshop items as
            // result 9 (not found); see ktxiaok/FireAxe issue #21. Verify the
            // item against its workshop page before calling the ID invalid.
            var exists = await CheckWorkshopPageExistsAsync(publishedFileId, httpClient, cancellationToken).ConfigureAwait(false);
            if (exists is not false)
            {
                status = GetPublishedFileDetailsResultStatus.Failed;
                Log.Information("The Steam Web API reported published file {PublishedFileId} as invalid, but the workshop page check did not confirm it (exists: {Exists}); treating the result as a failure instead.", publishedFileId, exists);
            }
        }

        if (content != null)
        {
            status = GetPublishedFileDetailsResultStatus.Succeeded;
        }
        return new GetPublishedFileDetailsResult(content, status);
    }

    private static async Task<(PublishedFileDetails? Content, bool ApiSaysInvalid)> FetchDetailsWithApiKeyAsync(ulong publishedFileId, string steamApiKey, HttpClient httpClient, CancellationToken cancellationToken)
    {
        try
        {
            string url = $"https://api.steampowered.com/IPublishedFileService/GetDetails/v1/?key={Uri.EscapeDataString(steamApiKey)}&publishedfileids[0]={publishedFileId}&includetags=true";
            using var response = await httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                // An invalid or revoked key gets an HTML error page with an
                // error status instead of JSON. Remember the rejection so
                // this key is not retried item after item (every retry only
                // fails again and pushes more traffic onto the legacy
                // endpoint), and log the status code so the cause is
                // visible in the log. The key itself is never logged.
                MarkSteamApiKeyRejected(steamApiKey);
                Log.Information("GetDetails via Steam API key failed with HTTP status {StatusCode} for published file {PublishedFileId}; the key route is disabled for this key.", (int)response.StatusCode, publishedFileId);
                return (null, false);
            }
            var responseContentStr = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var result = ParseDetailsResponse(responseContentStr);
            if (result.Content is null)
            {
                // The two endpoints speak slightly different dialects; keep
                // the raw response (truncated, contains no key) so a dialect
                // surprise is visible in the log instead of failing silently.
                string preview = responseContentStr.Length <= 400 ? responseContentStr : responseContentStr[..400];
                Log.Information("GetDetails via Steam API key returned no usable details for published file {PublishedFileId}; response preview: {ResponsePreview}", publishedFileId, preview);
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, $"Exception occurred during {nameof(PublishedFileUtils)}.{nameof(FetchDetailsWithApiKeyAsync)}.");
            return (null, false);
        }
    }

    internal static (PublishedFileDetails? Content, bool ApiSaysInvalid) ParseDetailsResponse(string responseContentStr)
    {
        PublishedFileDetails? content = null;
        bool apiSaysInvalid = false;

        var json = JObject.Parse(responseContentStr);
        if (json.TryGetValue("response", out var responseToken) && responseToken is JObject responseObj)
        {
            if (responseObj.TryGetValue("publishedfiledetails", out var detailsToken) && detailsToken is JArray detailsArray)
            {
                if (detailsArray.Count == 1)
                {
                    var elementToken = detailsArray[0];
                    if (elementToken is JObject element)
                    {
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
                    }
                }
            }
        }
        return (content, apiSaysInvalid);
    }

    private static async Task<bool?> CheckWorkshopPageExistsAsync(ulong publishedFileId, HttpClient httpClient, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://steamcommunity.com/sharedfiles/filedetails/?id={publishedFileId}");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return false;
            }
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (html.Contains("error_ctn", StringComparison.Ordinal))
            {
                return false;
            }
            if (html.Contains($"sharedfiles/filedetails/?id={publishedFileId}", StringComparison.Ordinal))
            {
                return true;
            }
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, $"Exception occurred during {nameof(PublishedFileUtils)}.{nameof(CheckWorkshopPageExistsAsync)}.");
            return null;
        }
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

    private static string ComputeSteamApiKeyHash(string key)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static bool IsSteamApiKeyRejected(string key)
        => s_rejectedSteamApiKeyHash is { } rejectedHash
           && string.Equals(rejectedHash, ComputeSteamApiKeyHash(key), StringComparison.Ordinal);

    private static void MarkSteamApiKeyRejected(string key)
        => s_rejectedSteamApiKeyHash = ComputeSteamApiKeyHash(key);

    // A workshop item used to probe whether a key actually works, chosen
    // because it is very unlikely to become unavailable; a valid key
    // returns its full details.
    private const ulong SteamApiKeyTestPublishedFileId = 2121557118;

    public static async Task<SteamApiKeyTestResult> TestSteamApiKeyAsync(string? steamApiKey, HttpClient httpClient, CancellationToken cancellationToken)
    {
        string key = (steamApiKey ?? "").Trim();
        if (!IsValidSteamApiKeyFormat(key))
        {
            return SteamApiKeyTestResult.InvalidFormat;
        }
        try
        {
            string url = $"https://api.steampowered.com/IPublishedFileService/GetDetails/v1/?key={Uri.EscapeDataString(key)}&publishedfileids[0]={SteamApiKeyTestPublishedFileId}&includetags=true";
            using var response = await httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Log.Information("Steam API key test failed with HTTP status {StatusCode}.", (int)response.StatusCode);
                return SteamApiKeyTestResult.Rejected;
            }
            var responseContentStr = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            PublishedFileDetails? content;
            try
            {
                (content, _) = ParseDetailsResponse(responseContentStr);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, $"Exception occurred during {nameof(PublishedFileUtils)}.{nameof(TestSteamApiKeyAsync)} while parsing the response.");
                return SteamApiKeyTestResult.Inconclusive;
            }
            return content is not null ? SteamApiKeyTestResult.Valid : SteamApiKeyTestResult.Inconclusive;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, $"Exception occurred during {nameof(PublishedFileUtils)}.{nameof(TestSteamApiKeyAsync)}.");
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

    internal GetPublishedFileDetailsResult(PublishedFileDetails? content, GetPublishedFileDetailsResultStatus status)
    {
        if (status == GetPublishedFileDetailsResultStatus.Succeeded && content == null)
        {
            throw new ArgumentNullException(nameof(content));
        }

        _content = content;
        _status = status;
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

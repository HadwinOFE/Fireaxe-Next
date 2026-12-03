using System;
using System.Net;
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
        PublishedFileDetails? content = null;
        GetPublishedFileDetailsResultStatus status = GetPublishedFileDetailsResultStatus.Failed;
        bool apiSaysInvalid = false;

        try
        {
            using var postContent = new StringContent($"itemcount=1&publishedfileids[0]={publishedFileId}", Encoding.UTF8, "application/x-www-form-urlencoded");
            using var response = await httpClient.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", postContent, cancellationToken).ConfigureAwait(false);
            var responseContentStr = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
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
                                    if (element.TryGetValue("consumer_app_id", out var consumerAppIdToken) && consumerAppIdToken.Type == JTokenType.Integer && (int)consumerAppIdToken == 550)
                                    {
                                        content = element.ToObject<PublishedFileDetails>();
                                    }
                                    else
                                    {
                                        status = GetPublishedFileDetailsResultStatus.InvalidPublishedFileId;
                                        apiSaysInvalid = true;
                                    }

                                }
                                else if (resultType == 9)
                                {
                                    status = GetPublishedFileDetailsResultStatus.InvalidPublishedFileId;
                                    apiSaysInvalid = true;
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, $"Exception occurred during {nameof(PublishedFileUtils)}.{nameof(GetPublishedFileDetailsAsync)}.");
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

using System.Globalization;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FireAxe;

public enum OptionalMetadataFetchStatus
{
    Succeeded,
    Disabled,
    BypassBlocked,
    NotFoundOrRestricted,
    Failed,
    Cancelled
}

// Display-only snapshot for diagnostics. The optional full source is handled by
// PublishedFileUtils.FetchThirdPartyAsync, which validates Steam hosts and update timestamps.
public sealed record OptionalWorkshopMetadata(
    ulong PublishedFileId,
    string? Title,
    string? CreatorId,
    string? Description,
    IReadOnlyList<string> Tags,
    string? ValidatedSteamPreviewUrl);

public sealed record OptionalMetadataFetchResult(
    OptionalMetadataFetchStatus Status,
    OptionalWorkshopMetadata? Metadata = null,
    NetworkError? Error = null,
    HttpStatusCode? HttpStatus = null);

public interface IOptionalWorkshopMetadataSource
{
    Task<OptionalMetadataFetchResult> FetchDisplayMetadataAsync(
        ulong publishedFileId,
        bool isEnabled,
        bool officialConfirmedInvalidOrRestricted,
        IProxyGenerationProvider routes,
        CancellationToken ct);
}

public sealed class SteamWorkshopDownloaderMetadataSource : IOptionalWorkshopMetadataSource
{
    public const string DefaultEndpoint = "https://steamworkshopdownloader.io/api/details/file";
    private static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(10);

    private readonly string _endpoint;
    private readonly Func<Uri, bool> _previewPolicy;
    private readonly TimeSpan _budget;

    public SteamWorkshopDownloaderMetadataSource()
        : this(DefaultEndpoint, ConnectionDiagnostics.IsPublicSteamPreview, DefaultBudget)
    {
    }

    internal SteamWorkshopDownloaderMetadataSource(
        string endpoint,
        Func<Uri, bool> previewPolicy,
        TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentNullException.ThrowIfNull(previewPolicy);
        _endpoint = endpoint;
        _previewPolicy = previewPolicy;
        _budget = timeout ?? DefaultBudget;
    }

    public async Task<OptionalMetadataFetchResult> FetchDisplayMetadataAsync(
        ulong publishedFileId,
        bool isEnabled,
        bool officialConfirmedInvalidOrRestricted,
        IProxyGenerationProvider routes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(routes);

        if (!isEnabled)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Disabled);
        }

        if (officialConfirmedInvalidOrRestricted || publishedFileId == 0)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.BypassBlocked);
        }

        if (ct.IsCancellationRequested)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Cancelled);
        }

        using var lease = routes.Acquire();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_budget);
        var token = timeoutCts.Token;

        try
        {
            // Send strictly the selected public workshop ID with zero keys, cookies, or library data.
            string payload = string.Create(CultureInfo.InvariantCulture, $"[{publishedFileId}]");
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };

            using var response = await lease.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                return new OptionalMetadataFetchResult(
                    OptionalMetadataFetchStatus.Failed,
                    Error: NetworkError.ProxyAuthentication,
                    HttpStatus: response.StatusCode);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new OptionalMetadataFetchResult(
                    OptionalMetadataFetchStatus.Failed,
                    Error: NetworkError.Service,
                    HttpStatus: response.StatusCode);
            }

            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, token).ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return ParseResponse(json, publishedFileId, _previewPolicy);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Cancelled);
        }
        catch (OperationCanceledException)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Failed, Error: NetworkError.Timeout);
        }
        catch (JsonException)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Failed, Error: NetworkError.InvalidContent);
        }
        catch (Exception ex)
        {
            var nf = NetworkFailure.Classify(ex);
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Failed, Error: nf.Reason, HttpStatus: nf.Status);
        }
    }

    internal static OptionalMetadataFetchResult ParseResponse(
        string json,
        ulong expectedId,
        Func<Uri, bool> previewPolicy)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Failed, Error: NetworkError.InvalidContent);
        }

        JToken token;
        try
        {
            token = JToken.Parse(json);
        }
        catch (JsonException)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Failed, Error: NetworkError.InvalidContent);
        }

        if (token is not JArray array)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.Failed, Error: NetworkError.InvalidContent);
        }

        JObject? item = null;
        foreach (var entry in array)
        {
            if (entry is not JObject obj)
            {
                continue;
            }
            if (TryReadUInt64(obj.GetValue("publishedfileid"), out ulong id) && id == expectedId)
            {
                item = obj;
                break;
            }
        }

        if (item is null)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.NotFoundOrRestricted);
        }

        var resultToken = item.GetValue("result");
        if (resultToken is not { Type: JTokenType.Integer } || (int)resultToken != 1)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.NotFoundOrRestricted);
        }

        var appToken = item.GetValue("consumer_appid") ?? item.GetValue("consumer_app_id");
        if (appToken is not { Type: JTokenType.Integer } || (int)appToken != 550)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.NotFoundOrRestricted);
        }

        var fileTypeToken = item.GetValue("file_type");
        if (fileTypeToken is { Type: JTokenType.Integer } && (int)fileTypeToken != 0)
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.NotFoundOrRestricted);
        }

        if (IsTrueToken(item.GetValue("banned")))
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.NotFoundOrRestricted);
        }

        if (!IsAllowedPublicOrUnlistedVisibility(item.GetValue("visibility")))
        {
            return new OptionalMetadataFetchResult(OptionalMetadataFetchStatus.NotFoundOrRestricted);
        }

        string? title = NullIfWhiteSpace(item.GetValue("title")?.ToString());
        string? creator = NullIfWhiteSpace(item.GetValue("creator")?.ToString());
        string? description = NullIfWhiteSpace((item.GetValue("file_description") ?? item.GetValue("description"))?.ToString());

        var tags = new List<string>();
        var seenTags = new HashSet<string>(StringComparer.Ordinal);
        if (item.GetValue("tags") is JArray tagsArray)
        {
            foreach (var tagToken in tagsArray)
            {
                string? tag = tagToken is JObject tagObj
                    ? tagObj.GetValue("tag")?.ToString()
                    : tagToken.Type == JTokenType.String ? tagToken.ToString() : null;
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    string trimmed = tag.Trim();
                    if (seenTags.Add(trimmed))
                    {
                        tags.Add(trimmed);
                    }
                }
            }
        }

        string? validatedPreviewUrl = null;
        string? rawPreviewUrl = item.GetValue("preview_url")?.ToString();
        if (!string.IsNullOrWhiteSpace(rawPreviewUrl)
            && Uri.TryCreate(rawPreviewUrl, UriKind.Absolute, out var previewUri)
            && previewPolicy(previewUri))
        {
            validatedPreviewUrl = previewUri.AbsoluteUri;
        }

        return new OptionalMetadataFetchResult(
            OptionalMetadataFetchStatus.Succeeded,
            new OptionalWorkshopMetadata(
                expectedId,
                title,
                creator,
                description,
                tags,
                validatedPreviewUrl));
    }

    internal static bool IsAllowedPublicOrUnlistedVisibility(JToken? visibilityToken) => visibilityToken switch
    {
        { Type: JTokenType.Integer } => (long)visibilityToken is 0 or 3,
        { Type: JTokenType.String } => visibilityToken.Value<string>() is "0" or "3",
        _ => false
    };

    private static bool TryReadUInt64(JToken? token, out ulong value)
    {
        value = 0;
        if (token is null)
        {
            return false;
        }
        if (token.Type == JTokenType.Integer)
        {
            try
            {
                value = (ulong)token;
                return true;
            }
            catch
            {
                return false;
            }
        }
        if (token.Type == JTokenType.String)
        {
            return ulong.TryParse(token.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
        return false;
    }

    private static bool IsTrueToken(JToken? token) => token switch
    {
        null => false,
        { Type: JTokenType.Boolean } => (bool)token,
        { Type: JTokenType.Integer } => (long)token != 0,
        { Type: JTokenType.String } => bool.TryParse(token.ToString(), out bool b) && b,
        _ => false
    };

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

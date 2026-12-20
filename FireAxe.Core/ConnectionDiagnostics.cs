using System.Diagnostics;
using System.Net;
using Newtonsoft.Json.Linq;

namespace FireAxe;

public enum ConnectionTarget { Steam, Workshop, GitHub }
public sealed record ConnectionResult(long Milliseconds, NetworkError? Error = null, HttpStatusCode? Status = null, bool Cancelled = false);

public static class ConnectionDiagnostics
{
    internal static bool IsSteamFile(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo == "" && uri.Host.EndsWith(".steamusercontent.com", StringComparison.OrdinalIgnoreCase)
        && IsPublicHost(uri);

    internal static bool IsPublicSteamPreview(Uri uri) => uri.IsAbsoluteUri &&
        WorkshopRouteDiagnostics.IsSteamPreviewImage(uri) && IsPublicHost(uri);

    // Only inspect literals. Name resolution belongs to the selected route, possibly a proxy.
    internal static bool IsPublicHost(Uri uri)
    {
        if (!uri.IsAbsoluteUri) return false;
        string host = uri.IdnHost.TrimEnd('.');
        if (host.Length == 0 || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return false;
        if (!IPAddress.TryParse(host, out var ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal
            || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal) return false;
        return ip.GetAddressBytes() is not ([0 or 10 or 127, _, _, _] or [172, >= 16 and <= 31, _, _]
            or [192, 168, _, _] or [169, 254, _, _]);
    }

    internal static async Task<HttpResponseMessage> SendWithRedirectsAsync(HttpMessageInvoker invoker,
        HttpMethod method, Uri target, Func<Uri, bool> policy, CancellationToken ct,
        System.Net.Http.Headers.HttpRequestHeaders? headers = null, string? userAgent = null)
    {
        for (int hop = 0; ; hop++)
        {
            ct.ThrowIfCancellationRequested();
            if (!target.IsAbsoluteUri || target.Scheme is not ("http" or "https") || target.UserInfo != ""
                || !policy(target)) throw new NetworkFailure(NetworkError.InvalidContent);
            using var outgoing = new HttpRequestMessage(method, target);
            if (headers != null)
                foreach (var header in headers)
                    outgoing.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (!string.IsNullOrEmpty(userAgent)) outgoing.Headers.UserAgent.ParseAdd(userAgent);
            var response = await invoker.SendAsync(outgoing, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                if (hop == 5 || response.Headers.Location is not { } location
                    || !Uri.TryCreate(target, location, out var next)
                    || target.Scheme == "https" && next.Scheme != "https")
                    throw new NetworkFailure(NetworkError.InvalidContent);
                target = next;
            }
        }
    }

    public static async Task<ConnectionResult> TestAsync(ConnectionTarget target, IProxyLease lease,
        string gitHubBase, bool includePrerelease, CancellationToken ct)
    {
        using var transport = new DownloaderTransport(new());
        return await TestAsync(target, lease, gitHubBase, includePrerelease, transport,
            TimeSpan.FromSeconds(target == ConnectionTarget.Workshop ? 20 : 10), ct).ConfigureAwait(false);
    }

    internal static async Task<ConnectionResult> TestAsync(ConnectionTarget target, IProxyLease lease,
        string gitHubBase, bool includePrerelease, IVpkTransport transport, TimeSpan budget, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(budget);
        var token = timeout.Token;
        try
        {
            if (target == ConnectionTarget.GitHub)
            {
                using var response = await lease.Http.GetAsync(AppUpdateChecker.Endpoint(gitHubBase, includePrerelease), token).ConfigureAwait(false);
                if (AppUpdateChecker.IsRateLimitResponse(response))
                    throw new NetworkFailure(NetworkError.RateLimited, response.StatusCode);
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                var parsed = includePrerelease ? AppUpdateChecker.SelectFromReleasesListJson(json, default, true)
                    : AppUpdateChecker.SelectFromLatestReleaseJson(json, default);
                if (parsed.Failure != null) throw new NetworkFailure(NetworkError.InvalidContent);
            }
            else
            {
                const ulong id = PublishedFileUtils.SteamApiKeyTestPublishedFileId;
                using var body = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["itemcount"] = "1", ["publishedfileids[0]"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture)
                });
                using var response = await lease.Http.PostAsync(PublishedFileUtils.LegacyEndpoint, body, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = JObject.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                var data = json.SelectToken("response.publishedfiledetails[0]");
                if (data == null || (ulong?)data["publishedfileid"] != id || (int?)data["result"] != 1 ||
                    (int?)data["consumer_app_id"] != 550) throw new NetworkFailure(NetworkError.InvalidContent);
                if (target == ConnectionTarget.Workshop)
                {
                    if (!Uri.TryCreate((string?)data["file_url"], UriKind.Absolute, out var url) || !IsSteamFile(url))
                        throw new NetworkFailure(NetworkError.InvalidContent);
                    if (await transport.ReadSampleAsync(lease, url, 65536, token).ConfigureAwait(false) != 65536)
                        throw new NetworkFailure(NetworkError.InvalidContent);
                }
            }
            token.ThrowIfCancellationRequested();
            return new(clock.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return new(clock.ElapsedMilliseconds, Cancelled: true);
            var error = timeout.IsCancellationRequested ? new NetworkFailure(NetworkError.Timeout)
                : ex is Newtonsoft.Json.JsonException or FormatException or OverflowException
                    ? new NetworkFailure(NetworkError.InvalidContent) : NetworkFailure.Classify(ex);
            return new(clock.ElapsedMilliseconds, error.Reason, error.Status);
        }
    }
}

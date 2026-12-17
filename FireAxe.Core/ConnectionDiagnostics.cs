using System.Diagnostics;
using System.Net;
using Newtonsoft.Json.Linq;

namespace FireAxe;

public enum ConnectionTarget { Steam, Workshop, GitHub }
public sealed record ConnectionResult(long Milliseconds, NetworkError? Error = null, HttpStatusCode? Status = null, bool Cancelled = false);

public static class ConnectionDiagnostics
{
    internal static bool IsSteamFile(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo == "" && uri.Host.EndsWith(".steamusercontent.com", StringComparison.OrdinalIgnoreCase);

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

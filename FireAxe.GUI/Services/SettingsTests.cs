using System.Diagnostics;
using FireAxe.Resources;
using FireAxe.ViewModels;

namespace FireAxe.AwAUIApp.Services;

internal sealed class ConnectionProbe(Action refresh)
{
    private CancellationTokenSource? _current;
    public string Result { get; private set; } = "";
    public bool Running => _current != null;

    public void Cancel() => _current?.Cancel();
    public void Reset()
    {
        Cancel();
        _current = null;
        Result = "";
    }

    public async Task TestAsync(Func<CancellationToken, Task<string>> probe, Action? onSuccess = null)
    {
        Reset();
        using var cts = _current = new();
        Result = Texts.ProxyTesting;
        refresh();
        var timer = Stopwatch.StartNew();
        string message;
        try { message = await probe(cts.Token); }
        catch (Exception ex) { message = ProxyDraft.Explain(NetworkFailure.Classify(ex).Reason); }
        if (_current != cts) return;
        _current = null;
        if (cts.IsCancellationRequested) message = Texts.ProxyCancelled;
        else if (message == Texts.Success)
        {
            try { onSuccess?.Invoke(); }
            catch (Exception) { message = Texts.MetadataSaveFailed; }
        }
        Result = Texts.ProxyTestResult.FormatNoThrow(message, timer.ElapsedMilliseconds);
        refresh();
    }
}

internal enum WorkshopSource { Key, Public, Anonymous, ThirdParty }

internal sealed class SettingsTests(LibrarySession session)
{
    private static readonly ulong Sample = WorkshopRouteDiagnostics.DefaultSampleIds[0];

    public async Task<string> SourceAsync(WorkshopSource source, ProxySettings proxy, string candidate, CancellationToken token)
    {
        using var routes = session.Online ? proxy.Open(AppSettingsExtensions.UserAgent) : null;
        using var lease = routes?.Acquire();
        var http = lease?.Http ?? session.OfflineHttpClient;
        switch (source)
        {
            case WorkshopSource.Key:
                return await PublishedFileUtils.TestSteamApiKeyAsync(candidate, http, token, diagnostic: true) switch
                {
                    SteamApiKeyTestResult.Valid => Texts.Success,
                    SteamApiKeyTestResult.InvalidFormat => Texts.SteamApiKeyStatusInvalidFormat,
                    SteamApiKeyTestResult.Rejected => Texts.SteamApiKeyTestRejected,
                    SteamApiKeyTestResult.NetworkError => Texts.SteamApiKeyTestNetworkError,
                    _ => Texts.SteamApiKeyTestInconclusive
                };
            case WorkshopSource.Public:
                var details = await PublishedFileUtils.GetPublishedFileDetailsAsync(Sample, http, null, token,
                    metadataOptions: new());
                return details.IsSucceeded ? Texts.Success : ProxyDraft.Explain(details.FailureReason ?? NetworkError.InvalidContent, details.FailureStatus);
            case WorkshopSource.ThirdParty:
                return await PublishedFileUtils.TestThirdPartyAsync(http, token) ? Texts.Success : Texts.MetadataThirdFailed;
            default:
                if (routes == null) return Texts.ProxyNetwork;
                var result = await session.Settings.SteamAnonymousMetadataClient.TestConnectionAsync(routes, token);
                if (result.Cancelled) return Texts.ProxyCancelled;
                return result.Succeeded ? Texts.Success : result.NetworkError is { } error
                    ? ProxyDraft.Explain(error) : Texts.MetadataAnonymousFailed;
        }
    }

    public async Task<WorkshopItemRouteResult> RoutesAsync(ProxySettings proxy, CancellationToken token)
    {
        if (!session.Online)
        {
            // A sandbox cannot hand a real sockets-based DownloaderTransport a live route.
            // Use only the supplied handler for metadata and bounded CDN samples.
            var http = session.OfflineHttpClient;
            var details = await PublishedFileUtils.GetPublishedFileDetailsAsync(Sample, http, null, token, metadataOptions: new());
            var steam = new StageProbeResult(RouteProbeStage.SteamApi, details.IsSucceeded ? RouteProbeOutcomeKind.Succeeded :
                RouteProbeOutcomeKind.Failed, 0, details.FailureReason, details.FailureStatus);
            async Task<StageProbeResult> Probe(RouteProbeStage stage, string? url)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
                    return new(stage, RouteProbeOutcomeKind.Skipped, 0);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Range = new(0, WorkshopRouteDiagnostics.ProbePrefixBytes - 1);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                using var stream = await response.Content.ReadAsStreamAsync(token);
                bool ok = response.IsSuccessStatusCode && await stream.ReadAsync(new byte[1], token) == 1;
                return new(stage, ok ? RouteProbeOutcomeKind.Succeeded : RouteProbeOutcomeKind.Failed, 0,
                    ok ? null : NetworkError.InvalidContent, response.StatusCode);
            }
            return new(Sample, steam, new(RouteProbeStage.WorkshopPage, RouteProbeOutcomeKind.Skipped, 0),
                await Probe(RouteProbeStage.PreviewCdn, details.IsSucceeded ? details.Content.PreviewUrl : null),
                await Probe(RouteProbeStage.VpkCdn, details.IsSucceeded ? details.Content.FileUrl : null));
        }
        using var routes = proxy.Open(AppSettingsExtensions.UserAgent);
        var report = await WorkshopRouteDiagnostics.RunProfileAsync(proxy.Mode.ToString(), proxy.Mode, routes, [Sample], token);
        return report.Items.Single();
    }
}

using System.Net;
using System.Text;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class WorkshopRouteDiagnosticsTests
{
    private sealed class LoopbackDiagServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly byte[] _vpkBytes;

        public bool FailApiWith503 { get; set; }
        public bool ReturnUntrustedUrls { get; set; }
        public bool PageErrorCtn { get; set; }
        public bool StallVpk { get; set; }
        public int UntrustedHits { get; private set; }
        public List<string> SeenPaths { get; } = [];

        public Uri BaseUri { get; }

        public LoopbackDiagServer()
        {
            _vpkBytes = new byte[128 * 1024];
            new Random(42).NextBytes(_vpkBytes);
            new byte[] { 0x34, 0x12, 0xaa, 0x55 }.CopyTo(_vpkBytes, 0);

            int port = GetFreePort();
            BaseUri = new Uri($"http://127.0.0.1:{port}/");
            _listener.Prefixes.Add(BaseUri.AbsoluteUri);
            _listener.Start();
            _loop = ServeAsync();
        }

        private static int GetFreePort()
        {
            using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            return ((IPEndPoint)socket.LocalEndpoint).Port;
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().WaitAsync(_stop.Token);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(() => HandleAsync(ctx));
            }
        }

        private async Task HandleAsync(HttpListenerContext ctx)
        {
            try
            {
                string path = ctx.Request.Url?.AbsolutePath ?? "/";
                lock (SeenPaths) SeenPaths.Add(path);

                if (path == "/untrusted")
                {
                    UntrustedHits++;
                    ctx.Response.StatusCode = 200;
                    ctx.Response.Close();
                    return;
                }

                if (path == "/api")
                {
                    if (FailApiWith503)
                    {
                        ctx.Response.StatusCode = 503;
                        ctx.Response.Close();
                        return;
                    }
                    string previewUrl = ReturnUntrustedUrls
                        ? $"{BaseUri}untrusted"
                        : $"{BaseUri}preview/secret-token-should-not-leak.jpg";
                    string fileUrl = ReturnUntrustedUrls
                        ? $"{BaseUri}untrusted"
                        : $"{BaseUri}cdn/secret-vpk-path.vpk";
                    string json = $$"""
                    {
                      "response": {
                        "publishedfiledetails": [{
                          "publishedfileid": "2121557118",
                          "result": 1,
                          "consumer_app_id": 550,
                          "preview_url": "{{previewUrl}}",
                          "file_url": "{{fileUrl}}"
                        }]
                      }
                    }
                    """;
                    byte[] payload = Encoding.UTF8.GetBytes(json);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.OutputStream.WriteAsync(payload);
                    ctx.Response.Close();
                    return;
                }

                if (path == "/page")
                {
                    string html = PageErrorCtn
                        ? "<html><div class=\"error_ctn\">missing</div></html>"
                        : "<html><a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=2121557118\">ok</a></html>";
                    byte[] payload = Encoding.UTF8.GetBytes(html);
                    ctx.Response.StatusCode = 200;
                    await ctx.Response.OutputStream.WriteAsync(payload);
                    ctx.Response.Close();
                    return;
                }

                if (path.StartsWith("/preview/", StringComparison.Ordinal))
                {
                    byte[] payload = new byte[96 * 1024];
                    Array.Fill(payload, (byte)'P');
                    ctx.Response.StatusCode = 200;
                    await ctx.Response.OutputStream.WriteAsync(payload);
                    ctx.Response.Close();
                    return;
                }

                if (path.StartsWith("/cdn/", StringComparison.Ordinal))
                {
                    if (StallVpk)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), _stop.Token);
                        return;
                    }
                    string? range = ctx.Request.Headers["Range"];
                    int start = 0;
                    int end = _vpkBytes.Length - 1;
                    if (range != null && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                    {
                        var pair = range[6..].Split('-');
                        start = int.Parse(pair[0]);
                        end = int.Parse(pair[1]);
                        ctx.Response.StatusCode = 206;
                        ctx.Response.AddHeader("Content-Range", $"bytes {start}-{end}/{_vpkBytes.Length}");
                    }
                    else
                    {
                        ctx.Response.StatusCode = 200;
                    }
                    int count = end - start + 1;
                    ctx.Response.ContentLength64 = count;
                    await ctx.Response.OutputStream.WriteAsync(_vpkBytes.AsMemory(start, count));
                    ctx.Response.Close();
                    return;
                }

                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
            try { await _loop; } catch { }
            _stop.Dispose();
        }
    }

    private sealed class LoopbackHttpProxy : IAsyncDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly HttpClient _forward = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _authorizedRequests;

        public Uri Endpoint { get; }
        public int AuthorizedRequests => Volatile.Read(ref _authorizedRequests);

        public LoopbackHttpProxy()
        {
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Endpoint = new Uri($"http://127.0.0.1:{port}/");
            _loop = ServeAsync();
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = Task.Run(() => ForwardAsync(client));
                }
                catch { break; }
            }
        }

        private async Task ForwardAsync(System.Net.Sockets.TcpClient client)
        {
            using var owned = client;
            try
            {
                await using var stream = client.GetStream();
                var ct = _stop.Token;
                var headerBytes = new List<byte>(1024);
                var single = new byte[1];
                while (headerBytes.Count < 65536)
                {
                    int n = await stream.ReadAsync(single, ct);
                    if (n == 0) return;
                    headerBytes.Add(single[0]);
                    int c = headerBytes.Count;
                    if (c >= 4 && headerBytes[c - 4] == '\r' && headerBytes[c - 3] == '\n'
                        && headerBytes[c - 2] == '\r' && headerBytes[c - 1] == '\n')
                    {
                        break;
                    }
                }

                string rawHeaders = Encoding.ASCII.GetString(headerBytes.ToArray());
                string[] lines = rawHeaders.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return;
                string[] reqLine = lines[0].Split(' ', 3);
                if (reqLine.Length < 2) return;
                string method = reqLine[0];
                string targetRaw = reqLine[1];

                string? proxyAuth = null;
                string? contentType = null;
                string? range = null;
                int contentLength = 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    int sep = lines[i].IndexOf(':');
                    if (sep <= 0) continue;
                    string k = lines[i][..sep].Trim();
                    string v = lines[i][(sep + 1)..].Trim();
                    if (k.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)) proxyAuth = v;
                    else if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = v;
                    else if (k.Equals("Range", StringComparison.OrdinalIgnoreCase)) range = v;
                    else if (k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out contentLength);
                }

                byte[] body = contentLength > 0 ? new byte[contentLength] : [];
                if (contentLength > 0)
                {
                    await stream.ReadExactlyAsync(body, ct);
                }

                if (!string.Equals(proxyAuth, "Basic dTpw", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] reject = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"diag-proxy\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(reject, ct);
                    return;
                }

                Interlocked.Increment(ref _authorizedRequests);
                using var req = new HttpRequestMessage(new HttpMethod(method), new Uri(targetRaw, UriKind.Absolute));
                if (body.Length > 0)
                {
                    req.Content = new ByteArrayContent(body);
                    if (!string.IsNullOrEmpty(contentType))
                        req.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                }
                if (!string.IsNullOrEmpty(range))
                    req.Headers.TryAddWithoutValidation("Range", range);

                using var resp = await _forward.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                byte[] respBody = await resp.Content.ReadAsByteArrayAsync(ct);

                var sb = new StringBuilder();
                sb.Append($"HTTP/1.1 {(int)resp.StatusCode} {resp.ReasonPhrase ?? "OK"}\r\n");
                sb.Append($"Content-Length: {respBody.Length}\r\n");
                sb.Append("Connection: close\r\n");
                if (resp.Content.Headers.ContentType is { } respCt)
                    sb.Append($"Content-Type: {respCt}\r\n");
                if (resp.Content.Headers.ContentRange is { } cr)
                    sb.Append($"Content-Range: {cr}\r\n");
                sb.Append("\r\n");

                await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
                if (respBody.Length > 0)
                    await stream.WriteAsync(respBody, ct);
            }
            catch { }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try { _listener.Stop(); } catch { }
            try { await _loop; } catch { }
            _forward.Dispose();
            _stop.Dispose();
        }
    }

    private sealed class TimeoutVpkTransport : IVpkTransport
    {
        public Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<int> ReadSampleAsync(IProxyLease lease, Uri url, int maxBytes, CancellationToken ct) =>
            Task.FromException<int>(new TimeoutException("VPK CDN timed out"));
        public Task TransferAsync(IProxyLease lease, Uri url, string path, long? length,
            IProgress<TransferProgress> progress, ITransferControl control, CancellationToken ct) =>
            throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public async Task RunProfileAndReport_DirectAndCustomProxy_SanitizesSecretsAndUrls()
    {
        await using var server = new LoopbackDiagServer();
        await using var proxy = new LoopbackHttpProxy();

        using var directProvider = new ProxyGenerationProvider(
            new ProxyRoute(ProxyMode.Direct, null), "FireAxe-Test/1.0");
        using var proxyProvider = new ProxyGenerationProvider(
            new ProxyRoute(ProxyMode.Custom, proxy.Endpoint), "FireAxe-Test/1.0", "u", "p");

        bool Policy(Uri uri) => uri.Host == server.BaseUri.Host && uri.Port == server.BaseUri.Port;
        using var directTransport = new DownloaderTransport(new(), samplePolicy: Policy);
        using var proxyTransport = new DownloaderTransport(new(), samplePolicy: Policy);

        var directProfile = await WorkshopRouteDiagnostics.RunProfileAsync(
            "直连",
            ProxyMode.Direct,
            directProvider,
            [2121557118UL],
            directTransport,
            $"{server.BaseUri}api",
            id => $"{server.BaseUri}page?id={id}",
            Policy,
            Policy,
            CancellationToken.None);

        var proxyProfile = await WorkshopRouteDiagnostics.RunProfileAsync(
            "自定义代理",
            ProxyMode.Custom,
            proxyProvider,
            [2121557118UL],
            proxyTransport,
            $"{server.BaseUri}api",
            id => $"{server.BaseUri}page?id={id}",
            Policy,
            Policy,
            CancellationToken.None);

        var directItem = Assert.Single(directProfile.Items);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, directItem.SteamApi.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, directItem.WorkshopPage.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, directItem.PreviewCdn.Kind);
        Assert.Equal(WorkshopRouteDiagnostics.ProbePrefixBytes, directItem.PreviewCdn.BytesRead);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, directItem.VpkCdn.Kind);
        Assert.Equal(WorkshopRouteDiagnostics.ProbePrefixBytes, directItem.VpkCdn.BytesRead);

        var proxyItem = Assert.Single(proxyProfile.Items);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, proxyItem.SteamApi.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, proxyItem.WorkshopPage.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, proxyItem.PreviewCdn.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, proxyItem.VpkCdn.Kind);
        Assert.True(proxy.AuthorizedRequests >= 4);

        var report = new WorkshopRouteDiagnosticReport(
            DateTimeOffset.UtcNow,
            "电信",
            [2121557118UL],
            [directProfile, proxyProfile]);
        string md = WorkshopRouteDiagnostics.FormatMarkdownReport(report);

        Assert.Contains("电信", md);
        Assert.Contains("2121557118", md);
        Assert.Contains("四阶段全部畅通（1/1）", md);
        // Must never leak proxy endpoint, credentials, or raw URLs.
        Assert.DoesNotContain(proxy.Endpoint.Authority, md);
        Assert.DoesNotContain("secret-token-should-not-leak", md);
        Assert.DoesNotContain("secret-vpk-path", md);
        Assert.DoesNotContain("dTpw", md);
    }

    [Fact]
    public async Task PartialFailure_ApiOkButVpkTimeout_ReportsStagedVerdict()
    {
        await using var server = new LoopbackDiagServer();
        using var directProvider = new ProxyGenerationProvider(
            new ProxyRoute(ProxyMode.Direct, null), "FireAxe-Test/1.0");
        bool Policy(Uri uri) => uri.Host == server.BaseUri.Host && uri.Port == server.BaseUri.Port;
        using var timeoutTransport = new TimeoutVpkTransport();

        var profile = await WorkshopRouteDiagnostics.RunProfileAsync(
            "直连",
            ProxyMode.Direct,
            directProvider,
            [2121557118UL],
            timeoutTransport,
            $"{server.BaseUri}api",
            id => $"{server.BaseUri}page?id={id}",
            Policy,
            Policy,
            CancellationToken.None);

        var item = Assert.Single(profile.Items);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, item.SteamApi.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, item.PreviewCdn.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Failed, item.VpkCdn.Kind);
        Assert.Equal(NetworkError.Timeout, item.VpkCdn.Error);

        string md = WorkshopRouteDiagnostics.FormatMarkdownReport(
            new WorkshopRouteDiagnosticReport(DateTimeOffset.UtcNow, "联通", [2121557118UL], [profile]));
        Assert.Contains("已查到详情", md);
        Assert.Contains("VPK CDN 存在超时或失败", md);
    }

    [Fact]
    public async Task SteamApiFailure_SkipsCdnStages_StillProbesPage()
    {
        await using var server = new LoopbackDiagServer { FailApiWith503 = true };
        using var provider = new ProxyGenerationProvider(
            new ProxyRoute(ProxyMode.Direct, null), "FireAxe-Test/1.0");
        bool Policy(Uri uri) => uri.Host == server.BaseUri.Host && uri.Port == server.BaseUri.Port;
        using var transport = new DownloaderTransport(new(), samplePolicy: Policy);

        var profile = await WorkshopRouteDiagnostics.RunProfileAsync(
            "直连",
            ProxyMode.Direct,
            provider,
            [2121557118UL],
            transport,
            $"{server.BaseUri}api",
            id => $"{server.BaseUri}page?id={id}",
            Policy,
            Policy,
            CancellationToken.None);

        var item = Assert.Single(profile.Items);
        Assert.Equal(RouteProbeOutcomeKind.Failed, item.SteamApi.Kind);
        Assert.Equal(NetworkError.Service, item.SteamApi.Error);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, item.SteamApi.Status);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, item.WorkshopPage.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Skipped, item.PreviewCdn.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Skipped, item.VpkCdn.Kind);
    }

    [Fact]
    public async Task UntrustedCdnHosts_AreRejectedWithoutMakingRequests()
    {
        await using var server = new LoopbackDiagServer { ReturnUntrustedUrls = true };
        using var provider = new ProxyGenerationProvider(
            new ProxyRoute(ProxyMode.Direct, null), "FireAxe-Test/1.0");
        bool ApiOnlyPolicy(Uri uri) => false;
        using var transport = new DownloaderTransport(new(), samplePolicy: ApiOnlyPolicy);

        var profile = await WorkshopRouteDiagnostics.RunProfileAsync(
            "直连",
            ProxyMode.Direct,
            provider,
            [2121557118UL],
            transport,
            $"{server.BaseUri}api",
            id => $"{server.BaseUri}page?id={id}",
            ApiOnlyPolicy,
            ApiOnlyPolicy,
            CancellationToken.None);

        var item = Assert.Single(profile.Items);
        Assert.Equal(RouteProbeOutcomeKind.Succeeded, item.SteamApi.Kind);
        Assert.Equal(RouteProbeOutcomeKind.Failed, item.PreviewCdn.Kind);
        Assert.Equal(NetworkError.InvalidContent, item.PreviewCdn.Error);
        Assert.Equal(RouteProbeOutcomeKind.Failed, item.VpkCdn.Kind);
        Assert.Equal(NetworkError.InvalidContent, item.VpkCdn.Error);
        Assert.Equal(0, server.UntrustedHits);

        Assert.True(WorkshopRouteDiagnostics.IsSteamPreviewImage(new Uri("https://images.steamusercontent.com/ugc/1/A/")));
        Assert.False(WorkshopRouteDiagnostics.IsSteamPreviewImage(new Uri("http://images.steamusercontent.com/ugc/1/A/")));
        Assert.False(WorkshopRouteDiagnostics.IsSteamPreviewImage(new Uri("https://evil.invalid/cover.jpg")));
    }

    [Fact]
    public void CliParser_ValidatesOptionsAndRejectsEmbeddedCredentials()
    {
        Assert.True(RouteDiagnosticsCliParser.TryParse(["--help"], out _, out bool help, out var err));
        Assert.True(help);
        Assert.Null(err);

        Assert.True(RouteDiagnosticsCliParser.TryParse(
            ["--isp", "移动", "--ids", "2121557118,549542901,2121557118", "--mode", "both", "--proxy", "http://127.0.0.1:7890", "--out", "diag.md"],
            out var opts, out help, out err));
        Assert.False(help);
        Assert.NotNull(opts);
        Assert.Equal("移动", opts.IspLabel);
        Assert.Equal([2121557118UL, 549542901UL], opts.SampleIds);
        Assert.Equal(RouteDiagnosticsRunMode.Both, opts.RunMode);
        Assert.Equal(ProxyMode.Custom, opts.ProxyProfileMode);
        Assert.Equal("http://127.0.0.1:7890/", opts.CustomProxyEndpoint!.AbsoluteUri);
        Assert.Equal("diag.md", opts.OutputPath);

        Assert.False(RouteDiagnosticsCliParser.TryParse(["--proxy", "http://user:pass@127.0.0.1:7890"], out _, out _, out _));
        Assert.False(RouteDiagnosticsCliParser.TryParse(["--proxy-mode", "system", "--proxy", "http://127.0.0.1:7890"], out _, out _, out _));
        Assert.False(RouteDiagnosticsCliParser.TryParse(["--proxy-mode", "custom"], out _, out _, out _));
        Assert.False(RouteDiagnosticsCliParser.TryParse(["--ids", "abc"], out _, out _, out _));
    }

    [Fact]
    public async Task PublishedFileUtils_PropagatesFailureStageForApiAndWorkshopPage()
    {
        var apiFailHandler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.ServiceUnavailable, "unavailable");
        using (var client = new HttpClient(apiFailHandler))
        {
            PublishedFileUtils.TransientRetryBaseDelay = TimeSpan.Zero;
            var res = await PublishedFileUtils.GetPublishedFileDetailsAsync(777, client, null, CancellationToken.None);
            Assert.Equal(GetPublishedFileDetailsResultStatus.Failed, res.Status);
            Assert.Equal(WorkshopFailureStage.DetailsApi, res.FailureStage);
            Assert.Equal(NetworkError.Service, res.FailureReason);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, res.FailureStatus);
        }

        var pageFailHandler = new StubHttpMessageHandler()
            .Map(Fixtures.LegacyFragment, HttpStatusCode.OK, Fixtures.Result9)
            .Map(Fixtures.PageFragment, HttpStatusCode.BadGateway, "bad gateway");
        using (var client = new HttpClient(pageFailHandler))
        {
            var res = await PublishedFileUtils.GetPublishedFileDetailsAsync(888, client, null, CancellationToken.None);
            Assert.Equal(GetPublishedFileDetailsResultStatus.Failed, res.Status);
            Assert.Equal(WorkshopFailureStage.WorkshopPage, res.FailureStage);
            Assert.Equal(NetworkError.Service, res.FailureReason);
            Assert.Equal(HttpStatusCode.BadGateway, res.FailureStatus);
        }
    }
}

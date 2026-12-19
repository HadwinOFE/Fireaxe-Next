using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;

namespace FireAxe.Core.Tests;

public class NetworkTransportTests
{
    private const string Target = "http://files.invalid/sample.vpk";
    private static bool TestFile(Uri uri) => uri.Host == "files.invalid";

    private static DownloadService TestService(ProxyGenerationProvider routes, DownloadServiceSettings? settings = null)
    {
        settings ??= new();
        return new DownloadService(settings, routes, new DownloaderTransport(settings, transferPolicy: TestFile));
    }
    private static readonly byte[] Data = MakeVpk();
    private static byte[] MakeVpk()
    {
        byte[] data = new byte[256 * 1024];
        new Random(123).NextBytes(data);
        new byte[] { 0x34, 0x12, 0xaa, 0x55 }.CopyTo(data, 0);
        return data;
    }

    internal sealed class Server : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _server;
        private readonly List<Task> _connections = [];
        internal readonly ConcurrentQueue<string> Requests = new();
        internal readonly TaskCompletionSource FirstHead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource FirstChunk = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task HeadGate = Task.CompletedTask;
        internal Task BodyGate = Task.CompletedTask;
        internal bool RequireAuth;
        internal bool Reject;
        internal bool NoRanges;
        internal bool AllowFirstChunk;
        internal string Tag = "v1";
        internal bool FailHead;
        internal bool FailGet;
        internal string? HeadRedirect;
        internal string? GetRedirect;
        internal long? DeclaredLength;
        internal X509Certificate2? Certificate;

        public Server()
        {
            _listener.Start();
            _server = Accept();
        }

        internal Uri Endpoint => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        internal ProxyRoute Route => new(ProxyMode.Custom, Endpoint);

        private async Task Accept()
        {
            try
            {
                while (true) _connections.Add(Serve(await _listener.AcceptTcpClientAsync(_stop.Token)));
            }
            catch (OperationCanceledException) { }
        }

        private async Task Serve(TcpClient client)
        {
            using var owned = client;
            var ct = _stop.Token;
            using var stream = client.GetStream();
            try
            {
                if (Certificate != null && !RequireAuth)
                {
                    Requests.Enqueue("TLS");
                    using var tls = new SslStream(stream);
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate }, ct);
                    return;
                }
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                string first = await reader.ReadLineAsync(ct) ?? "";
                string? range = null;
                bool authorized = false;
                while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
                {
                    if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase)) range = line[13..];
                    if (line.Equals("Proxy-Authorization: Basic dTpw", StringComparison.OrdinalIgnoreCase)) authorized = true;
                }
                Requests.Enqueue(first + " " + range);
                async Task Header(string status, string fields) => await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nConnection: close\r\n{fields}\r\n\r\n"), ct);
                if (Reject || RequireAuth && !authorized)
                {
                    await Header("407 Proxy Authentication Required", "Proxy-Authenticate: Basic realm=\"test\"\r\nContent-Length: 0");
                    return;
                }
                if (Certificate != null)
                {
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), ct);
                    Requests.Enqueue("TLS");
                    using var tunnel = new SslStream(stream);
                    await tunnel.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate }, ct);
                    return;
                }
                if (first.StartsWith("HEAD"))
                {
                    FirstHead.TrySetResult();
                    await HeadGate.WaitAsync(ct);
                    if (HeadRedirect != null)
                        await Header("302 Found", $"Location: {HeadRedirect}\r\nContent-Length: 0");
                    else
                        await Header(FailHead ? "405 Method Not Allowed" : "200 OK", $"Content-Length: {DeclaredLength ?? Data.Length}");
                    return;
                }
                if (GetRedirect != null)
                {
                    await Header("307 Temporary Redirect", $"Location: {GetRedirect}\r\nContent-Length: 0");
                    return;
                }
                if (FailGet)
                {
                    await Header("407 Proxy Authentication Required", "Content-Length: 0");
                    return;
                }
                int start = 0, end = Data.Length - 1;
                string fields = $"ETag: \"{Tag}\"\r\n";
                if (!NoRanges && range != null)
                {
                    var pair = range.Split('-');
                    start = int.Parse(pair[0]);
                    end = int.Parse(pair[1]);
                    fields += $"Content-Range: bytes {start}-{end}/{DeclaredLength ?? Data.Length}\r\n";
                }
                int count = end - start + 1;
                await Header(!NoRanges && range != null ? "206 Partial Content" : "200 OK", fields + $"Content-Length: {count}");
                if (count > 1)
                {
                    FirstChunk.TrySetResult();
                    if (!AllowFirstChunk || start > 0) await BodyGate.WaitAsync(ct);
                }
                await stream.WriteAsync(Data.AsMemory(start, count), ct);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or AuthenticationException) { }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await _server;
            _listener.Stop();
            await Task.WhenAll(_connections);
            _stop.Dispose();
        }
    }

    [Fact]
    public async Task HotSwitchPinsRunningDownloadAndQueuedItemUsesNewRoute()
    {
        using var temp = new TempDirectory();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var a = new Server { HeadGate = release.Task };
        await using var b = new Server { FailHead = true };
        using var routes = new ProxyGenerationProvider(a.Route, "Tests/1");
        await using var service = TestService(routes, new() { MaxConcurrentDownloads = 1, BlockSizeBytes = 65536 });
        using var first = service.Download(Target, Path.Join(temp.Path, "a.vpk"));
        await a.FirstHead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Preparing, first.Status);
        using var queued = service.Download(Target, Path.Join(temp.Path, "b.vpk"));
        first.Pause();
        routes.PublishAfterSave(b.Route, "", "", () => { });
        release.SetResult();
        using var timeout = new CancellationTokenSource(5000);
        while (first.TotalBytes == 0) await Task.Delay(10, timeout.Token);
        Assert.Equal(Data.Length, first.TotalBytes);
        Assert.Equal(DownloadStatus.PreparingAndPaused, first.Status);
        Assert.Single(a.Requests);
        await queued.WaitAsync().WaitAsync(timeout.Token);
        Assert.Equal(DownloadStatus.Succeeded, queued.Status);
        Assert.Equal(DownloadStatus.PreparingAndPaused, first.Status);
        first.Resume();
        await Task.WhenAll(first.WaitAsync(), queued.WaitAsync()).WaitAsync(TimeSpan.FromSeconds(10));
        foreach (var item in new[] { first, queued })
        {
            Assert.True(item.Status == DownloadStatus.Succeeded, item.Status == DownloadStatus.Failed ? item.Exception.ToString() : item.Status.ToString());
            Assert.Equal(Data, File.ReadAllBytes(item.FilePath));
        }
        foreach (var proxy in new[] { a, b })
        {
            Assert.Single(proxy.Requests, line => line.StartsWith("HEAD "));
            Assert.Contains(proxy.Requests, line => line.StartsWith("GET " + Target));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SampleUsesActualDownloaderAndSupportsBoundedPrefix(bool noRange)
    {
        await using var proxy = new Server { NoRanges = noRange, RequireAuth = true };
        using var routes = new ProxyGenerationProvider(proxy.Route, "Tests/1", "u", "p");
        using var lease = routes.Acquire();
        using var transport = new DownloaderTransport(new(), samplePolicy: uri => uri.Host == "files.invalid");
        using var timeout = new CancellationTokenSource(5000);
        Assert.Equal(65536, await transport.ReadSampleAsync(lease, new Uri(Target), 65536, timeout.Token));
        Assert.All(proxy.Requests, line => Assert.StartsWith("GET ", line));
        if (!noRange) Assert.Contains(proxy.Requests, line => line.EndsWith("0-65535"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProxyAuthFailureStopsAfterOneProbe(bool tunnel)
    {
        await using var proxy = new Server { Reject = true };
        using var routes = new ProxyGenerationProvider(proxy.Route, "Tests/1");
        using var lease = routes.Acquire();
        var uri = new Uri((tunnel ? "https" : "http") + "://cdn.steamusercontent.com/test");
        using var transport = new DownloaderTransport(new(), samplePolicy: target => target == uri);
        using var temp = new TempDirectory();
        await using var service = new DownloadService(new(), routes,
            new DownloaderTransport(new(), transferPolicy: target => target == uri));
        using var item = service.Download(uri.AbsoluteUri, Path.Join(temp.Path, "x.vpk"));
        await item.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(NetworkError.ProxyAuthentication, Assert.IsType<NetworkFailure>(item.Exception).Reason);
        Assert.Single(proxy.Requests);
        proxy.Reject = tunnel;
        proxy.FailGet = true;
        proxy.Requests.Clear();
        using var timeout = new CancellationTokenSource(5000);
        var error = await Assert.ThrowsAsync<NetworkFailure>(() => transport.ReadSampleAsync(lease,
            uri, 65536, timeout.Token));
        Assert.Equal(NetworkError.ProxyAuthentication, error.Reason);
        Assert.Single(proxy.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlatformRejectsUntrustedCertificateWithoutRetry(bool authenticatedTunnel)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        await using var server = new Server { Certificate = certificate, RequireAuth = authenticatedTunnel };
        using var routes = new ProxyGenerationProvider(authenticatedTunnel ? server.Route : new(ProxyMode.Direct, null), "Tests/1", "u", "p");
        using var lease = routes.Acquire();
        using var transport = new DownloaderTransport(new(), samplePolicy: uri => uri.IsLoopback);
        using var timeout = new CancellationTokenSource(5000);
        var error = await Assert.ThrowsAsync<NetworkFailure>(() => transport.ReadSampleAsync(lease,
            new UriBuilder(server.Endpoint) { Scheme = "https" }.Uri, 65536, timeout.Token));
        Assert.Equal(NetworkError.Tls, error.Reason);
        Assert.Single(server.Requests, line => line == "TLS");
        if (authenticatedTunnel) Assert.Contains(server.Requests, line => line.StartsWith("CONNECT "));
    }

    [Fact]
    public async Task StreamingResponseSurvivesPublicationAndNewRequestUsesB()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var a = new Server { BodyGate = release.Task };
        await using var b = new Server();
        using var provider = new ProxyGenerationProvider(a.Route, "Tests/1");
        using var timeout = new CancellationTokenSource(5000);
        using var lease = provider.Acquire();
        using var response = await lease.Http.GetAsync(Target, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        provider.PublishAfterSave(b.Route, "", "", () => { });
        using var next = provider.Acquire();
        Assert.Equal(Data, await next.Http.GetByteArrayAsync(Target, timeout.Token));
        release.SetResult();
        Assert.Equal(Data, await response.Content.ReadAsByteArrayAsync(timeout.Token));
        Assert.Single(a.Requests);
        Assert.Single(b.Requests);
    }

    private sealed class HeadTimeout : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new TaskCanceledException();
    }

    [Fact]
    public async Task HeadTimeoutStillTransfersAndExplicitCancelPropagates()
    {
        using var temp = new TempDirectory();
        await using var server = new Server();
        using var routes = new ProxyGenerationProvider(server.Route, "Tests/1");
        var transport = new DownloaderTransport(new(), new HttpMessageInvoker(new HeadTimeout()), transferPolicy: TestFile);
        await using var service = new DownloadService(new(), routes, transport);
        using var item = service.Download(Target, Path.Join(temp.Path, "test.vpk"));
        await item.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Succeeded, item.Status);
        Assert.Equal(Data, File.ReadAllBytes(item.FilePath));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetContentLengthAsync(Target, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumeAfterFailureUsesNewGenerationAndChecksStrongValidator(bool changed)
    {
        using var temp = new TempDirectory();
        string path = Path.Join(temp.Path, "resume.vpk");
        await using var a = new Server { AllowFirstChunk = true, BodyGate = new TaskCompletionSource().Task };
        await using var b = new Server { Tag = changed ? "v2" : "v1" };
        using var routes = new ProxyGenerationProvider(a.Route, "Tests/1");
        using var interruption = new CancellationTokenSource();
        var transport = new InterruptibleTransport(interruption.Token);
        await using var service = new DownloadService(new(), routes, transport);
        using var timeout = new CancellationTokenSource(8000);
        using (var first = service.Download(Target, path))
        {
            await a.FirstChunk.Task.WaitAsync(timeout.Token);
            while (first.DownloadedBytes == 0) await Task.Delay(10, timeout.Token);
            interruption.Cancel();
            await first.WaitAsync().WaitAsync(timeout.Token);
            Assert.Equal(DownloadStatus.Failed, first.Status);
        }

        var manifest = File.ReadAllText(path + ".downloadinfo");
        Assert.DoesNotContain(Target, manifest);
        Assert.NotNull(ResumeRecord.Load(path, new Uri(Target)));
        routes.PublishAfterSave(b.Route, "", "", () => { });
        using var resumed = service.Download(Target, path);
        await resumed.WaitAsync().WaitAsync(timeout.Token);
        if (changed)
        {
            Assert.Equal(NetworkError.Resume, Assert.IsType<NetworkFailure>(resumed.Exception).Reason);
            Assert.False(File.Exists(path));
            Assert.Equal(manifest, File.ReadAllText(path + ".downloadinfo"));
            return;
        }
        Assert.True(resumed.Status == DownloadStatus.Succeeded, resumed.Status == DownloadStatus.Failed ? resumed.Exception.ToString() : "");
        Assert.Equal(Data, File.ReadAllBytes(path));
        Assert.DoesNotContain(b.Requests, r => r.EndsWith(" 0-65535"));
        Assert.False(File.Exists(path + ".downloadinfo"));
    }

    [Fact]
    public async Task IncompatibleLocalRecordIsCleanedAndExistingVpkIsNeverReplaced()
    {
        using var temp = new TempDirectory();
        string path = Path.Join(temp.Path, "kept.vpk");
        File.WriteAllText(path, "kept");
        File.WriteAllText(path + ".downloadinfo", "{}");
        File.WriteAllText(path + ".downloading", "old");
        await using var proxy = new Server();
        using var routes = new ProxyGenerationProvider(proxy.Route, "Tests/1");
        await using var service = TestService(routes);
        using var old = service.Download(Target, path);
        await old.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsAssignableFrom<IOException>(old.Exception);
        Assert.False(File.Exists(path + ".downloading"));
        File.WriteAllText(ResumeRecord.Stage(path), "staged");
        File.WriteAllText(ResumeRecord.Partial(path), "partial");
        service.PrepareRedownload(path);
        Assert.Equal(path, Assert.Single(Directory.GetFiles(temp.Path)));
        Assert.Equal("kept", File.ReadAllText(path));
        using var fresh = service.Download(Target, path);
        await fresh.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Failed, fresh.Status);
        Assert.Equal("kept", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.old-*"));
    }

    private sealed class InterruptibleTransport(CancellationToken interruption) : IVpkTransport
    {
        private readonly DownloaderTransport _inner = new(new() { BlockSizeBytes = 65536 }, transferPolicy: TestFile);

        public Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct)
            => _inner.ProbeLengthAsync(lease, url, ct);

        public async Task TransferAsync(IProxyLease lease, Uri url, string path, long? length,
            IProgress<TransferProgress> progress, ITransferControl control, CancellationToken ct)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, interruption);
            interruption = CancellationToken.None;
            await _inner.TransferAsync(lease, url, path, length, progress, control, linked.Token);
        }

        public Task<int> ReadSampleAsync(IProxyLease lease, Uri url, int maxBytes, CancellationToken ct)
            => throw new NotSupportedException();

        public void Dispose() => _inner.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelCleansTemporaryFilesAfterProbeOrTransfer(bool duringProbe)
    {
        using var temp = new TempDirectory();
        string path = Path.Join(temp.Path, "cancel.vpk");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new Server
        {
            HeadGate = duringProbe ? gate.Task : Task.CompletedTask,
            BodyGate = gate.Task,
            AllowFirstChunk = true,
            FailHead = !duringProbe
        };
        using var routes = new ProxyGenerationProvider(server.Route, "Tests/1");
        await using var service = TestService(routes, new() { BlockSizeBytes = 65536 });
        using var timeout = new CancellationTokenSource(8000);
        using var item = service.Download(Target, path);
        await server.FirstHead.Task.WaitAsync(timeout.Token);
        if (duringProbe)
        {
            Assert.Equal(DownloadStatus.Preparing, item.Status);
            File.WriteAllText(path, "kept");
            foreach (string file in ResumeRecord.TempFiles(path)) File.WriteAllText(file, "old");
        }
        else
        {
            while (item.DownloadedBytes == 0) await Task.Delay(10, timeout.Token);
            Assert.Equal(DownloadStatus.Running, item.Status);
            Assert.Equal(Data.Length, item.TotalBytes);
            Assert.True(File.Exists(ResumeRecord.Partial(path)));
            Assert.True(File.Exists(path + ".downloadinfo"));
        }
        item.Pause();
        Assert.Equal(duringProbe ? DownloadStatus.PreparingAndPaused : DownloadStatus.Paused, item.Status);
        item.Cancel();
        await item.WaitAsync().WaitAsync(timeout.Token);
        Assert.Equal(DownloadStatus.Cancelled, item.Status);
        if (duringProbe) Assert.Equal("kept", File.ReadAllText(path));
        else Assert.False(File.Exists(path));
        Assert.DoesNotContain(Directory.GetFiles(temp.Path), file => file != path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public async Task UnknownProgressNeverErasesKnownLength(long? unknown)
    {
        using var temp = new TempDirectory();
        await using var server = new Server { BodyGate = new TaskCompletionSource().Task };
        using var routes = new ProxyGenerationProvider(server.Route, "Tests/1");
        await using var service = TestService(routes);
        using var item = service.Download(Target, Path.Join(temp.Path, "progress.vpk"));
        await server.FirstChunk.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var progress = Assert.IsAssignableFrom<IProgress<TransferProgress>>(item);
        progress.Report(new(10, unknown, 5));
        Assert.Equal(Data.Length, item.TotalBytes);
        progress.Report(new(20, Data.Length + 1, 5));
        Assert.Equal(Data.Length + 1, item.TotalBytes);
        item.Cancel();
        await item.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Cancelled, item.Status);
    }

    [Fact]
    public void RemainingTimeRequiresKnownLengthAndValidSpeed()
    {
        Assert.True(double.IsNaN(DownloadService.EstimateRemainingSeconds(0, 1, 1)));
        Assert.True(double.IsNaN(DownloadService.EstimateRemainingSeconds(10, 11, 1)));
        Assert.True(double.IsNaN(DownloadService.EstimateRemainingSeconds(10, 1, 0)));
        Assert.True(double.IsNaN(DownloadService.EstimateRemainingSeconds(10, 1, double.PositiveInfinity)));
        Assert.Equal(0, DownloadService.EstimateRemainingSeconds(10, 10, 2));
        Assert.Equal(4.5, DownloadService.EstimateRemainingSeconds(10, 1, 2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausedTransferYieldsOnlySlotAndWaitsForItBeforeResuming(bool cancel)
    {
        using var temp = new TempDirectory();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var a = new Server { BodyGate = releaseA.Task, AllowFirstChunk = true };
        await using var b = new Server { BodyGate = releaseB.Task };
        using var routes = new ProxyGenerationProvider(a.Route, "Tests/1");
        await using var service = TestService(routes, new() { MaxConcurrentDownloads = 1, BlockSizeBytes = 65536 });
        using var first = service.Download(Target, Path.Join(temp.Path, "first.vpk"));
        while (first.DownloadedBytes == 0) await Task.Delay(10, timeout.Token);
        var control = Assert.IsAssignableFrom<ITransferControl>(first);
        var notifications = new ConcurrentQueue<bool>();
        control.PauseChanged += notifications.Enqueue;
        routes.PublishAfterSave(b.Route, "", "", () => { });
        using var second = service.Download(Target, Path.Join(temp.Path, "second.vpk"));
        first.Pause();
        await b.FirstChunk.Task.WaitAsync(timeout.Token);
        Assert.Equal(DownloadStatus.Paused, first.Status);
        Assert.True(Assert.Single(notifications));
        first.Resume();
        Assert.Equal(DownloadStatus.Paused, first.Status);
        if (cancel)
        {
            first.Cancel();
            await first.WaitAsync().WaitAsync(timeout.Token);
            Assert.Equal(DownloadStatus.Cancelled, first.Status);
            Assert.True(Assert.Single(notifications));
            Assert.DoesNotContain(ResumeRecord.TempFiles(first.FilePath), File.Exists);
        }
        releaseB.SetResult();
        await second.WaitAsync().WaitAsync(timeout.Token);
        Assert.Equal(DownloadStatus.Succeeded, second.Status);
        Assert.Equal(Data, File.ReadAllBytes(second.FilePath));
        if (!cancel)
        {
            while (notifications.Count < 2) await Task.Delay(10, timeout.Token);
            Assert.Equal([true, false], notifications.ToArray());
            releaseA.SetResult();
            await first.WaitAsync().WaitAsync(timeout.Token);
            Assert.Equal(DownloadStatus.Succeeded, first.Status);
            Assert.Equal(Data, File.ReadAllBytes(first.FilePath));
        }
    }

    [Theory]
    [InlineData("http://other.invalid/mod.vpk", 1)]
    [InlineData("http://127.0.0.1/local", 1)]
    [InlineData("http://[::ffff:10.0.0.1]/local", 1)]
    [InlineData("http://user@files.invalid/other", 1)]
    [InlineData("/redirect-loop", 6)]
    public async Task HeadTransferAndSampleRejectInvalidRedirectsBeforeSending(string location, int expected)
    {
        using var temp = new TempDirectory();
        await using var server = new Server { HeadRedirect = location, GetRedirect = location };
        using var routes = new ProxyGenerationProvider(server.Route, "Tests/1");
        using var lease = routes.Acquire();
        using var transport = new DownloaderTransport(new(), samplePolicy: TestFile, transferPolicy: TestFile);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<NetworkFailure>(() =>
            transport.ProbeLengthAsync(lease, new Uri(Target), timeout.Token));
        Assert.Equal(NetworkError.InvalidContent, error.Reason);
        Assert.Equal(expected, server.Requests.Count);
        Assert.All(server.Requests, line => Assert.StartsWith("HEAD http://files.invalid/", line));
        server.Requests.Clear();
        server.HeadRedirect = null;
        await using var service = TestService(routes);
        using var item = service.Download(Target, Path.Join(temp.Path, "mod.vpk"));
        await item.WaitAsync().WaitAsync(timeout.Token);
        Assert.Equal(NetworkError.InvalidContent, Assert.IsType<NetworkFailure>(item.Exception).Reason);
        Assert.Equal(expected + 1, server.Requests.Count);
        Assert.All(server.Requests, line => Assert.Contains(" http://files.invalid/", line));
        server.Requests.Clear();
        error = await Assert.ThrowsAsync<NetworkFailure>(() =>
            transport.ReadSampleAsync(lease, new Uri(Target), 65536, timeout.Token));
        Assert.Equal(NetworkError.InvalidContent, error.Reason);
        Assert.Equal(expected, server.Requests.Count);
        Assert.All(server.Requests, line => Assert.StartsWith("GET http://files.invalid/", line));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsOversizeFromHeadOrRangeProbe(bool failHead)
    {
        using var temp = new TempDirectory();
        await using var server = new Server { FailHead = failHead, DeclaredLength = 16L * 1024 * 1024 * 1024 + 1 };
        using var routes = new ProxyGenerationProvider(server.Route, "Tests/1");
        await using var service = TestService(routes);
        using var item = service.Download(Target, Path.Join(temp.Path, "large.vpk"));
        await item.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(NetworkError.InvalidContent, Assert.IsType<NetworkFailure>(item.Exception).Reason);
        Assert.Equal(failHead ? 2 : 1, server.Requests.Count);
        Assert.False(File.Exists(item.FilePath));
    }

    [Theory]
    [InlineData("no-manifest")]
    [InlineData("no-partial")]
    [InlineData("invalid-manifest")]
    [InlineData("invalid-tail")]
    [InlineData("staged")]
    public async Task InvalidOrMissingLocalResumeStateRestartsCleanly(string scenario)
    {
        using var temp = new TempDirectory();
        string path = Path.Join(temp.Path, "retry.vpk");
        if (scenario == "staged") File.WriteAllText(ResumeRecord.Stage(path), "old");
        else
        {
            if (scenario != "no-partial") File.WriteAllText(ResumeRecord.Partial(path), "partial");
            if (scenario == "invalid-manifest") File.WriteAllText(path + ".downloadinfo", "{");
            else if (scenario != "no-manifest") ResumeRecord.Create(path, new Uri(Target), Data.Length, "\"v1\"").Save(path);
        }
        await using var server = new Server();
        using var routes = new ProxyGenerationProvider(server.Route, "Tests/1");
        await using var service = TestService(routes);
        using var item = service.Download(Target, path);
        await item.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Succeeded, item.Status);
        Assert.Equal(Data, File.ReadAllBytes(path));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(temp.Path)));
    }

    [Theory]
    [InlineData("a.vpk.DOWNLOADING", true)]
    [InlineData("a.vpk.downloadinfo", true)]
    [InlineData("a.vpk.pending", true)]
    [InlineData("a.vpk.pending.downloading.old-bcd69c07c04d43b090e8b8006304bfb8", true)]
    [InlineData("a.pending.OLD-abc", true)]
    [InlineData("a.downloadinfo.old-xyz", true)]
    [InlineData("a.vpk", false)]
    [InlineData("a.workshop", false)]
    [InlineData("a.pending.old-abc.png", false)]
    [InlineData("a.downloadinfo.old-abc.jpg", false)]
    [InlineData("a.vpk.old-abc", false)]
    public void RecognizesOnlyDownloadTemporaryNames(string name, bool expected)
    {
        Assert.Equal(expected, ResumeRecord.IsDownloadTempFileName(name));
    }
}

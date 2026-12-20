using System.Net;
using System.Net.Http.Headers;
using Downloader;

namespace FireAxe;

internal readonly record struct TransferProgress(long Received, long? Total, double BytesPerSecond);

internal interface ITransferControl
{
    bool IsPaused { get; }
    event Action<bool>? PauseChanged;
}

internal interface IVpkTransport : IDisposable
{
    Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct);
    Task<int> ReadSampleAsync(IProxyLease lease, Uri url, int maxBytes, CancellationToken ct);
    Task TransferAsync(IProxyLease lease, Uri url, string path, long? length,
        IProgress<TransferProgress> progress, ITransferControl control, CancellationToken ct);
}

internal sealed class DownloaderTransport(DownloadServiceSettings settings, HttpMessageInvoker? headOverride = null,
    Func<Uri, bool>? samplePolicy = null, Func<Uri, bool>? transferPolicy = null) : IVpkTransport
{
    internal const long MaxDownloadBytes = 16L * 1024 * 1024 * 1024;

    public void Dispose() => headOverride?.Dispose();

    public Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct)
        => ProbeLengthAsync(lease, url, ct, transferPolicy ?? ConnectionDiagnostics.IsSteamFile);

    // The standalone proxy diagnostic accepts a public test endpoint but cannot redirect elsewhere.
    internal Task<long?> ProbeDiagnosticLengthAsync(IProxyLease lease, Uri url, CancellationToken ct)
        => ProbeLengthAsync(lease, url, ct, target => target == url && ConnectionDiagnostics.IsPublicHost(target));

    private async Task<long?> ProbeLengthAsync(IProxyLease lease, Uri url, CancellationToken ct, Func<Uri, bool> policy)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await ConnectionDiagnostics.SendWithRedirectsAsync(
                headOverride ?? ProxyGenerationProvider.Files(lease), HttpMethod.Head, url, policy, timeout.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                throw new NetworkFailure(NetworkError.ProxyAuthentication);
            var headers = response.Content.Headers;
            if (response.IsSuccessStatusCode &&
                (headers.ContentLength > MaxDownloadBytes || headers.ContentRange?.Length > MaxDownloadBytes))
                throw new NetworkFailure(NetworkError.InvalidContent);
            return response.StatusCode == HttpStatusCode.OK && headers.ContentRange == null &&
                headers.ContentEncoding.Count == 0 && headers.ContentLength is > 0 ? headers.ContentLength : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (HttpRequestException ex)
        {
            ct.ThrowIfCancellationRequested();
            var failure = NetworkFailure.Classify(ex);
            if (failure.Reason is NetworkError.Tls or NetworkError.ProxyAuthentication or NetworkError.ProxyConnection)
                throw failure;
            return null;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException) { return null; }
    }

    private static DownloadConfiguration Configure(FileHandler handler, int chunks)
    {
        var config = new DownloadConfiguration
        {
            ChunkCount = chunks,
            ParallelCount = chunks,
            ParallelDownload = chunks > 1,
            BlockTimeout = 10000,
            HttpClientTimeout = 30000,
            MaxTryAgainOnFailure = 2,
            CustomHttpMessageHandlerFactory = () => handler,
            DownloadFileExtension = IDownloadService.DownloadingFileExtension,
            FileExistPolicy = FileExistPolicy.Exception,
            ClearPackageOnCompletionWithFailure = false,
            EnableAutoResumeDownload = true
        };
        config.RequestConfiguration.AllowAutoRedirect = false;
        config.RequestConfiguration.AutomaticDecompression = DecompressionMethods.None;
        return config;
    }

    public async Task TransferAsync(IProxyLease lease, Uri url, string path, long? length,
        IProgress<TransferProgress> progress, ITransferControl control, CancellationToken ct)
    {
        if (length > MaxDownloadBytes) throw new NetworkFailure(NetworkError.InvalidContent);
        var previous = ResumeRecord.Load(path, url);
        long block = settings.BlockSizeBytes > 0 ? settings.BlockSizeBytes : 5 * 1024 * 1024;
        int max = Math.Clamp(settings.MaxThreads, 1, 16);
        int chunks = length is > 0 ? (int)Math.Min(1 + (length.Value - 1) / block, max) : max;
        using var handler = new FileHandler(lease, url, transferPolicy ?? ConnectionDiagnostics.IsSteamFile, path, previous);
        await using var download = new Downloader.DownloadService(Configure(handler, chunks));
        Exception? error = null;
        download.DownloadFileCompleted += (_, e) => error = e.Error;
        download.DownloadProgressChanged += (_, e) =>
        {
            if (e.ReceivedBytesSize > MaxDownloadBytes || e.TotalBytesToReceive > MaxDownloadBytes)
            {
                handler.RejectOversize();
                download.CancelAsync();
                return;
            }
            progress.Report(new(e.ReceivedBytesSize, e.TotalBytesToReceive > 0 ? e.TotalBytesToReceive :
                handler.ExpectedLength ?? length, e.BytesPerSecondSpeed));
        };
        var pauseGate = new object();
        bool finished = false;
        void ApplyPause(bool _)
        {
            // DownloadStarted can race a pause notification. Apply the latest state in order.
            lock (pauseGate)
            {
                if (finished || ct.IsCancellationRequested) return;
                if (control.IsPaused) download.Pause();
                else download.Resume();
            }
        }
        control.PauseChanged += ApplyPause;
        download.DownloadStarted += (_, _) => ApplyPause(control.IsPaused);
        // CancelAsync also releases Downloader's internal pause gate.
        using var registration = ct.Register(download.CancelAsync);
        try
        {
            await download.DownloadFileTaskAsync(url.AbsoluteUri, ResumeRecord.Stage(path), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (handler.Failure != null) throw handler.Failure;
            if (download.Status != Downloader.DownloadStatus.Completed || error != null)
                throw NetworkFailure.Classify(error ?? new IOException());
            var actual = new FileInfo(ResumeRecord.Stage(path)).Length;
            if (actual is <= 0 or > MaxDownloadBytes || handler.ExpectedLength is > 0 && actual != handler.ExpectedLength)
                throw new NetworkFailure(NetworkError.InvalidContent);
            progress.Report(new(actual, actual, 0));
        }
        catch (OperationCanceledException) when (handler.Failure != null && !ct.IsCancellationRequested)
        {
            throw handler.Failure;
        }
        finally
        {
            control.PauseChanged -= ApplyPause;
            lock (pauseGate) finished = true;
            await download.Package.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task<int> ReadSampleAsync(IProxyLease lease, Uri url, int maxBytes, CancellationToken ct)
    {
        using var handler = new FileHandler(lease, url, samplePolicy ?? ConnectionDiagnostics.IsSteamFile, sampleLimit: maxBytes);
        var config = Configure(handler, 1);
        config.EnableAutoResumeDownload = false;
        config.MaxTryAgainOnFailure = 0;
        config.RangeDownload = true;
        config.RangeHigh = maxBytes - 1;
        await using var download = new Downloader.DownloadService(config);
        Exception? error = null;
        download.DownloadFileCompleted += (_, e) => error = e.Error;
        try
        {
            using var stream = await download.DownloadFileTaskAsync(url.AbsoluteUri, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (handler.Failure != null) throw handler.Failure;
            if (handler.PrefixBytes > 0) return handler.PrefixBytes;
            if (download.Status != Downloader.DownloadStatus.Completed || stream == null || error != null)
                throw NetworkFailure.Classify(error ?? new IOException());
            return await ReadPrefixAsync(stream, maxBytes, ct).ConfigureAwait(false);
        }
        finally { await download.Package.DisposeAsync().ConfigureAwait(false); }
    }

    private static async Task<int> ReadPrefixAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buffer = new byte[count];
        int read = await stream.ReadAtLeastAsync(buffer, count, false, ct).ConfigureAwait(false);
        if (read != count || !buffer.AsSpan().StartsWith(new byte[] { 0x34, 0x12, 0xaa, 0x55 }))
            throw new NetworkFailure(NetworkError.InvalidContent);
        return read;
    }

    // One wrapper per transfer. The generation owns the underlying pool.
    private sealed class FileHandler(IProxyLease lease, Uri source, Func<Uri, bool> policy, string? path = null,
        ResumeRecord? previous = null, int sampleLimit = 0) : HttpMessageHandler
    {
        private NetworkFailure? _failure;
        private ResumeRecord? _identity;
        public NetworkFailure? Failure => Volatile.Read(ref _failure);
        public long? ExpectedLength => _identity?.Length;
        public int PrefixBytes { get; private set; }

        public void RejectOversize() =>
            Interlocked.CompareExchange(ref _failure, new NetworkFailure(NetworkError.InvalidContent), null);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Failure is { } terminal) throw terminal;
            try
            {
                request.Headers.AcceptEncoding.Clear();
                request.Headers.AcceptEncoding.ParseAdd("identity");
                if (_identity?.ETag is { } tag && request.Headers.Range != null)
                    request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(tag));

                if (source.Scheme == "https" && request.RequestUri!.Scheme != "https")
                    throw new NetworkFailure(NetworkError.InvalidContent);
                var response = await ConnectionDiagnostics.SendWithRedirectsAsync(ProxyGenerationProvider.Files(lease),
                    HttpMethod.Get, request.RequestUri!, policy, ct, request.Headers).ConfigureAwait(false);
                try
                {
                    if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
                        throw new NetworkFailure(NetworkError.ProxyAuthentication);
                    if (!response.IsSuccessStatusCode)
                    {
                        if (previous != null && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                            throw new NetworkFailure(NetworkError.Resume);
                        if (sampleLimit > 0 && response.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
                            throw new NetworkFailure(NetworkError.Service, response.StatusCode);
                        return response;
                    }
                    if (sampleLimit > 0 && response.StatusCode == HttpStatusCode.OK)
                    {
                        // No range support. Consume only this response's prefix and abort the library probe.
                        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        PrefixBytes = await ReadPrefixAsync(body, sampleLimit, ct).ConfigureAwait(false);
                        throw new NotSupportedException("Prefix collected.");
                    }
                    ValidateResponse(request, response);
                    return response;
                }
                catch { response.Dispose(); throw; }
            }
            catch (Exception ex) when (ex is NetworkFailure or HttpRequestException)
            {
                var failure = NetworkFailure.Classify(ex);
                if (ex is HttpRequestException && failure.Reason is NetworkError.Network or NetworkError.Service)
                    throw;
                Interlocked.CompareExchange(ref _failure, failure, null);
                throw failure;
            }
        }

        private void ValidateResponse(HttpRequestMessage request, HttpResponseMessage response)
        {
            var range = request.Headers.Range?.Ranges.FirstOrDefault();
            var headers = response.Content.Headers;
            var part = headers.ContentRange;
            var etag = response.Headers.ETag is { IsWeak: false } strong ? strong.Tag : null;
            bool partial = response.StatusCode == HttpStatusCode.PartialContent;
            if (headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase))
                || partial && (range == null || part?.From != range.From || part?.To != range.To ||
                    part?.Length is not > 0 || part.To >= part.Length ||
                    headers.ContentLength is long n && n != part.To - part.From + 1)
                || sampleLimit > 0 && (!partial || part!.To >= sampleLimit))
                throw new NetworkFailure(NetworkError.InvalidContent);
            long total = (partial ? part?.Length : headers.ContentLength) ?? 0;
            if (path == null) return;
            if (total > MaxDownloadBytes || part?.Length > MaxDownloadBytes)
                throw new NetworkFailure(NetworkError.InvalidContent);
            if (_identity == null)
            {
                var record = ResumeRecord.Create(path, source, total, etag);
                if (previous != null && (!partial || previous != record))
                    throw new NetworkFailure(NetworkError.Resume);
                if (previous == null && partial && etag != null) record.Save(path);
                _identity = record;
            }
            else if (previous != null && (!partial || total != previous.Length || etag != previous.ETag)
                || _identity.ETag != null && etag != null && etag != _identity.ETag
                || _identity.Length > 0 && total > 0 && total != _identity.Length)
                throw new NetworkFailure(previous != null ? NetworkError.Resume : NetworkError.InvalidContent);
        }
    }
}

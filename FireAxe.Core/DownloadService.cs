namespace FireAxe;

public sealed class DownloadService : IDownloadService
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _slots;
    private readonly HashSet<Item> _active = [];
    private readonly IProxyGenerationProvider _routes;
    private readonly IDisposable? _ownedRoutes;
    private readonly IVpkTransport _transport;
    private bool _disposed;

    public DownloadService(DownloadServiceSettings settings, IProxyGenerationProvider routes)
        : this(settings, routes, new DownloaderTransport(settings)) { }

    internal DownloadService(DownloadServiceSettings settings, IProxyGenerationProvider routes, IVpkTransport transport)
    {
        _routes = routes;
        int limit = Math.Clamp(settings.MaxConcurrentDownloads, 1, 16);
        _slots = new SemaphoreSlim(limit, limit);
        _transport = transport;
    }

    internal DownloadService(DownloadServiceSettings settings, Func<DownloadServiceSettings, HttpMessageHandler> headHandlerFactory)
        : this(settings, new ProxyGenerationProvider(new(ProxyMode.System, null), "FireAxe-Next"),
            new DownloaderTransport(settings, new HttpMessageInvoker(headHandlerFactory(settings))))
    {
        _ownedRoutes = (IDisposable)_routes;
    }

    internal async Task<long> GetContentLengthAsync(string url, CancellationToken ct = default)
    {
        using var lease = _routes.Acquire();
        return await ProbeLengthAsync(lease, new Uri(url), ct, diagnostic: true).ConfigureAwait(false) ?? 0;
    }

    private Task<long?> ProbeLengthAsync(IProxyLease lease, Uri uri, CancellationToken ct, bool diagnostic = false)
        // Only the internal HEAD handler fixture owns routes. Its GETs still use the regular VPK policy.
        => (diagnostic || _ownedRoutes != null) && _transport is DownloaderTransport transport
            ? transport.ProbeDiagnosticLengthAsync(lease, uri, ct)
            : _transport.ProbeLengthAsync(lease, uri, ct);

    public static double EstimateRemainingSeconds(long total, long received, double speed)
        => total > 0 && received <= total && speed > 0 && double.IsFinite(speed)
            ? (total - received) / speed : double.NaN;

    public void PrepareRedownload(string filePath)
    {
        lock (_gate)
        {
            if (_active.Any(item => string.Equals(item.FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("This download path is already in use.");
            ResumeRecord.Quarantine(filePath);
        }
    }

    public IEnumerable<IDownloadItem> ActiveDownloadItems
    {
        get { lock (_gate) return [.. _active]; }
    }

    public IDownloadItem Download(string url, string filePath)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(filePath);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active.Any(other => string.Equals(other.FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("This download path is already in use.");
            var item = new Item(this, url, filePath);
            _active.Add(item);
            item.Start();
            return item;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Item[] items;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            items = [.. _active];
        }
        foreach (var item in items) item.Cancel();
        await Task.WhenAll(items.Select(item => item.WaitAsync())).ConfigureAwait(false);
        _transport.Dispose();
        _ownedRoutes?.Dispose();
        _slots.Dispose();
    }

    private sealed class Item(DownloadService service, string url, string path) : IDownloadItem, ITransferControl, IProgress<TransferProgress>
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _stop = new();
        private TaskCompletionSource? _paused;
        private TaskCompletionSource? _pauseRequested;
        private bool _holdsSlot;
        private Task _task = Task.CompletedTask;
        private Exception? _error;
        private TransferProgress _progress;
        private DownloadStatus _status = DownloadStatus.Preparing;

        public string Url => url;
        public string FilePath => path;
        public long DownloadedBytes { get { lock (_gate) return _progress.Received; } }
        public long TotalBytes { get { lock (_gate) return _progress.Total ?? 0; } }
        public double BytesPerSecondSpeed { get { lock (_gate) return _progress.BytesPerSecond; } }
        public Exception Exception => _error ?? throw new InvalidOperationException("No download failure.");
        public DownloadStatus Status { get { lock (_gate) return _status; } }
        public bool IsPaused { get { lock (_gate) return _status is DownloadStatus.Paused or DownloadStatus.PreparingAndPaused; } }
        public event Action<bool>? PauseChanged;

        public void Report(TransferProgress value)
        {
            lock (_gate)
            {
                if (_status.IsCompleted()) return;
                if (_progress.Total is > 0 && value.Total is not > 0)
                    value = value with { Total = _progress.Total };
                _progress = value;
            }
        }

        public void Start() => _task = Task.Run(RunAsync);
        public Task WaitAsync() => _task;
        public void Wait() => _task.GetAwaiter().GetResult();
        public void Dispose() => Cancel();

        public void Cancel()
        {
            lock (_gate)
            {
                if (_status.IsCompleted()) return;
                _status = DownloadStatus.Cancelled;
            }
            try { _stop.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void Pause() => SetPause(true);
        public void Resume() => SetPause(false);

        private void SetPause(bool pause)
        {
            lock (_gate)
            {
                if (_status.IsCompleted() || pause == (_paused != null)) return;
                bool preparing = _status is DownloadStatus.Preparing or DownloadStatus.PreparingAndPaused;
                if (pause)
                {
                    _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _status = preparing ? DownloadStatus.PreparingAndPaused : DownloadStatus.Paused;
                    _pauseRequested?.TrySetResult();
                }
                else
                {
                    _paused?.TrySetResult();
                    _paused = null;
                    if (preparing) _status = DownloadStatus.Preparing;
                    // A paused transfer stays paused until it owns a slot again.
                }
            }
        }

        // Only RunAsync and its single pause observer may change slot ownership.
        private void ReleaseSlot()
        {
            if (!_holdsSlot) return;
            _holdsSlot = false;
            service._slots.Release();
        }

        private async Task WaitUntilResumedAsync(bool startTransfer, CancellationToken ct)
        {
            while (true)
            {
                Task? wait;
                lock (_gate)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_status == DownloadStatus.Cancelled) throw new OperationCanceledException();
                    wait = _paused?.Task;
                    if (wait == null && _holdsSlot)
                    {
                        if (startTransfer)
                        {
                            _pauseRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
                            _status = DownloadStatus.Running;
                        }
                        return;
                    }
                }
                if (wait != null)
                {
                    ReleaseSlot();
                    await wait.WaitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await service._slots.WaitAsync(ct).ConfigureAwait(false);
                    _holdsSlot = true;
                    // Recheck cancellation and a concurrent pause after acquiring the slot.
                }
            }
        }

        private async Task ObservePausesAsync(CancellationToken ct)
        {
            try
            {
                while (true)
                {
                    await _pauseRequested!.Task.WaitAsync(ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    // Serialize both notifications outside _gate, even on rapid pause/resume.
                    PauseChanged?.Invoke(true);
                    ReleaseSlot();
                    await WaitUntilResumedAsync(true, ct).ConfigureAwait(false);
                    PauseChanged?.Invoke(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch
            {
                _stop.Cancel();
                throw;
            }
        }

        private async Task RunAsync()
        {
            try
            {
                var ct = _stop.Token;
                await WaitUntilResumedAsync(false, ct).ConfigureAwait(false);
                using var lease = service._routes.Acquire();
                var uri = new Uri(url);
                var length = await service.ProbeLengthAsync(lease, uri, ct).ConfigureAwait(false);
                Report(new(0, length, 0));
                await WaitUntilResumedAsync(true, ct).ConfigureAwait(false);
                using var observer = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var pauses = ObservePausesAsync(observer.Token);
                try
                {
                    await service._transport.TransferAsync(lease, uri, path, length, this, this, ct).ConfigureAwait(false);
                }
                finally
                {
                    observer.Cancel();
                    await pauses.ConfigureAwait(false);
                }
                lock (_gate)
                {
                    if (_status.IsCompleted()) return;
                    // The library only sees a staging path, never an installed VPK.
                    File.Move(ResumeRecord.Stage(path), path);
                    _status = DownloadStatus.Succeeded;
                }
                ResumeRecord.Complete(path);
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (!_status.IsCompleted())
                    {
                        _error = ex is IOException or UnauthorizedAccessException ? ex : NetworkFailure.Classify(ex);
                        _status = DownloadStatus.Failed;
                    }
                }
            }
            finally
            {
                if (Status == DownloadStatus.Cancelled) ResumeRecord.DeleteTempFiles(path);
                ReleaseSlot();
                _stop.Dispose();
                lock (service._gate) service._active.Remove(this);
            }
        }
    }
}

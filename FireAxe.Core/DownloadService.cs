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
        _slots = new SemaphoreSlim(Math.Clamp(settings.MaxConcurrentDownloads, 1, 16));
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
        return await _transport.ProbeLengthAsync(lease, new Uri(url), ct).ConfigureAwait(false) ?? 0;
    }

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
        public bool IsPaused { get { lock (_gate) return _paused != null; } }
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
                _paused?.TrySetResult();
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
                }
                else
                {
                    _paused?.TrySetResult();
                    _paused = null;
                    _status = preparing ? DownloadStatus.Preparing : DownloadStatus.Running;
                }
                PauseChanged?.Invoke(pause);
            }
        }

        private async Task WaitUntilResumedAsync(bool startTransfer, CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (_gate)
                {
                    if (_status == DownloadStatus.Cancelled) throw new OperationCanceledException();
                    if (_paused == null)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (startTransfer) _status = DownloadStatus.Running;
                        return;
                    }
                    wait = _paused.Task;
                }
                await wait.WaitAsync(ct).ConfigureAwait(false);
            }
        }

        private async Task RunAsync()
        {
            bool borrowed = false;
            try
            {
                var ct = _stop.Token;
                await service._slots.WaitAsync(ct).ConfigureAwait(false);
                borrowed = true;
                await WaitUntilResumedAsync(false, ct).ConfigureAwait(false);
                using var lease = service._routes.Acquire();
                var uri = new Uri(url);
                var length = await service._transport.ProbeLengthAsync(lease, uri, ct).ConfigureAwait(false);
                Report(new(0, length, 0));
                await WaitUntilResumedAsync(true, ct).ConfigureAwait(false);
                await service._transport.TransferAsync(lease, uri, path, length, this, this, ct).ConfigureAwait(false);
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
                if (borrowed) service._slots.Release();
                _stop.Dispose();
                lock (service._gate) service._active.Remove(this);
            }
        }
    }
}

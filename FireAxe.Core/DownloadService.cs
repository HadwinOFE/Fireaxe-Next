using Downloader;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;
using System;
using System.Net;

namespace FireAxe;

public sealed class DownloadService : IDownloadService
{
    private const int SaveDownloadProgressIntervalMs = 3000;

    private static readonly JsonSerializerSettings s_downloadInfoJsonSettings = new()
    {
        Formatting = Formatting.Indented
    };

    private sealed class DownloadItem : IDownloadItem
    {
        private bool _disposed = false;

        private readonly DownloadService _service;
        private Downloader.DownloadConfiguration _config;
        private readonly string _url;
        private readonly string _filePath;

        private long _downloadedBytes = 0;

        private double _speed = 0;

        private long _lastSaveTimeMs = Environment.TickCount64;

        private long _totalBytes = 0;

        private Exception? _exception = null;

        // NOTE: The field _status is always Running when the downloader is in state Running or Paused.
        private DownloadStatus _status = DownloadStatus.Preparing;

        private Downloader.DownloadService? _download = null;

        private bool _downloadCountBorrowed = false;

        private readonly object _downloadLock = new();
        private readonly CancellationTokenSource _cancelCts = new();
        private readonly Task _startupTask;

        private int _isSavingProgress = 0;

        private bool _completed = false;

        private readonly TaskCompletionSource _waitTaskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal DownloadItem(string url, string filePath, DownloadService service, Downloader.DownloadConfiguration downloaderConfig)
        {
            _service = service;
            _config = downloaderConfig;
            _url = url;
            _filePath = filePath;

            _startupTask = Task.Run(async () =>
            {
                bool downloadCreated = false;
                DownloadPackage? downloadPackage = null;

                try
                {
                    lock (_downloadLock)
                    {
                        if (_disposed || (_status != DownloadStatus.Preparing && _status != DownloadStatus.PreparingAndPaused))
                        {
                            return;
                        }
                    }

                    // Acquire the download slot first so queued items do not burst HEAD probes.
                    await _service._availableDownloads.WaitAsync(_cancelCts.Token).ConfigureAwait(false);
                    bool keepSlot = false;
                    lock (_downloadLock)
                    {
                        if (!_disposed && (_status == DownloadStatus.Preparing || _status == DownloadStatus.PreparingAndPaused))
                        {
                            _downloadCountBorrowed = true;
                            keepSlot = true;
                        }
                    }
                    if (!keepSlot)
                    {
                        try
                        {
                            _service._availableDownloads.Release();
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                        return;
                    }

                    string downloadInfoFilePath = filePath + IDownloadService.DownloadInfoFileExtension;
                    string downloadingFilePath = filePath + IDownloadService.DownloadingFileExtension;
                    if (File.Exists(downloadInfoFilePath))
                    {
                        try
                        {
                            var downloadPackageJObj = JObject.Parse(File.ReadAllText(downloadInfoFilePath));
                            downloadPackageJObj[nameof(DownloadPackage.FileName)] = downloadingFilePath;
                            if (downloadPackageJObj.TryGetValue(nameof(DownloadPackage.Storage), out var storageToken))
                            {
                                storageToken[nameof(ConcurrentStream.Path)] = downloadingFilePath;
                            }
                            downloadPackage = downloadPackageJObj.ToObject<DownloadPackage>();
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, $"Exception occurred during reading the {IDownloadService.DownloadInfoFileExtension} file: {{FilePath}}", downloadInfoFilePath);
                        }
                        if (downloadPackage != null)
                        {
                            if (downloadPackage.Urls.Length != 1 || downloadPackage.Urls[0] != url)
                            {
                                downloadPackage.Dispose();
                                downloadPackage = null;
                            }
                        }
                    }

                    var fileSize = await _service.GetContentLengthAsync(url, _cancelCts.Token).ConfigureAwait(false);
                    if (fileSize > 0)
                    {
                        _config.ChunkCount = CalculateThreadCount(fileSize);
                    }

                    lock (_downloadLock)
                    {
                        if (!_disposed && (_status == DownloadStatus.Preparing || _status == DownloadStatus.PreparingAndPaused))
                        {
                            _download = new(_config);
                            _download.DownloadStarted += OnDownloadStarted;
                            _download.DownloadProgressChanged += OnDownloadProgressChanged;
                            _download.DownloadFileCompleted += OnDownloadFileCompleted;
                            if (downloadPackage == null)
                            {
                                _download.DownloadFileTaskAsync(url, downloadingFilePath);
                            }
                            else
                            {
                                _download.DownloadFileTaskAsync(downloadPackage);
                            }
                            downloadCreated = true;
                        }
                        else
                        {
                            downloadPackage?.Dispose();
                            downloadPackage = null;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    downloadPackage?.Dispose();
                    lock (_downloadLock)
                    {
                        if (!_status.IsCompleted())
                        {
                            _status = DownloadStatus.Cancelled;
                        }
                    }
                }
                catch (Exception ex)
                {
                    downloadPackage?.Dispose();
                    lock (_downloadLock)
                    {
                        if (!_disposed && !_status.IsCompleted())
                        {
                            _exception = ex;
                            _status = DownloadStatus.Failed;
                        }
                    }
                }
                finally
                {
                    if (!downloadCreated)
                    {
                        OnCompleted();
                    }
                }
            });
        }

        public string Url => _url;

        public string FilePath => _filePath;

        public long DownloadedBytes
        {
            get => Volatile.Read(ref _downloadedBytes);
            private set => Volatile.Write(ref _downloadedBytes, value);
        }

        public long TotalBytes
        {
            get => Volatile.Read(ref _totalBytes);
            private set => Volatile.Write(ref _totalBytes, value);
        }

        public double BytesPerSecondSpeed
        {
            get => Volatile.Read(ref _speed);
            private set => Volatile.Write(ref _speed, value);
        }

        public Exception Exception
        {
            get
            {
                lock (_downloadLock)
                {
                    if (_exception == null)
                    {
                        throw new InvalidOperationException("exception not set");
                    }
                    return _exception;
                }
            }
        }

        public DownloadStatus Status
        {
            get
            {
                Downloader.DownloadService download;
                lock (_downloadLock)
                {
                    if (_download is null)
                    {
                        return _status;
                    }
                    download = _download;
                }

                switch (download.Status)
                {
                    case Downloader.DownloadStatus.Running:
                        return DownloadStatus.Running;
                    case Downloader.DownloadStatus.Paused:
                        return DownloadStatus.Paused;
                }

                lock (_downloadLock)
                {
                    return _status;
                }
            }
        }

        public void Pause()
        {
            Downloader.DownloadService? download;
            lock (_downloadLock)
            {
                if (_status == DownloadStatus.Preparing)
                {
                    _status = DownloadStatus.PreparingAndPaused;
                }
                download = _download;
            }
            download?.Pause();
        }

        public void Resume()
        {
            Downloader.DownloadService? download;
            lock (_downloadLock)
            {
                if (_status == DownloadStatus.PreparingAndPaused)
                {
                    _status = DownloadStatus.Preparing;
                }
                download = _download;
            }
            download?.Resume();
        }

        public void Cancel()
        {
            Downloader.DownloadService? download = null;
            lock (_downloadLock)
            {
                if (!_status.IsCompleted())
                {
                    _status = DownloadStatus.Cancelled;
                }

                try
                {
                    _cancelCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                download = _download;
            }
            download?.CancelAsync();
        }

        public void Wait()
        {
            lock (_downloadLock)
            {
                while (!_completed && !_status.IsCompleted())
                {
                    Monitor.Wait(_downloadLock);
                }
            }
        }

        public Task WaitAsync()
        {
            return _waitTaskCompletionSource.Task;
        }

        internal async Task WaitStartupAndCompletionAsync()
        {
            try
            {
                await _startupTask.ConfigureAwait(false);
            }
            catch
            {
            }
            try
            {
                await _waitTaskCompletionSource.Task.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            Downloader.DownloadService? download = null;
            lock (_downloadLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;

                if (!_status.IsCompleted())
                {
                    _status = DownloadStatus.Cancelled;
                }

                try
                {
                    _cancelCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                download = _download;
                _download = null;
            }
            download?.CancelAsync();
            OnCompleted();
            if (download is not null)
            {
                DisposeDownload(download);
            }
        }

        private void OnDownloadFileCompleted(object? sender, System.ComponentModel.AsyncCompletedEventArgs e)
        {
            lock (_downloadLock)
            {
                if (_disposed || _completed || _status == DownloadStatus.Cancelled)
                {
                    goto CompleteAndReturn;
                }
            }

            if (e.Cancelled)
            {
                lock (_downloadLock)
                {
                    if (!_status.IsCompleted())
                    {
                        _status = DownloadStatus.Cancelled;
                    }
                }
            }
            else if (e.Error != null)
            {
                lock (_downloadLock)
                {
                    if (!_disposed && !_status.IsCompleted())
                    {
                        _exception = e.Error;
                        _status = DownloadStatus.Failed;
                    }
                }
            }
            else
            {
                string downloadingPath = _filePath + IDownloadService.DownloadingFileExtension;
                string downloadInfoPath = _filePath + IDownloadService.DownloadInfoFileExtension;
                try
                {
                    File.Move(downloadingPath, _filePath, overwrite: true);
                    try
                    {
                        if (File.Exists(downloadInfoPath))
                        {
                            File.Delete(downloadInfoPath);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Exception occurred during deleting the file: {FilePath}", downloadInfoPath);
                    }
                    lock (_downloadLock)
                    {
                        if (!_disposed && !_completed && !_status.IsCompleted())
                        {
                            _status = DownloadStatus.Succeeded;
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (_downloadLock)
                    {
                        if (!_disposed && !_status.IsCompleted())
                        {
                            _exception = ex;
                            _status = DownloadStatus.Failed;
                        }
                    }
                }
            }

        CompleteAndReturn:
            OnCompleted();
        }

        private void OnDownloadProgressChanged(object? sender, Downloader.DownloadProgressChangedEventArgs e)
        {
            DownloadedBytes = e.ReceivedBytesSize;
            BytesPerSecondSpeed = e.BytesPerSecondSpeed;

            Downloader.DownloadService? download;
            long lastSaveTimeMs;
            lock (_downloadLock)
            {
                if (_disposed || _completed || _status.IsCompleted())
                {
                    return;
                }
                download = _download;
                if (download is null)
                {
                    return;
                }
                lastSaveTimeMs = _lastSaveTimeMs;
            }

            long currentTime = Environment.TickCount64;
            if (currentTime - lastSaveTimeMs <= SaveDownloadProgressIntervalMs)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _isSavingProgress, 1, 0) != 0)
            {
                return;
            }

            lock (_downloadLock)
            {
                _lastSaveTimeMs = currentTime;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    lock (_downloadLock)
                    {
                        if (_disposed || _completed || _status.IsCompleted())
                        {
                            return;
                        }
                    }
                    string savePath = _filePath + IDownloadService.DownloadInfoFileExtension;
                    string json = JsonConvert.SerializeObject(download.Package, s_downloadInfoJsonSettings);
                    FileSystemUtils.AtomicWriteAllText(savePath, json);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"Exception occurred during writing {IDownloadService.DownloadInfoFileExtension} file: {{FilePath}}", _filePath + IDownloadService.DownloadInfoFileExtension);
                }
                finally
                {
                    Volatile.Write(ref _isSavingProgress, 0);
                }
            });
        }

        private void OnDownloadStarted(object? sender, DownloadStartedEventArgs e)
        {
            TotalBytes = e.TotalBytesToReceive;

            Downloader.DownloadService? downloadToPause = null;
            Downloader.DownloadService? downloadToCancel = null;
            lock (_downloadLock)
            {
                if (_disposed || _completed || _status.IsCompleted())
                {
                    downloadToCancel = _download;
                }
                else
                {
                    if (_status is DownloadStatus.PreparingAndPaused)
                    {
                        downloadToPause = _download;
                    }
                    _status = DownloadStatus.Running;
                }
            }
            downloadToCancel?.CancelAsync();
            downloadToPause?.Pause();
        }

        private void OnCompleted()
        {
            lock (_downloadLock)
            {
                if (_completed)
                {
                    return;
                }
                _completed = true;

                if (_downloadCountBorrowed)
                {
                    try
                    {
                        _service._availableDownloads.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                    _downloadCountBorrowed = false;
                }

                Monitor.PulseAll(_downloadLock);
            }

            lock (_service._downloadItemsLock)
            {
                _service._activeDownloadItems.Remove(this);
            }

            _waitTaskCompletionSource.TrySetResult();

            try
            {
                _cancelCts.Dispose();
            }
            catch
            {
            }
        }

        private int CalculateThreadCount(long fileSize)
        {
            if (fileSize <= 0)
            {
                return _config.ChunkCount;
            }

            var blockSize = _service._settings.BlockSizeBytes;
            if (blockSize <= 0)
            {
                blockSize = 5 * 1024 * 1024;
            }

            var blocks = (int)Math.Ceiling((double)fileSize / blockSize);
            return Math.Clamp(blocks, 1, Math.Max(1, _service._settings.MaxThreads));
        }

        private static void DisposeDownload(Downloader.DownloadService download)
        {
            try
            {
                download.Dispose();
            }
            catch (Exception ex)
            {
                LogException(ex);
            }
            try
            {
                download.Package.Dispose();
            }
            catch (Exception ex)
            {
                LogException(ex);
            }

            void LogException(Exception ex)
            {
                Log.Error(ex, "Exception occurred during DownloadItem.DisposeDownload.");
            }
        }
    }

    private volatile bool _disposed = false;

    private readonly object _settingsLock = new();
    private DownloadServiceSettings _settings = null!;

    private readonly object _downloadItemsLock = new();
    private readonly HashSet<DownloadItem> _activeDownloadItems = new();

    private readonly SemaphoreSlim _availableDownloads;
    private readonly Func<DownloadServiceSettings, HttpMessageHandler>? _headHandlerFactory;
    private HttpClient? _headHttpClient;
    private DownloadServiceSettings? _headClientSettings;

    public DownloadService(DownloadServiceSettings settings)
        : this(settings, null)
    {
    }

    internal DownloadService(DownloadServiceSettings settings, Func<DownloadServiceSettings, HttpMessageHandler>? headHandlerFactory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _availableDownloads = new SemaphoreSlim(Math.Clamp(settings.MaxConcurrentDownloads, 1, 16));
        _headHandlerFactory = headHandlerFactory;
    }

    private HttpClient? GetOrCreateHeadHttpClient()
    {
        lock (_settingsLock)
        {
            if (_disposed)
            {
                return null;
            }
            if (_headHttpClient is not null && ReferenceEquals(_headClientSettings, _settings))
            {
                return _headHttpClient;
            }

            var handler = _headHandlerFactory is not null
                ? _headHandlerFactory(_settings)
                : CreateHeadHttpHandler(_settings);
            var client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(10),
            };
            _headHttpClient = client;
            _headClientSettings = _settings;
            return client;
        }
    }

    internal async Task<long> GetContentLengthAsync(string url, CancellationToken cancellationToken = default)
    {
        var client = GetOrCreateHeadHttpClient();
        if (client is null)
        {
            return 0;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            return response.Content.Headers.ContentLength ?? 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return 0;
        }
    }

    private static SocketsHttpHandler CreateHeadHttpHandler(DownloadServiceSettings settings)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        if (settings.Proxy is { } proxy)
        {
            handler.UseProxy = true;
            handler.Proxy = proxy;
        }
        return handler;
    }

    public DownloadServiceSettings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            lock (_settingsLock)
            {
                _settings = value;
            }
        }
    }

    public IEnumerable<IDownloadItem> ActiveDownloadItems
    {
        get
        {
            lock (_downloadItemsLock)
            {
                return [.. _activeDownloadItems];
            }
        }
    }

    public IDownloadItem Download(string url, string filePath)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(filePath);

        ThrowIfDisposed();

        var downloaderConfig = CreateDownloaderConfig();
        lock (_downloadItemsLock)
        {
            var downloadItem = new DownloadItem(url, filePath, this, downloaderConfig);
            _activeDownloadItems.Add(downloadItem);
            return downloadItem;
        }
    }

    private Downloader.DownloadConfiguration CreateDownloaderConfig()
    {
        DownloadServiceSettings settings;
        lock (_settingsLock)
        {
            settings = _settings;
        }

        var config = new Downloader.DownloadConfiguration
        {
            ChunkCount = Math.Max(1, settings.MaxThreads),
            ParallelDownload = true
        };
        if (settings.Proxy is { } proxy)
        {
            config.RequestConfiguration.Proxy = proxy;
        }
        return config;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;

            DownloadItem[] downloadItems;
            lock (_downloadItemsLock)
            {
                downloadItems = [.. _activeDownloadItems];
            }
            var downloadItemDisposeTasks = new Task[downloadItems.Length];
            for (int i = 0, len = downloadItems.Length; i < len; i++)
            {
                var downloadItem = downloadItems[i];
                downloadItemDisposeTasks[i] = Task.Run(async () =>
                {
                    downloadItem.Dispose();
                    await downloadItem.WaitStartupAndCompletionAsync().ConfigureAwait(false);
                });
            }
            await Task.WhenAll(downloadItemDisposeTasks).ConfigureAwait(false);

            lock (_settingsLock)
            {
                _headHttpClient?.Dispose();
                _headHttpClient = null;
                _headClientSettings = null;
            }
            _availableDownloads.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(GetType().Name);
        }
    }
}

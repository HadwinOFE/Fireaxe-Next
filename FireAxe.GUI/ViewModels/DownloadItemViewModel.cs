using Avalonia.Threading;
using ReactiveUI;
using Serilog;
using System;
using System.IO;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.ViewModels;

public class DownloadItemViewModel : ViewModelBase, IActivatableViewModel
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(250);

    private const string UnknownEtaString = "??h:??m:??s";

    private readonly IDownloadItem _download;

    private readonly string _fileName;

    private long _totalBytes = 0;
    private string _totalBytesReadable = "?";
    private long _downloadedBytes = 0;
    private string _downloadedBytesReadable = "0B";
    private double _downloadSpeed = 0;
    private string _downloadSpeedReadable = "0B/s";
    private double _eta = double.NaN;
    private string _etaReadable = UnknownEtaString;

    private bool _preparing = true;
    private bool _preparingAndPaused = false;
    private bool _running = false;
    private bool _paused = false;
    private bool _completed = false;

    public DownloadItemViewModel(IDownloadItem downloadItem)
    {
        ArgumentNullException.ThrowIfNull(downloadItem);
        _download = downloadItem;

        try
        {
            _fileName = Path.GetFileName(_download.FilePath);
        }
        catch (Exception ex)
        {
            _fileName = "UNKNOWN";
            Log.Error(ex, "Exception occurred during getting the file name of the path: {FilePath}", _download.FilePath);
        }

        this.WhenAnyValue(x => x.IsRunning, x => x.TotalBytes)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(IsIndeterminate)));
        this.WhenAnyValue(x => x.IsRunning,  x => x.IsPaused)
            .Subscribe((_) => this.RaisePropertyChanged(nameof(IsProgressAvailable)));
        this.WhenAnyValue(x => x.IsPreparing, x => x.IsPreparingAndPaused,  x => x.IsRunning)
            .Subscribe((_) => this.RaisePropertyChanged(nameof(IsPauseable)));
        this.WhenAnyValue(x => x.IsPreparingAndPaused,  x => x.IsPaused)
            .Subscribe((_) => this.RaisePropertyChanged(nameof(IsResumeable)));

        CancelCommand = ReactiveCommand.Create(() => { _download.Cancel(); Refresh(); });
        ResumeCommand = ReactiveCommand.Create(() => { _download.Resume(); Refresh(); });
        PauseCommand = ReactiveCommand.Create(() => { _download.Pause(); Refresh(); });

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            DispatcherTimer.Run(() =>
            {
                Refresh();
                return true;
            }, RefreshInterval).DisposeWith(disposables);
        });

        Refresh();
    }

    public ViewModelActivator Activator { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ResumeCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> PauseCommand { get; }

    public IDownloadItem DownloadItem => _download;

    public string FileName => _fileName;

    public long TotalBytes
    {
        get => _totalBytes;
        private set
        {
            _totalBytes = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(HasTotalBytes));
            this.RaisePropertyChanged(nameof(ProgressMaximum));
            TotalBytesReadable = Utils.GetReadableBytes(_totalBytes);
            this.RaisePropertyChanged(nameof(BytesProgress));
        }
    }

    public string BytesProgress => $"{DownloadedBytesReadable}/{TotalBytesReadable}";

    public string TotalBytesReadable
    {
        get => _totalBytesReadable;
        private set => this.RaiseAndSetIfChanged(ref _totalBytesReadable, value);
    }

    public long DownloadedBytes
    {
        get => _downloadedBytes;
        private set
        {
            if (value == _downloadedBytes)
            {
                return;
            }
            _downloadedBytes = value;
            this.RaisePropertyChanged();
            DownloadedBytesReadable = Utils.GetReadableBytes(_downloadedBytes);
            this.RaisePropertyChanged(nameof(BytesProgress));
        }
    }

    public string DownloadedBytesReadable
    {
        get => _downloadedBytesReadable;
        private set => this.RaiseAndSetIfChanged(ref _downloadedBytesReadable, value);
    }

    public double DownloadSpeed
    {
        get => _downloadSpeed;
        private set
        {
            if (value == _downloadSpeed)
            {
                return;
            }
            _downloadSpeed = value;
            this.RaisePropertyChanged();
            DownloadSpeedReadable = Utils.GetReadableBytes(_downloadSpeed) + "/s";
        }
    }

    public string DownloadSpeedReadable
    {
        get => _downloadSpeedReadable;
        private set => this.RaiseAndSetIfChanged(ref _downloadSpeedReadable, value);
    }

    public double Eta
    {
        get => _eta;
        private set
        {
            _eta = value;
            this.RaisePropertyChanged();
            if (!double.IsFinite(value) || value <= 0 || value >= TimeSpan.MaxValue.TotalSeconds)
            {
                EtaReadable = UnknownEtaString;
                return;
            }

            var remaining = TimeSpan.FromSeconds(Math.Ceiling(value));
            EtaReadable = $"{Math.Min(99, (int)remaining.TotalHours):D2}h:{remaining.Minutes:D2}m:{remaining.Seconds:D2}s";
        }
    }

    public string EtaReadable
    {
        get => _etaReadable;
        private set => this.RaiseAndSetIfChanged(ref _etaReadable, value);
    }

    public bool IsPreparing
    {
        get => _preparing;
        private set => this.RaiseAndSetIfChanged(ref _preparing, value);
    }

    public bool IsPreparingAndPaused
    {
        get => _preparingAndPaused;
        private set => this.RaiseAndSetIfChanged(ref _preparingAndPaused, value);
    }

    public bool IsRunning
    {
        get => _running;
        private set => this.RaiseAndSetIfChanged(ref _running, value);
    }

    public bool IsPaused
    {
        get => _paused;
        private set => this.RaiseAndSetIfChanged(ref _paused, value);
    }

    public bool IsCompleted
    {
        get => _completed;
        private set
        {
            _completed = value;
            this.RaisePropertyChanged();
        }
    }

    public bool IsProgressAvailable => IsRunning || IsPaused;

    public bool IsPauseable => (IsPreparing && !IsPreparingAndPaused) || IsRunning;

    public bool IsResumeable => IsPreparingAndPaused || IsPaused; 

    public bool IsIndeterminate => IsRunning && TotalBytes <= 0;

    public bool HasTotalBytes => TotalBytes > 0;

    public long ProgressMaximum => Math.Max(1, TotalBytes);

    public void Refresh()
    {
        if (IsCompleted) return;

        var status = _download.Status;
        IsPreparingAndPaused = status == DownloadStatus.PreparingAndPaused;
        IsPreparing = status == DownloadStatus.Preparing || IsPreparingAndPaused;
        if (IsPreparing) return;

        long total = _download.TotalBytes;
        if (total > 0 && total != _totalBytes) TotalBytes = total;
        DownloadedBytes = _download.DownloadedBytes;
        DownloadSpeed = _download.BytesPerSecondSpeed;
        Eta = DownloadService.EstimateRemainingSeconds(TotalBytes, DownloadedBytes, DownloadSpeed);
        IsRunning = status == DownloadStatus.Running;
        IsPaused = status == DownloadStatus.Paused;
        if (!IsRunning && !IsPaused) IsCompleted = true;
    }
}
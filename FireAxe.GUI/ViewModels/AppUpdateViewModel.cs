using FireAxe.Resources;
using ReactiveUI;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public sealed class AppUpdateViewModel : ViewModelBase, IDisposable
{
    private readonly Func<bool, IProgress<AppSelfUpdateProgress>, CancellationToken, Task<AppSelfUpdatePrepareResult>> _prepare;
    private readonly Func<Action, Task> _apply;
    private readonly long? _packageSize;
    private readonly bool _needsMetadataConfirmation;
    private CancellationTokenSource? _download;
    private AppSelfUpdatePrepareResult? _prepared;
    private bool _disposed;

    public AppUpdateViewModel(AppUpdateCheckResult update, IProxyGenerationProvider routes,
        GitHubMirrorMode mode, string? prefix, Func<Action, Task> apply)
        : this(update, GetBlockReason(), AppUpdateChannel.ResolveMirrorPrefix(mode, prefix),
            (confirmed, progress, token) => AppSelfUpdater.PrepareUpdateAsync(routes, update, mode, prefix,
                allowMirrorIntegrityFallback: confirmed, progress, token), apply)
    {
    }

    private static AppSelfUpdateBlockReason GetBlockReason()
    {
        if (!AppSelfUpdater.CanSelfUpdate(Environment.ProcessPath, out var reason)) return reason;
#if DEBUG
        return AppSelfUpdateBlockReason.UnsupportedHostProcess;
#else
        return AppSelfUpdateBlockReason.None;
#endif
    }

    internal AppUpdateViewModel(AppUpdateCheckResult update, AppSelfUpdateBlockReason blockReason, string? mirror,
        Func<bool, IProgress<AppSelfUpdateProgress>, CancellationToken, Task<AppSelfUpdatePrepareResult>> prepare,
        Func<Action, Task> apply)
    {
        _prepare = prepare;
        _apply = apply;
        // Release sizes are untrusted hints. The actual download reports its own bounded length.
        _packageSize = update.PackageSizeBytes is > 0 and <= int.MaxValue ? update.PackageSizeBytes : null;
        _needsMetadataConfirmation = !update.IsMetadataFromOfficialSource;
        VersionChange = $"{AppGlobal.CurrentAppVersion} → {update.LatestTagName}";
        ReleaseNoteEntries = AppUpdateChecker.ExtractLocalizedReleaseNoteEntries(update.ReleaseBody, AppGlobal.PreferChinese);
        Tag = update.LatestTagName ?? "";
        ReleaseUrl = update.ReleaseHtmlUrl ?? AppGlobal.GithubReleasesUrl;
        if (ReleaseNoteEntries.Count == 0)
        {
            var message = update.IsNotesUnavailableDueToRateLimit ? Texts.UpdateNotesUnavailableRateLimited : Texts.UpdateNotesEmpty;
            ReleaseNoteEntries = [new(null, message, false)];
        }
        ReleaseNotes = AppUpdateChecker.FormatReleaseNotes(ReleaseNoteEntries) ?? Texts.UpdateNotesEmpty;
        Error = string.IsNullOrWhiteSpace(update.PackageDownloadUrl) ? Texts.UpdatePackageMissing : blockReason switch
        {
            AppSelfUpdateBlockReason.UnsupportedHostProcess => Texts.UpdateHostUnsupported,
            AppSelfUpdateBlockReason.MissingExecutable => Texts.UpdateExecutableMissing,
            AppSelfUpdateBlockReason.UnwritableDirectory => Texts.UpdateDirectoryReadOnly,
            _ => null
        };
        CanDownload = Error == null;
        MirrorWarning = mirror == null ? Texts.UpdateNoMirror
            : Texts.UpdateMirrorWarning.FormatNoThrow(new Uri(mirror).Authority);
        HasMirror = mirror != null;
        RequiresConfirmation = _needsMetadataConfirmation && CanDownload;
    }

    public string VersionChange { get; }
    public IReadOnlyList<ReleaseNoteEntry> ReleaseNoteEntries { get; }
    public string ReleaseNotes { get; }
    internal string Tag { get; }
    internal string NoticeProgress { get; private set; } = "";
    internal bool Cancelling { get; private set; }
    private TaskCompletionSource? _finished;
    internal Task Finished => _finished?.Task ?? Task.CompletedTask;
    public string ReleaseUrl { get; }
    public string MirrorWarning { get; }
    public bool HasMirror { get; }
    public bool CanDownload { get; }
    public string? Error
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }
    public bool RequiresConfirmation
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShowDownload));
        }
    }
    public bool ShowDownload => !IsDownloading && !IsReady && !RequiresConfirmation;
    public bool CanIgnore => !IsDownloading && !IsReady && !IsInstalling;

    public bool IsDownloading
    {
        get;
        private set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanIgnore));
            this.RaisePropertyChanged(nameof(ShowDownload));
        }
    }
    public bool IsReady
    {
        get;
        private set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanIgnore));
            this.RaisePropertyChanged(nameof(ShowDownload));
        }
    }
    public bool IsInstalling
    {
        get;
        private set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanIgnore));
            this.RaisePropertyChanged(nameof(ShowDownload));
        }
    }
    public double ProgressPercent
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }
    public bool IsIndeterminate
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }
    public string ProgressText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = "";

    private void Report(AppSelfUpdateProgress progress)
    {
        long? total = progress.TotalBytes ?? _packageSize;
        IsIndeterminate = total is not > 0;
        ProgressPercent = total is > 0 ? Math.Min(100, 100d * progress.ReceivedBytes / total.Value) : 0;
        string size = total is > 0 ? Utils.GetReadableBytes(total.Value) : "—";
        NoticeProgress = IsIndeterminate ? Utils.GetReadableBytes(progress.ReceivedBytes)
            : $"{ProgressPercent:0}% · {Utils.GetReadableBytes(progress.BytesPerSecond)}/s";
        ProgressText = $"{Utils.GetReadableBytes(progress.ReceivedBytes)} / {size}   ·   {Utils.GetReadableBytes(progress.BytesPerSecond)}/s";
    }

    public async Task DownloadAsync(bool confirmMirror = false)
    {
        if (_disposed || !CanDownload || IsDownloading || IsReady || confirmMirror != RequiresConfirmation
            || (confirmMirror && !HasMirror)) return;

        using var cancellation = _download = new CancellationTokenSource();
        Cancelling = false;
        _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IsDownloading = true;
        Error = null;
        RequiresConfirmation = false;
        Report(new(0, _packageSize, 0));
        var progress = new Progress<AppSelfUpdateProgress>(p =>
        {
            if (_download == cancellation && !cancellation.IsCancellationRequested) Report(p);
        });
        try
        {
            var result = await _prepare(confirmMirror, progress, cancellation.Token);
            // Cancellation can race the UI continuation after the core handed staging to us.
            if (cancellation.IsCancellationRequested)
            {
                CleanUp(result);
                return;
            }
            switch (result.Status)
            {
                case AppSelfUpdatePrepareStatus.Ready:
                    _prepared = result;
                    IsReady = true;
                    break;
                case AppSelfUpdatePrepareStatus.RequiresMirrorIntegrityConfirmation:
                    RequiresConfirmation = true;
                    break;
                case AppSelfUpdatePrepareStatus.IntegrityCheckFailed:
                    Error = Texts.UpdateIntegrityFailed;
                    break;
                case AppSelfUpdatePrepareStatus.InvalidPackage:
                    Error = Texts.UpdateInvalidPackage;
                    break;
                case AppSelfUpdatePrepareStatus.Cancelled:
                    break;
                default:
                    Error = Texts.UpdateDownloadFailed;
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not prepare the application update.");
            Error = Texts.UpdateDownloadFailed;
        }
        finally
        {
            _download = null;
            if (!IsReady && _needsMetadataConfirmation) RequiresConfirmation = true;
            IsDownloading = false;
            _finished.TrySetResult();
        }
    }

    public void CancelDownload()
    {
        if (_download == null) return;
        Cancelling = true;
        _download.Cancel();
        this.RaisePropertyChanged(nameof(Cancelling));
    }

    public async Task InstallAsync()
    {
        if (_disposed || IsInstalling || _prepared is not { } prepared) return;
        IsInstalling = true;
        Error = null;
        try
        {
            // The host invokes this only after it drains imports and saves all open state.
            await _apply(() =>
            {
                if (_disposed) throw new ObjectDisposedException(nameof(AppUpdateViewModel));
                AppSelfUpdater.LaunchApplyScript(Environment.ProcessId, Environment.ProcessPath!, prepared);
                _prepared = null; // The installer now owns staging, even as the app closes its windows.
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not start the application update.");
            Error = Texts.UpdateInstallFailed;
        }
        finally { IsInstalling = false; }
    }

    private static void CleanUp(AppSelfUpdatePrepareResult? prepared)
    {
        if (prepared?.StagingDirectory is not { } directory) return;
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not remove update staging directory.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelDownload();
        CleanUp(_prepared);
        _prepared = null;
    }
}

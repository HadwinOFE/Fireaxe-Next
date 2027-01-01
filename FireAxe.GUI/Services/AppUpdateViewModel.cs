using FireAxe.AwAUIApp.Platform;
using FireAxe.Resources;

namespace FireAxe.AwAUIApp.Services;

// A session outlives its window. A closed progress view may be reopened from the result notice.
internal sealed class AppUpdateViewModel : IDisposable
{
    internal const string Repository = "https://github.com/HadwinOFE/Fireaxe-Next";
    private const string Api = "https://api.github.com/repos/HadwinOFE/Fireaxe-Next";
    internal static readonly AppVersion Current = AppGlobal.CurrentAppVersion;
    private readonly AppUpdateCheckResult _release;
    private readonly LibrarySession _session;
    private readonly Func<bool, IProgress<AppSelfUpdateProgress>, CancellationToken, Task<AppSelfUpdatePrepareResult>>? _prepare;
    private CancellationTokenSource? _work;
    private AppSelfUpdatePrepareResult? _ready;
    private bool _disposed;

    internal AppUpdateViewModel(LibrarySession session, AppUpdateCheckResult release,
        Func<bool, IProgress<AppSelfUpdateProgress>, CancellationToken, Task<AppSelfUpdatePrepareResult>>? prepare = null)
    {
        _release = release;
        _session = session;
        _prepare = prepare;
        RequiresConfirmation = !release.IsMetadataFromOfficialSource;
        if (string.IsNullOrWhiteSpace(release.PackageDownloadUrl)) Error = Texts.UpdatePackageMissing;
        else if (session.IsSandbox && prepare == null) Error = Texts.UpdateHostUnsupported;
        CanDownload = Error == null;
    }

    internal static async Task<AppUpdateCheckResult> CheckAsync(LibrarySession session, CancellationToken token)
    {
        var settings = session.Settings;
        if (!session.IsSandbox)
        {
            using var lease = settings.Routes.Acquire();
            return await AppUpdateChecker.CheckAsync(lease, Api, Current, settings.IsCheckPrereleaseUpdateEnabled,
                settings.GitHubMirrorMode, settings.CustomGitHubMirrorPrefix, token);
        }
        string path = Path.Join(session.Profile.CacheDirectory, "latest-release.json");
        if (File.Exists(path))
        {
            SandboxProfilePaths.RejectLink(path);
            return AppUpdateChecker.SelectFromLatestReleaseJson(await File.ReadAllTextAsync(path, token), Current)
                with { IsMetadataFromOfficialSource = false };
        }
        return await AppUpdateChecker.CheckAsync(session.OfflineHttpClient, Api, Current, settings.IsCheckPrereleaseUpdateEnabled,
            settings.GitHubMirrorMode, settings.CustomGitHubMirrorPrefix, token);
    }

    internal string Tag => _release.LatestTagName ?? "";
    internal string VersionChange => $"{Current} → {Tag}";
    internal string ReleaseUrl => Uri.TryCreate(_release.ReleaseHtmlUrl, UriKind.Absolute, out var uri)
        && AppUpdateChannel.IsAllowedGitHubHost(uri) ? uri.AbsoluteUri : Repository + "/releases";
    internal IReadOnlyList<ReleaseNoteEntry> Notes(bool english)
    {
        var entries = AppUpdateChecker.ExtractLocalizedReleaseNoteEntries(_release.ReleaseBody, !english);
        return entries.Count == 0 ? [new(null, _release.IsNotesUnavailableDueToRateLimit
            ? Texts.UpdateNotesUnavailableRateLimited : Texts.UpdateNotesEmpty, false)] : entries;
    }

    internal string? Mirror => AppUpdateChannel.ResolveMirrorPrefix(_session.Settings.GitHubMirrorMode,
        _session.Settings.CustomGitHubMirrorPrefix);
    internal bool CanDownload { get; }
    internal bool RequiresConfirmation { get; private set; }
    internal bool IsDownloading => _work != null;
    internal bool IsReady => _ready != null;
    internal bool CanIgnore => !IsDownloading && !IsReady && !Installing;
    internal bool Installing { get; private set; }
    internal string? Error { get; private set; }
    internal string ProgressText { get; private set; } = "";
    internal double Percent { get; private set; }
    internal bool Indeterminate { get; private set; }
    internal event Action? Changed;

    private sealed class Transfer(Action<AppSelfUpdateProgress> report) : IProgress<AppSelfUpdateProgress>
    {
        public void Report(AppSelfUpdateProgress value) => report(value);
    }
    internal async Task DownloadAsync(bool confirm = false)
    {
        if (_disposed || !CanDownload || IsDownloading || IsReady || confirm != RequiresConfirmation ||
            (confirm && Mirror == null)) return;
        using var work = _work = new CancellationTokenSource();
        RequiresConfirmation = false;
        Error = null;
        var settings = _session.Settings;
        var size = _release.PackageSizeBytes is > 0 and <= int.MaxValue ? _release.PackageSizeBytes : null;
        var progress = new Transfer(p =>
        {
            if (work != _work || work.IsCancellationRequested) return;
            var total = p.TotalBytes ?? size;
            Indeterminate = total is not > 0;
            Percent = total > 0 ? Math.Min(100, 100d * p.ReceivedBytes / total.Value) : 0;
            ProgressText = $"{ProductionText.Bytes(p.ReceivedBytes)} / {(total > 0 ? ProductionText.Bytes(total.Value) : "—")} · {ProductionText.Bytes(p.BytesPerSecond)}/s";
            Changed?.Invoke();
        });
        progress.Report(new(0, size, 0));
        try
        {
            var result = _prepare != null ? await _prepare(confirm, progress, work.Token)
                : await AppSelfUpdater.PrepareUpdateAsync(settings.Routes, _release, settings.GitHubMirrorMode,
                    settings.CustomGitHubMirrorPrefix, confirm, progress, work.Token);
            if (_disposed || work.IsCancellationRequested) { Cleanup(result); return; }
            switch (result.Status)
            {
                case AppSelfUpdatePrepareStatus.Ready: _ready = result; break;
                case AppSelfUpdatePrepareStatus.RequiresMirrorIntegrityConfirmation: RequiresConfirmation = true; break;
                case AppSelfUpdatePrepareStatus.IntegrityCheckFailed: Error = Texts.UpdateIntegrityFailed; break;
                case AppSelfUpdatePrepareStatus.InvalidPackage: Error = Texts.UpdateInvalidPackage; break;
                case AppSelfUpdatePrepareStatus.Cancelled: break;
                default: Error = Texts.UpdateDownloadFailed; break;
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception) { Error = Texts.UpdateDownloadFailed; }
        finally
        {
            _work = null;
            if (!IsReady && !_release.IsMetadataFromOfficialSource) RequiresConfirmation = true;
            Changed?.Invoke();
        }
    }

    internal void Cancel() => _work?.Cancel();

    internal async Task InstallAsync(Func<Action, Task> apply)
    {
        if (_disposed || Installing || _ready is not { } prepared) return;
        if (!AppSelfUpdater.CanSelfUpdate(Environment.ProcessPath, out var reason) || _prepare != null || !_session.Online)
        {
            Error = reason switch
            {
                AppSelfUpdateBlockReason.MissingExecutable => Texts.UpdateExecutableMissing,
                AppSelfUpdateBlockReason.UnwritableDirectory => Texts.UpdateDirectoryReadOnly,
                _ => Texts.UpdateHostUnsupported
            };
            Changed?.Invoke();
            return;
        }
        Installing = true;
        Changed?.Invoke();
        try
        {
            await apply(() =>
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                AppSelfUpdater.LaunchApplyScript(Environment.ProcessId, Environment.ProcessPath!, prepared);
                _ready = null;
            });
        }
        catch (Exception) { Error = Texts.UpdateInstallFailed; }
        finally { Installing = false; Changed?.Invoke(); }
    }

    private static void Cleanup(AppSelfUpdatePrepareResult? result)
    {
        if (result?.StagingDirectory is not { } dir || !Path.GetFileName(dir).StartsWith("FireAxeNext-Update-", StringComparison.Ordinal)
            || !Path.GetFullPath(dir).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
            File.Delete(Path.Join(dir, "FireAxeNext.exe"));
            Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Serilog.Log.Warning(ex, "Could not remove update staging directory."); }
    }
    public void Dispose()
    {
        _disposed = true;
        Cancel();
        Changed = null;
        Cleanup(_ready);
        _ready = null;
    }
}

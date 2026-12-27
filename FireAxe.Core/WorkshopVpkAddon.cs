using Newtonsoft.Json;
using Serilog;
using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace FireAxe;

public class WorkshopVpkAddon : VpkAddon
{
    public const string MetaInfoFileName = ".workshop";

    public const string NonVpkArchiveFileName = ".nonvpk-archive.json";

    public static readonly object ForceUseWorkshopTitle = new();

    internal static readonly JsonSerializerSettings s_metaInfoJsonSettings = new()
    {
        Formatting = Formatting.Indented,
    }; 

    private ulong? _publishedFileId = null;

    private bool? _isAutoUpdate = null;

    private ulong? _ignoredUpdateTimeUpdated = null;

    private readonly WeakReference<PublishedFileDetails?> _publishedFileDetailsCache = new(null);
    private readonly record struct DetailsGeneration(ProxyGenerationId? Proxy, long Source);
    private DetailsGeneration _detailsGeneration;

    private DetailsGeneration CurrentDetailsGeneration()
    {
        using var lease = Root.ProxyGenerations?.Acquire();
        return new(lease?.GenerationId, Root.WorkshopSourceGeneration.GenerationId);
    }
    private Task<GetPublishedFileDetailsResult>? _getPublishedFileDetailsTask = null;

    private string? _currentVpkFileName = null;

    private IDownloadItem? _download = null;

    private bool _requestAutoSetName = false;

    private bool _requestApplyTagsFromWorkshop = true;

    protected WorkshopVpkAddon()
    {
        PropertyChanged += OnPropertyChanged;
    }

    public override Type SaveType => typeof(WorkshopVpkAddonSave);

    public override bool IsDirectory => true;

    public override string FileExtension => ".workshop";

    public override string? VpkFilePath
    {
        get
        {
            this.ThrowIfInvalid();

            var currentFile = CurrentVpkFileName;
            if (currentFile is null || !WorkshopVpkMetaInfo.IsValidCurrentFileName(currentFile))
            {
                return null;
            }
            var dirFullPath = FullFilePath;
            var vpkPath = Path.Join(dirFullPath, currentFile);
            if (!FileSystemUtils.IsPathUnderDirectory(vpkPath, dirFullPath))
            {
                return null;
            }
            return vpkPath;
        }
    }

    [DisallowNull]
    public ulong? PublishedFileId
    {
        get => _publishedFileId;
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            this.ThrowIfInvalid();

            if (value == _publishedFileId)
            {
                return;
            }

            ClearCaches();

            // An in-flight request for the previous ID cannot supply details
            // to a dependency repair started for the new ID.
            _getPublishedFileDetailsTask = null;
            _publishedFileId = value;
            SetVerification(null, null, null);
            AvailableUpdateTimeUpdated = null;
            PreviewSource = null;
            NotifyImageChanged();
            NotifyChanged();

            // An ignored version belongs to the previous published file;
            // it must not suppress updates of the new one. (OnLoadSave sets
            // the id first and the ignored version afterwards, so a loaded
            // record survives.)
            if (_ignoredUpdateTimeUpdated is not null)
            {
                _ignoredUpdateTimeUpdated = null;
                NotifyChanged(nameof(IgnoredUpdateTimeUpdated));
            }

            _download?.Cancel();
            AutoCheck();
            Root.RequestSave = true;
        }
    }

    public bool? IsAutoUpdate
    {
        get => _isAutoUpdate;
        set
        {
            this.ThrowIfInvalid();

            if (NotifyAndSetIfChanged(ref _isAutoUpdate, value))
            {
                Root.RequestSave = true;
            }
        }
    }

    // The workshop version (PublishedFileDetails.TimeUpdated) whose update
    // the user ignored in the update summary prompt, persisted in the node
    // save. While the available update is exactly this version the prompt
    // skips the item (the update-available problem stays, so manual
    // download still works); a newer version is offered again. Cleared
    // when the published file changes, when a check confirms the item is
    // up to date, or from the ignored-updates tool.
    public ulong? IgnoredUpdateTimeUpdated
    {
        get => _ignoredUpdateTimeUpdated;
        set
        {
            this.ThrowIfInvalid();

            if (NotifyAndSetIfChanged(ref _ignoredUpdateTimeUpdated, value))
            {
                RefreshUpdateProblem();
                Root.RequestSave = true;
            }
        }
    }

    public ulong? AvailableUpdateTimeUpdated
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            RefreshUpdateProblem();
            NotifyChanged();
        }
    }

    private void RefreshUpdateProblem()
    {
        if (AvailableUpdateTimeUpdated is { } version && IgnoredUpdateTimeUpdated != version)
            SetProblem(new AddonUpdateAvailableProblem(this, version));
        else
            InvalidateProblem<AddonUpdateAvailableProblem>();
    }

    public bool IsAutoUpdateActually
    {
        get
        {
            this.ThrowIfInvalid();

            var raw = IsAutoUpdate;
            if (raw.HasValue)
            {
                return raw.Value;
            }
            else
            {
                return Root.IsAutoUpdateWorkshopItem;
            }
        }
    }

    public string? PreviewSource { get; private set; }

    public PublishedFileDetails? PublishedFileDetailsCache
    {
        get
        {
            if (_publishedFileDetailsCache.TryGetTarget(out var target))
            {
                return target;
            }
            return null;
        }
        private set
        {
            _publishedFileDetailsCache.SetTarget(value);
            if (value is { TimeUpdated: > 0 } && (DependenciesVerifiedVersion is { } verified && value.TimeUpdated != verified
                || DependenciesUnverifiedVersion is { } unverified && value.TimeUpdated != unverified))
            {
                bool keepPending = !DependenciesVerifiedVersion.HasValue
                    && DependenciesVerificationReason == WorkshopDependencyVerificationReason.PendingDetails;
                SetVerification(value.TimeUpdated,
                    keepPending ? WorkshopDependencyVerificationReason.PendingDetails : WorkshopDependencyVerificationReason.VersionChanged,
                    DependenciesVerifiedVersion, persist: true);
            }
            if (value?.PreviewUrl is { } url && url != PreviewSource)
            {
                bool changed = PreviewSource != null || File.Exists(GetImageCacheFilePath());
                PreviewSource = url;
                if (changed) NotifyImageChanged();
            }
            NotifyChanged();
        }
    }

    // Keep display data on an access denial, without retaining a reusable download URL.
    private PublishedFileDetails? DisplayOnlyDetails() => PublishedFileDetailsCache is { } cached ? new()
    {
        Title = cached.Title, Description = cached.Description, PreviewUrl = cached.PreviewUrl, Tags = cached.Tags,
        TimeCreated = cached.TimeCreated, Subscriptions = cached.Subscriptions, Favorited = cached.Favorited,
        LifetimeSubscriptions = cached.LifetimeSubscriptions, LifetimeFavorited = cached.LifetimeFavorited,
        Views = cached.Views
    } : null;

    public Task? DownloadCheckTask { get; private set => NotifyAndSetIfChanged(ref field, value); } = null;

    public bool CanRequestUpdate() => IsValid && PublishedFileId.HasValue
        && DownloadItem is null && DownloadCheckTask is not { IsCompleted: false }
        && SaveRawArchiveTask is not { IsCompleted: false }
        && (AvailableUpdateTimeUpdated.HasValue || Problems.Any(problem => problem is AddonDownloadRequiredProblem or AddonUpdateAvailableProblem));

    public AddonDownloadFailedProblem? GetNonVpkArchiveProblem() => IsValid
        ? Problems.OfType<AddonDownloadFailedProblem>().FirstOrDefault(p => p is WorkshopNonVpkArchiveProblem || p.Exception is WorkshopNonVpkArchiveException)
        : null;

    public bool IsNonVpkArchiveOnly => IsValid && VpkFilePath is null && GetNonVpkArchiveProblem() is not null;

    public string? NonVpkArchiveFormat => (GetNonVpkArchiveProblem()?.Exception as WorkshopNonVpkArchiveException)?.ArchiveFormat;

    public static string GetArchiveExtension(string? archiveFormat) => archiveFormat?.ToUpperInvariant() switch
    {
        "ZIP" => ".zip",
        "7Z" => ".7z",
        "RAR" => ".rar",
        _ => ".vpk"
    };

    public bool CanSaveRawArchive() => IsValid && PublishedFileId.HasValue
        && DownloadItem is null && DownloadCheckTask is not { IsCompleted: false }
        && SaveRawArchiveTask is not { IsCompleted: false }
        && GetNonVpkArchiveProblem() is not null;

    public string? GetRawArchiveSaveFileName()
    {
        if (GetNonVpkArchiveProblem() is not { } problem)
        {
            return null;
        }
        string ext = GetArchiveExtension((problem.Exception as WorkshopNonVpkArchiveException)?.ArchiveFormat);
        string rawName = FileSystemUtils.SanitizeFileName(Path.GetFileName(problem.FilePath));
        if (rawName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
        {
            rawName = rawName[..^4];
        }
        if (string.IsNullOrWhiteSpace(rawName))
        {
            rawName = PublishedFileId is { } id ? id.ToString() : "workshop-item";
        }
        if (!rawName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        {
            rawName += ext;
        }
        return rawName;
    }

    public sealed record RawArchiveSaveResult(DownloadStatus Status, Exception? Exception = null);

    public Task<RawArchiveSaveResult>? SaveRawArchiveTask { get; private set => NotifyAndSetIfChanged(ref field, value); } = null;

    public Task<RawArchiveSaveResult> SaveRawArchiveAsync(string targetPath)
    {
        this.ThrowIfInvalid();
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        if (!CanSaveRawArchive() || GetNonVpkArchiveProblem() is not { } problem)
        {
            return Task.FromResult(new RawArchiveSaveResult(DownloadStatus.Failed,
                new InvalidOperationException("No non-VPK workshop archive is ready to save.")));
        }

        string fullTargetPath;
        try
        {
            fullTargetPath = Path.GetFullPath(targetPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Task.FromResult(new RawArchiveSaveResult(DownloadStatus.Failed, ex));
        }

        string? localSourcePath = null;
        if (!string.IsNullOrWhiteSpace(problem.FilePath))
        {
            try
            {
                string fullDir = Path.GetFullPath(FullFilePath);
                string candidate = Path.GetFullPath(problem.FilePath);
                if (FileSystemUtils.IsPathUnderDirectory(candidate, fullDir) && File.Exists(candidate))
                {
                    localSourcePath = candidate;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                localSourcePath = null;
            }
        }

        Task<RawArchiveSaveResult> task;
        if (localSourcePath is not null)
        {
            task = RunCopyRawArchiveAsync(localSourcePath, fullTargetPath, DestructionCancellationToken);
        }
        else
        {
            if (!Uri.TryCreate(problem.Url, UriKind.Absolute, out var uri) || !ConnectionDiagnostics.IsSteamFile(uri))
            {
                return Task.FromResult(new RawArchiveSaveResult(DownloadStatus.Failed,
                    new NetworkFailure(NetworkError.InvalidContent)));
            }
            var creator = this.GetValidTaskCreator();
            task = RunSaveRawArchiveAsync(problem.Url, fullTargetPath, Root.DownloadService, creator, DestructionCancellationToken);
        }

        SaveRawArchiveTask = task;
        task.ContinueWith(_ =>
        {
            if (SaveRawArchiveTask == task)
            {
                SaveRawArchiveTask = null;
            }
        }, Root.TaskScheduler);
        return task;
    }

    private static async Task<RawArchiveSaveResult> RunCopyRawArchiveAsync(
        string localSourcePath,
        string fullTargetPath,
        CancellationToken cancellationToken)
    {
        string? parentDir = Path.GetDirectoryName(fullTargetPath);
        if (string.IsNullOrEmpty(parentDir))
        {
            return new RawArchiveSaveResult(DownloadStatus.Failed, new IOException("Target directory is invalid."));
        }

        string tempPath = Path.Join(parentDir, $".fireaxe-raw-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(parentDir);
            await using (var source = new FileStream(localSourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            await using (var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            }
            File.Move(tempPath, fullTargetPath, overwrite: true);
            return new RawArchiveSaveResult(DownloadStatus.Succeeded);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new RawArchiveSaveResult(DownloadStatus.Cancelled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new RawArchiveSaveResult(DownloadStatus.Failed, ex);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Failed cleaning up temporary copied workshop file: {TempPath}", tempPath);
            }
        }
    }

    private static async Task<RawArchiveSaveResult> RunSaveRawArchiveAsync(
        string url,
        string fullTargetPath,
        IDownloadService downloadService,
        ValidTaskCreator<WorkshopVpkAddon> addonTaskCreator,
        CancellationToken cancellationToken)
    {
        string? parentDir = Path.GetDirectoryName(fullTargetPath);
        if (string.IsNullOrEmpty(parentDir))
        {
            return new RawArchiveSaveResult(DownloadStatus.Failed, new IOException("Target directory is invalid."));
        }

        string tempPath = Path.Join(parentDir, $".fireaxe-raw-{Guid.NewGuid():N}.tmp");
        IDownloadItem? download = null;
        try
        {
            Directory.CreateDirectory(parentDir);
            download = downloadService.Download(url, tempPath);
            if (await addonTaskCreator.StartNew(self => self.DownloadItem = download).ConfigureAwait(false))
            {
                download.Cancel();
                await WaitForDownloadCleanupAsync(download, tempPath).ConfigureAwait(false);
                return new RawArchiveSaveResult(DownloadStatus.Cancelled);
            }

            try
            {
                await download.WaitAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                download.Cancel();
                await WaitForDownloadCleanupAsync(download, tempPath).ConfigureAwait(false);
                return new RawArchiveSaveResult(DownloadStatus.Cancelled);
            }

            if (download.Status == DownloadStatus.Succeeded)
            {
                if (!File.Exists(tempPath))
                {
                    return new RawArchiveSaveResult(DownloadStatus.Failed, new FileNotFoundException("Downloaded file is missing.", tempPath));
                }
                File.Move(tempPath, fullTargetPath, overwrite: true);
                return new RawArchiveSaveResult(DownloadStatus.Succeeded);
            }
            if (download.Status == DownloadStatus.Cancelled)
            {
                return new RawArchiveSaveResult(DownloadStatus.Cancelled);
            }
            return new RawArchiveSaveResult(DownloadStatus.Failed, download.Exception);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new RawArchiveSaveResult(DownloadStatus.Failed, ex);
        }
        finally
        {
            if (download is not null)
            {
                var captured = download;
                download.Dispose();
                await addonTaskCreator.StartNew(self =>
                {
                    if (self.DownloadItem == captured)
                    {
                        self.DownloadItem = null;
                    }
                }).ConfigureAwait(false);
            }
            try
            {
                ResumeRecord.DeleteTempFiles(tempPath);
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Failed cleaning up temporary raw workshop file: {TempPath}", tempPath);
            }
        }
    }

    private static async Task WaitForDownloadCleanupAsync(IDownloadItem download, string tempPath)
    {
        try
        {
            await download.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed waiting for cancelled raw download to finish cleanup: {FilePath}", tempPath);
        }
    }

    public IDownloadItem? DownloadItem
    {
        get => _download;
        private set 
        { 
            if (NotifyAndSetIfChanged(ref _download, value))
            {
                if (value != null)
                {
                    Root.NotifyDownloadItem(value);
                }
            }
        }
    }

    public bool RequestAutoSetName
    {
        get => _requestAutoSetName;
        set
        {
            this.ThrowIfInvalid();

            if (NotifyAndSetIfChanged(ref _requestAutoSetName, value))
            {
                Root.RequestSave = true;
            }
        }
    }

    public bool RequestApplyTagsFromWorkshop
    {
        get => _requestApplyTagsFromWorkshop;
        set
        {
            this.ThrowIfInvalid();

            if (NotifyAndSetIfChanged(ref _requestApplyTagsFromWorkshop, value))
            {
                Root.RequestSave = true;
            }
        }
    }

    private string? CurrentVpkFileName
    {
        get => _currentVpkFileName;
        set
        {
            if (value == _currentVpkFileName)
            {
                return;
            }

            _currentVpkFileName = value;
            NotifyChanged();
            NotifyChanged(nameof(VpkFilePath));
        }
    }

    public async Task<GetPublishedFileDetailsResult> GetPublishedFileDetailsAsync(CancellationToken cancellationToken = default)
    {
        this.ThrowIfInvalid();

        var id = PublishedFileId;
        var result = await GetOrCreateRawDetailsTask(out var generation).WaitAsync(cancellationToken).ConfigureAwait(false);
        // The details-cache write is an apply-phase action: it always lands
        // on the root task scheduler, never on a scan/background thread.
        var addonTaskCreator = this.GetValidTaskCreator();
        await addonTaskCreator.StartNew(self =>
        {
            if (self.PublishedFileId == id && generation == self.CurrentDetailsGeneration())
                self.PublishedFileDetailsCache = result.IsSucceeded ? result.Content
                    : result.FailureKind == WorkshopMetadataFailureKind.AccessRestricted ? self.DisplayOnlyDetails() : null;
        }).ConfigureAwait(false);
        return result;
    }

    // Raw details fetch with in-flight deduplication, without writing the
    // details cache. The workshop check scanner uses this and carries the
    // fresh details in its outcome; the cache is written when the outcome
    // is applied.
    private Task<GetPublishedFileDetailsResult> GetOrCreateRawDetailsTask(out DetailsGeneration generation)
    {
        generation = CurrentDetailsGeneration();
        var task = _getPublishedFileDetailsTask;
        if (task == null || task.IsCompleted || _detailsGeneration != generation)
        {
            _detailsGeneration = generation;
            var addonTaskCreator = this.GetValidTaskCreator();
            task = DoGetPublishedFileDetailsAsync(DestructionCancellationToken);
            _getPublishedFileDetailsTask = task;
            _getPublishedFileDetailsTask.ContinueWith(_ => addonTaskCreator.StartNew(self =>
            {
                if (self._getPublishedFileDetailsTask == task)
                {
                    self._getPublishedFileDetailsTask = null;
                }
            }));
        }
        return task;
    }

    public async Task<PublishedFileDetails?> GetPublishedFileDetailsAllowCacheAsync(CancellationToken cancellationToken = default)
    {
        this.ThrowIfInvalid();

        var cache = PublishedFileDetailsCache;
        if (cache != null)
        {
            return cache;
        }
        var result = await GetPublishedFileDetailsAsync(cancellationToken).ConfigureAwait(false);
        if (result.IsSucceeded)
        {
            return result.Content;
        }
        return null;
    }

    protected override void OnClearCaches()
    {
        base.OnClearCaches();

        PublishedFileDetailsCache = null;
    }

    public class DeleteRedundantVpkFilesReport
    {
        internal static readonly DeleteRedundantVpkFilesReport Empty = new([]);

        private long _totalFileSize = -1;

        internal DeleteRedundantVpkFilesReport(IReadOnlyCollection<string> files)
        {
            Files = files;
        }

        public bool IsEmpty => Files.Count == 0;

        public IReadOnlyCollection<string> Files { get; }

        public long TotalFileSize 
        {
            get
            {
                if (_totalFileSize <= 0)
                {
                    _totalFileSize = 0;
                    foreach (string file in Files)
                    {
                        try
                        {
                            if (File.Exists(file))
                            {
                                _totalFileSize += new FileInfo(file).Length;
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, "Exception occurred during getting the size of the file {FilePath}", file);
                        }
                    }
                }

                return _totalFileSize;
            }
        }

        public static DeleteRedundantVpkFilesReport Combine(IEnumerable<DeleteRedundantVpkFilesReport> reports)
        {
            ArgumentNullException.ThrowIfNull(reports);

            return new DeleteRedundantVpkFilesReport(reports.SelectMany(report => report.Files).ToArray());
        }

        public void Execute()
        {
            foreach (string file in Files)
            {
                if (File.Exists(file))
                {
                    FileSystemUtils.MoveToRecycleBin(file);
                }
            }
        }
    }

    public DeleteRedundantVpkFilesReport RequestDeleteRedundantVpkFiles()
    {
        this.ThrowIfInvalid();

        string dirPath = FullFilePath;
        if (!Directory.Exists(dirPath))
        {
            return DeleteRedundantVpkFilesReport.Empty;
        }

        var vpks = new List<string>(Directory.EnumerateFiles(dirPath, "*.vpk"));
        if (vpks.Count == 0)
        {
            return DeleteRedundantVpkFilesReport.Empty;
        }

        WorkshopVpkMetaInfo? metaInfo = null;
        string metaInfoPath = Path.Join(dirPath, MetaInfoFileName);
        if (File.Exists(metaInfoPath))
        {
            string metaInfoJson = File.ReadAllText(metaInfoPath);
            try
            {
                metaInfo = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(metaInfoJson, s_metaInfoJsonSettings);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during deserializing json file {FilePath}", metaInfoPath);
            }
        }
        bool currentVpkPresent = false;
        if (metaInfo?.CurrentFile is { } currentVpk)
        {
            for (int i = 0, len = vpks.Count; i < len; i++)
            {
                if (Path.GetFileName(vpks[i]) == currentVpk)
                {
                    vpks.RemoveAt(i);
                    currentVpkPresent = true;
                    break;
                }
            }
        }

        if (!currentVpkPresent)
        {
            int latestVpkIndex = -1;
            long maxTicks = 0;
            for (int i = 0, len = vpks.Count; i < len; i++)
            {
                long ticks = File.GetCreationTimeUtc(vpks[i]).Ticks;
                if (latestVpkIndex < 0 || ticks > maxTicks)
                {
                    latestVpkIndex = i;
                    maxTicks = ticks;
                }
            }

            if (latestVpkIndex >= 0)
            {
                vpks.RemoveAt(latestVpkIndex);
            }
        }

        return new DeleteRedundantVpkFilesReport(vpks);
    }

    public enum ConvertToLocalStatus
    {
        Succeeded,
        Busy,
        VpkFileMissing,
        AmbiguousVpkFile,
        TargetFileExists,
        Failed,
    }

    public sealed class ConvertToLocalResult
    {
        internal ConvertToLocalResult(ConvertToLocalStatus status, LocalVpkAddon? addon = null, Exception? exception = null)
        {
            Status = status;
            Addon = addon;
            Exception = exception;
        }

        public ConvertToLocalStatus Status { get; }

        public bool IsSucceeded => Status == ConvertToLocalStatus.Succeeded;

        // The newly created local addon, when the conversion succeeded.
        public LocalVpkAddon? Addon { get; }

        public Exception? Exception { get; }
    }

    public ConvertToLocalStatus InspectConvertToLocal() => InspectConvertToLocal(out _, out _);

    private ConvertToLocalStatus InspectConvertToLocal(out string sourceFilePath, out string targetFilePath)
    {
        sourceFilePath = targetFilePath = "";
        if (!IsValid || !Root.IsDirectoryPathSet) return ConvertToLocalStatus.Failed;
        if (IsPendingDeletion || DownloadItem != null || DownloadCheckTask is { IsCompleted: false } || SaveRawArchiveTask is { IsCompleted: false })
            return ConvertToLocalStatus.Busy;
        try
        {
            string dirPath = FullFilePath;
            string name = Name;
            if (Parent.FileSystemPath is not { } parentPath) return ConvertToLocalStatus.Failed;
            // Resolve the VPK file currently in use. The meta info file is
            // authoritative; when it is missing or unreadable, fall back
            // to the folder contents only when they are unambiguous.
            string? currentFileName = null;
            string metaInfoPath = Path.Join(dirPath, MetaInfoFileName);
            if (File.Exists(metaInfoPath))
            {
                try
                {
                    var metaInfo = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaInfoPath), s_metaInfoJsonSettings);
                    currentFileName = metaInfo?.CurrentFile;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Unreadable metadata falls back to a single unambiguous VPK.
                }
            }

            if (currentFileName is not null)
            {
                sourceFilePath = Path.Join(dirPath, currentFileName);
                if (!WorkshopVpkMetaInfo.IsValidCurrentFileName(currentFileName)
                    || !FileSystemUtils.IsPathUnderDirectory(sourceFilePath, dirPath)
                    || !File.Exists(sourceFilePath))
                {
                    return ConvertToLocalStatus.VpkFileMissing;
                }
            }
            else
            {
                if (!Directory.Exists(dirPath))
                {
                    return ConvertToLocalStatus.VpkFileMissing;
                }
                var vpkFiles = Directory.EnumerateFiles(dirPath, "*.vpk").ToArray();
                if (vpkFiles.Length == 0)
                {
                    return ConvertToLocalStatus.VpkFileMissing;
                }
                if (vpkFiles.Length > 1)
                {
                    return ConvertToLocalStatus.AmbiguousVpkFile;
                }
                sourceFilePath = vpkFiles[0];
            }

            targetFilePath = Path.Join(parentPath, name + ".vpk");
            if (File.Exists(targetFilePath))
            {
                return ConvertToLocalStatus.TargetFileExists;
            }

            return ConvertToLocalStatus.Succeeded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ConvertToLocalStatus.Failed;
        }
    }

    // Converts this workshop addon into a local addon in the same group:
    // the current VPK file is moved next to the group as a plain .vpk file,
    // a new LocalVpkAddon takes over this node's Id and all of its saved
    // fields (so dependencies and references keep working), the cached
    // workshop preview image becomes the local addon's linked image when
    // possible, and the workshop folder (meta info and any redundant old
    // VPK files) is moved to the recycle bin. The former published file ID
    // is kept on the local addon. This node is destroyed by the conversion.
    public async Task<ConvertToLocalResult> ConvertToLocalAsync()
    {
        this.ThrowIfInvalid();

        var status = InspectConvertToLocal(out var sourceFilePath, out var targetFilePath);
        if (status != ConvertToLocalStatus.Succeeded) return new(status);

        var root = Root;
        var group = Group;
        string dirPath = FullFilePath;
        string name = Name;
        var parentPath = Parent.FileSystemPath!;
        string? movedFromPath = null;
        string? movedToPath = null;
        string? copiedImagePath = null;
        bool workshopNodeDestroyed = false;
        WorkshopVpkAddonSave? snapshotWorkshopSave = null;

        try
        {
            // Build the local addon's save from this addon's own save, so
            // every persisted field (name, enabled state, tags, priority,
            // creation time, dependencies, custom image, conflict ignores)
            // carries over verbatim.
            var workshopSave = (WorkshopVpkAddonSave)CreateSave();
            snapshotWorkshopSave = workshopSave;
            var localSave = new LocalVpkAddonSave
            {
                Id = workshopSave.Id,
                IsEnabled = workshopSave.IsEnabled,
                Name = workshopSave.Name,
                Priority = workshopSave.Priority,
                CreationTime = workshopSave.CreationTime,
                Tags = workshopSave.Tags,
                DependentAddonIds = workshopSave.DependentAddonIds,
                CustomImagePath = workshopSave.CustomImagePath,
                IsConflictCheckIgnored = workshopSave.IsConflictCheckIgnored,
                ConflictIgnoringFiles = workshopSave.ConflictIgnoringFiles,
                FormerPublishedFileId = workshopSave.PublishedFileId,
            };

            File.Move(sourceFilePath, targetFilePath);
            movedFromPath = sourceFilePath;
            movedToPath = targetFilePath;

            // Preserve the cached workshop preview image as the local
            // addon's linked image, when there is one and the addon does
            // not already have a linked image.
            try
            {
                string imageCacheFilePath = GetImageCacheFilePath();
                if (File.Exists(imageCacheFilePath) && TryGetLinkedImageFilePath() is null)
                {
                    string? extension = DetectLinkedImageExtension(imageCacheFilePath);
                    if (extension is not null)
                    {
                        string targetImagePath = Path.Join(parentPath, name + extension);
                        File.Copy(imageCacheFilePath, targetImagePath, overwrite: false);
                        copiedImagePath = targetImagePath;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during copying the workshop image cache file for conversion: {DirectoryPath}", dirPath);
            }

            // Destroying this node frees its Id, so the local node created
            // from the save below takes over the same Id. DestroyAsync may
            // wait on background tasks and resume on a thread-pool thread,
            // so hop back to root.TaskScheduler before mutating the tree.
            await DestroyAsync().ConfigureAwait(false);
            workshopNodeDestroyed = true;

            var localAddon = await Task.Factory.StartNew(
                () =>
                {
                    root.ThrowIfInvalid();
                    group?.ThrowIfInvalid();
                    var created = (LocalVpkAddon)AddonNode.LoadSave(localSave, root, group);
                    root.RequestSave = true;
                    return created;
                },
                CancellationToken.None,
                TaskCreationOptions.DenyChildAttach,
                root.TaskScheduler).ConfigureAwait(false);

            // The workshop folder (meta info and any redundant old VPK
            // files) is no longer needed; the current VPK was moved out
            // above and is kept.
            try
            {
                if (Directory.Exists(dirPath))
                {
                    FileSystemUtils.MoveToRecycleBin(dirPath);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during moving the workshop folder to recycle bin: {DirectoryPath}", dirPath);
            }

            Log.Information("Converted workshop addon {PublishedFileId} to a local addon: {FilePath}", workshopSave.PublishedFileId, targetFilePath);
            return new(ConvertToLocalStatus.Succeeded, localAddon);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during converting the workshop addon to a local addon: {DirectoryPath}", dirPath);

            if (copiedImagePath is not null)
            {
                try
                {
                    if (File.Exists(copiedImagePath))
                    {
                        File.Delete(copiedImagePath);
                    }
                }
                catch (Exception rbEx)
                {
                    Log.Error(rbEx, "Rollback failed while deleting copied preview image: {FilePath}", copiedImagePath);
                }
            }

            if (movedFromPath is not null && movedToPath is not null)
            {
                try
                {
                    if (File.Exists(movedToPath) && !File.Exists(movedFromPath))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(movedFromPath)!);
                        File.Move(movedToPath, movedFromPath);
                    }
                }
                catch (Exception rbEx)
                {
                    Log.Error(rbEx, "Rollback failed while moving VPK back to workshop folder: {FilePath}", movedFromPath);
                }
            }

            if (workshopNodeDestroyed && snapshotWorkshopSave is not null && root.IsValid && (group is null || group.IsValid))
            {
                try
                {
                    await Task.Factory.StartNew(
                        () =>
                        {
                            if (root.IsValid && (group is null || group.IsValid))
                            {
                                AddonNode.LoadSave(snapshotWorkshopSave, root, group);
                            }
                        },
                        CancellationToken.None,
                        TaskCreationOptions.DenyChildAttach,
                        root.TaskScheduler).ConfigureAwait(false);
                }
                catch (Exception rbEx)
                {
                    Log.Error(rbEx, "Rollback failed while restoring workshop node: {DirectoryPath}", dirPath);
                }
            }

            return new(ConvertToLocalStatus.Failed, null, ex);
        }
    }

    private static string? DetectLinkedImageExtension(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            Span<byte> buffer = stackalloc byte[12];
            int length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            ReadOnlySpan<byte> header = buffer[..length];
            if (header is [0xFF, 0xD8, 0xFF, ..]) return ".jpg";
            if (header is [0x89, 0x50, 0x4E, 0x47, ..]) return ".png";
            if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return ".gif";
            if (header.StartsWith("RIFF"u8) && length == 12 && header[8..].SequenceEqual("WEBP"u8)) return ".webp";
            if (header.StartsWith("BM"u8)) return ".bmp";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during detecting the image format: {FilePath}", filePath);
        }
        return null;
    }

    public override async Task<string?> TryGetSuggestedNameAsync(object? arg = null, CancellationToken cancellationToken = default)
    {
        this.ThrowIfInvalid();

        var addonTaskCreator = this.GetValidTaskCreator();

        if ((await GetPublishedFileDetailsAllowCacheAsync(cancellationToken).ConfigureAwait(false))?.Title is { } title)
        {
            title = SanitizeName(PublishedFileUtils.PrepareTitleForLocalName(title), out bool empty);
            if (!empty)
            {
                return title;
            }
        }

        if (arg == ForceUseWorkshopTitle)
        {
            return null;
        }

        var baseTask = Task.FromResult<string?>(null);
        await addonTaskCreator.StartNew(_ =>
        {
            try
            {
                baseTask = base.TryGetSuggestedNameAsync(cancellationToken);
            }
            catch (OperationCanceledException) { }
        }).ConfigureAwait(false);
        return await baseTask.ConfigureAwait(false);
    }

    private enum DownloadMode { Check, CheckOnly, MissingOnly, Update, Force }

    private ulong _checkingId;
    private DownloadMode _requestedMode;

    public Task CheckDownloadAsync(bool forceDownload = false)
        => StartDownloadCheck(forceDownload ? DownloadMode.Force : DownloadMode.Check);

    internal Task CheckDownloadOnlyAsync() => StartDownloadCheck(DownloadMode.CheckOnly);

    public Task UpdateIfNeededAsync() => StartDownloadCheck(DownloadMode.Update);

    internal Task DownloadMissingAsync(ulong id)
        => IsValid && Root.IsValid && PublishedFileId == id
            ? StartDownloadCheck(DownloadMode.MissingOnly) : Task.CompletedTask;

    private Task StartDownloadCheck(DownloadMode mode)
    {
        this.ThrowIfInvalid();
        if (_publishedFileId is not { } id)
        {
            SetProblem<WorkshopVpkNotLoadedProblem>(VpkFilePath is null && GetNonVpkArchiveProblem() is null ? new(this) : null);
            return Task.CompletedTask;
        }

        // Requests are made on the node's owning thread. Join the whole scan,
        // including queueing, transfer, validation and application of results.
        if (SaveRawArchiveTask is { IsCompleted: false } saving)
        {
            return saving;
        }
        if (DownloadCheckTask is { IsCompleted: false } running)
        {
            if (_checkingId != id)
                return CheckAfterRetargetAsync(running, id, mode);

            // Only a check that didn't attempt a transfer may need a second
            // pass. Never queue a forced retry behind an existing download.
            if (mode == DownloadMode.Update && _requestedMode is DownloadMode.Check or DownloadMode.CheckOnly or DownloadMode.MissingOnly)
                _requestedMode = mode;
            else if (mode == DownloadMode.MissingOnly && _requestedMode is DownloadMode.Check or DownloadMode.CheckOnly)
                _requestedMode = mode;
            return running;
        }

        _checkingId = id;
        _requestedMode = mode;
        var checkTask = RunDownloadRequestAsync(id, mode);
        DownloadCheckTask = checkTask;
        checkTask.ContinueWith(_ =>
        {
            if (DownloadCheckTask == checkTask) DownloadCheckTask = null;
        }, Root.TaskScheduler);

        SetProblem<WorkshopVpkNotLoadedProblem>(VpkFilePath is null && GetNonVpkArchiveProblem() is null ? new(this) : null);
        return checkTask;
    }

    private async Task CheckAfterRetargetAsync(Task previous, ulong id, DownloadMode mode)
    {
        await previous;
        if (IsValid && Root.IsValid && PublishedFileId == id)
            await StartDownloadCheck(mode);
    }

    private async Task RunDownloadRequestAsync(ulong id, DownloadMode mode)
    {
        var creator = this.GetValidTaskCreator();
        while (true)
        {
            var decision = await RunDownloadCheckTask(id, creator, mode);
            if (decision is not { IsCheckOnly: true } || !IsValid || !Root.IsValid || PublishedFileId != id)
                return;

            // A click during a pure check must still work. A completed,
            // failed or cancelled transfer never reaches this branch.
            if (_requestedMode == mode || (_requestedMode == DownloadMode.MissingOnly && !decision.FileMissing))
                return;
            mode = _requestedMode;
        }
    }

    protected override void OnCheck(Action<Task> taskSubmitter)
    {
        base.OnCheck(taskSubmitter);

        taskSubmitter(CheckDownloadAsync());
    }

    private async Task<WorkshopCheckDecision?> RunDownloadCheckTask(ulong publishedFileId, ValidTaskCreator<WorkshopVpkAddon> addonTaskCreator, DownloadMode mode)
    {
        // B3 scan/apply: take a snapshot on the calling thread, scan in the
        // background (WorkshopCheckScanner), then apply the outcome on the
        // root task scheduler. The move block is held for the scan except
        // around the long network fetches, where the hooks release it so
        // the user can still rename/move the node, as before the split.
        var blockMove = new MoveBlockHolder { Current = BlockMove() };
        bool invalid = false;
        try
        {
            var snapshot = new WorkshopCheckSnapshot(
                publishedFileId,
                FullFilePath,
                Path.Join(FullFilePath, MetaInfoFileName),
                GetImageCacheFilePath(),
                PublishedFileDetailsCache is { } cached && (cached.IsCollection || WorkshopMetadataAccumulator.Downloadable(cached))
                    ? cached : null,
                // User updates opt into available versions, dependency
                // repairs only opt into missing files. Neither forces a copy.
                mode == DownloadMode.Update || (mode != DownloadMode.MissingOnly && IsAutoUpdateActually),
                mode is DownloadMode.MissingOnly or DownloadMode.Update || mode != DownloadMode.CheckOnly && Root.IsAutoDownloadOnCheck,
                mode == DownloadMode.Force,
                RequestAutoSetName,
                RequestApplyTagsFromWorkshop);
            var routes = Root.ProxyGenerations;
            var httpClient = routes == null ? Root.HttpClient : null;
            var downloadService = Root.DownloadService;
            var cancellationToken = DestructionCancellationToken;
            // Start the details fetch on the calling thread, as before the
            // split, so in-flight deduplication stays single-threaded.
            var detailsTask = GetOrCreateRawDetailsTask(out var generation);

            var hooks = new WorkshopCheckScanHooks
            {
                FetchDetailsAsync = () => detailsTask.WaitAsync(cancellationToken),
                ReleaseMoveBlockAsync = () => addonTaskCreator.StartNew(self => blockMove.Current.Dispose()),
                AcquireMoveBlockAsync = async () =>
                {
                    string? dirPath = null;
                    bool hookInvalid = await addonTaskCreator.StartNew(self =>
                    {
                        if (self.PublishedFileId != publishedFileId) return;
                        blockMove.Current = self.BlockMove();
                        dirPath = self.FullFilePath;
                    }).ConfigureAwait(false);
                    return hookInvalid ? null : dirPath;
                },
                SetDownloadItemAsync = item => addonTaskCreator.StartNew(self => self.DownloadItem = item),
            };

            var outcome = await WorkshopCheckScanner.ScanAsync(snapshot, httpClient, downloadService, hooks, cancellationToken, routes)
                .ConfigureAwait(false);
            if (outcome is null)
            {
                // Node went away or changed ID while the move block was released.
                invalid = true;
                return null;
            }

            invalid = await addonTaskCreator.StartNew(self => self.ApplyWorkshopCheckOutcome(snapshot, outcome, blockMove, generation))
                .ConfigureAwait(false);
            return invalid ? null : outcome.Decision;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during WorkshopVpkAddon.RunDownloadCheckTask.");
            return null;
        }
        finally
        {
            if (!invalid)
            {
                invalid = await addonTaskCreator.StartNew(self =>
                {
                    blockMove.Current.Dispose();
                }).ConfigureAwait(false);
            }
        }
    }

    // Apply phase of the workshop download check: runs on the root task
    // scheduler and replays the scan outcome onto the live node in a fixed
    // order, with the auto-rename last, after the download decision has
    // landed (Hadwin's option (a): same check cycle, rename at the end).
    private void ApplyWorkshopCheckOutcome(WorkshopCheckSnapshot snapshot, WorkshopCheckOutcome outcome, MoveBlockHolder blockMove, DetailsGeneration generation)
    {
        // Cheap stale-result recheck: discard when the node was retargeted
        // to another published file or moved after the scan's last path
        // refresh.
        if (PublishedFileId != snapshot.PublishedFileId || FullFilePath != outcome.FinalDirPath) return;
        bool staleGeneration = generation != CurrentDetailsGeneration();
        if (staleGeneration)
        {
            if (outcome.LocalFileCommitted && outcome.MetaInfo is { } committedMeta
                && ReadInstalledMeta(FullFilePath, snapshot.PublishedFileId) is { } diskMeta
                && diskMeta.TimeUpdated >= committedMeta.TimeUpdated)
            {
                CurrentVpkFileName = diskMeta.CurrentFile;
                InvalidateProblem<WorkshopVpkNotLoadedProblem>();
                InvalidateProblem<AddonDownloadRequiredProblem>();
                InvalidateProblem<AddonDownloadFailedProblem>();
                InvalidateProblem<WorkshopNonVpkArchiveProblem>();
                if (AvailableUpdateTimeUpdated is { } avail && avail <= diskMeta.TimeUpdated)
                    AvailableUpdateTimeUpdated = null;
                if (diskMeta.DependenciesUnverified == true || diskMeta.DependenciesVerifiedVersion.HasValue)
                    SetVerification(diskMeta.DependenciesUnverified == true ? diskMeta.DependenciesUnverifiedVersion : null,
                        diskMeta.DependenciesUnverified == true ? diskMeta.DependenciesVerificationReason : null,
                        diskMeta.DependenciesVerifiedVersion);
                CheckFiles();
            }
            return;
        }

        // The details-cache write lives here, in the apply phase. A failed
        // fetch clears the cache, as before the split; the scan already
        // fell back to the snapshot's cached copy for its own decisions.
        PublishedFileDetailsCache = outcome.DetailsFailureKind == WorkshopMetadataFailureKind.AccessRestricted
            ? DisplayOnlyDetails() : outcome.FreshDetails;

        var pfd = outcome.EffectiveDetails;
        if (outcome.InvalidPublishedFileId)
        {
            SetProblem(new InvalidPublishedFileIdProblem(this, snapshot.PublishedFileId));
        }
        else if (pfd is not null)
        {
            InvalidateProblem<InvalidPublishedFileIdProblem>();
            InvalidateProblem<AddonDetailsUnavailableProblem>();
            if (pfd.IsCollection)
            {
                // Mis-created single node for a collection: never
                // downloaded (see WorkshopCheckScanner.Decide); tell
                // the user to use the collection flow instead.
                SetProblem(new AddonIsCollectionProblem(this));
            }
            else
            {
                InvalidateProblem<AddonIsCollectionProblem>();
            }
        }
        else
        {
            if (outcome.DetailsFailureKind == WorkshopMetadataFailureKind.AccessRestricted)
            {
                AvailableUpdateTimeUpdated = null;
                InvalidateProblem<InvalidPublishedFileIdProblem>();
                InvalidateProblem<AddonDownloadRequiredProblem>();
            }
            // The details could not be obtained and no cached copy survived,
            // so nothing could be checked or downloaded for this item. Say
            // so instead of silently doing nothing: the Steam API reports
            // some existing items as not found (see PublishedFileUtils), and
            // those items stay in this state until their details become
            // available.
            SetProblem(new AddonDetailsUnavailableProblem(this)
            {
                FailureKind = outcome.DetailsFailureKind,
                FailureReason = outcome.DetailsFailureReason,
                FailureStatus = outcome.DetailsFailureStatus,
                FailureStage = outcome.DetailsFailureStage
            });
        }

        switch (outcome.DownloadProblemAction)
        {
            case WorkshopDownloadProblemAction.Failed:
                if (outcome.FailedDownloadException is WorkshopNonVpkArchiveException)
                {
                    InvalidateProblem<AddonDownloadFailedProblem>();
                    InvalidateProblem<WorkshopVpkNotLoadedProblem>();
                    InvalidateProblem<AddonDownloadRequiredProblem>();
                    SetProblem(new WorkshopNonVpkArchiveProblem(this)
                    {
                        Url = outcome.FailedDownloadUrl!,
                        FilePath = outcome.FailedDownloadFilePath!,
                        Exception = outcome.FailedDownloadException
                    });
                    break;
                }
                InvalidateProblem<WorkshopNonVpkArchiveProblem>();
                SetProblem(new AddonDownloadFailedProblem(this)
                {
                    Url = outcome.FailedDownloadUrl!,
                    FilePath = outcome.FailedDownloadFilePath!,
                    Exception = outcome.FailedDownloadException
                });
                // A dependency download may have had no prior check to
                // populate the manual retry button.
                if (outcome.Decision is { FileMissing: true } or { UpdateAvailable: true })
                    goto case WorkshopDownloadProblemAction.CheckOnly;
                break;
            case WorkshopDownloadProblemAction.CheckOnly:
                InvalidateProblem<WorkshopNonVpkArchiveProblem>();
                if (outcome.Decision is { FileMissing: true })
                {
                    SetProblem(new AddonDownloadRequiredProblem(this));
                    AvailableUpdateTimeUpdated = null;
                }
                else
                {
                    // Both check-only and transfer outcomes have details.
                    AvailableUpdateTimeUpdated = pfd!.TimeUpdated;
                    InvalidateProblem<AddonDownloadRequiredProblem>();
                }
                break;
            case WorkshopDownloadProblemAction.Clear:
                InvalidateProblem<AddonDownloadRequiredProblem>();
                AvailableUpdateTimeUpdated = null;
                InvalidateProblem<AddonDownloadFailedProblem>();
                InvalidateProblem<WorkshopNonVpkArchiveProblem>();
                // Confirmed up to date (nothing to download, or the download
                // just landed): an ignored version that is not newer than
                // the current details is stale, e.g. the item was updated
                // from elsewhere. Drop the record so it does not pile up
                // in the ignored-updates tool. A newer ignored version
                // (details fetch fell back to an older cache) is kept.
                if (pfd is not null && _ignoredUpdateTimeUpdated is { } ignoredTimeUpdated
                    && ignoredTimeUpdated <= pfd.TimeUpdated)
                {
                    IgnoredUpdateTimeUpdated = null;
                }
                break;
            case WorkshopDownloadProblemAction.None:
                break;
        }

        if (outcome.MetaInfo is not null)
        {
            CurrentVpkFileName = outcome.MetaInfo.CurrentFile;
            if (outcome.LocalFileCommitted && HasUnverifiedDependencies) PersistVerification();
            InvalidateProblem<WorkshopVpkNotLoadedProblem>();
        }
        else
        {
            CurrentVpkFileName = null;
        }

        if (pfd is not null && snapshot.RequestApplyTagsFromWorkshop && RequestApplyTagsFromWorkshop)
        {
            var tags = pfd.Tags;
            if (tags is not null)
            {
                foreach (var tagObj in tags)
                {
                    AddTag(tagObj?.Tag);
                }
                RequestApplyTagsFromWorkshop = false;
            }
        }

        // Auto-rename last: the scan never renamed, so the download above
        // landed in the pre-rename folder and the rename now moves the
        // whole folder, meta info included. Only rename when the request
        // is still standing (a manual rename during the scan clears it).
        if (pfd is not null && snapshot.RequestAutoSetName && RequestAutoSetName)
        {
            blockMove.Current.Dispose();

            var name = Parent.GetUniqueChildName(PublishedFileUtils.PrepareTitleForLocalName(pfd.Title));
            try
            {
                Name = name;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during setting the name of the workshop vpk addon.");
            }

            blockMove.Current = BlockMove();
        }

        // A check may discover or replace the preloaded VPK. Recheck its
        // size and validity after auto-rename so both use the final path.
        CheckFiles();
        _ = CheckVpkValidity();
    }

    // Mutable holder so the scan hooks and the apply phase can swap the
    // move-block token across scheduler hops.
    private sealed class MoveBlockHolder
    {
        public required IDisposable Current { get; set; }
    }

    public string GetImageCacheFilePath()
    {
        return Path.Join(Root.CacheDirectoryPath, GetImageCacheFileName());
    }

    private string GetImageCacheFileName()
    {
        return $"workshop_image_{PublishedFileId.GetValueOrDefault(0)}";
    }

    protected override Task OnDestroyAsync()
    {
        var tasks = new List<Task>();

        _download?.Cancel();
        if (DownloadCheckTask is { } downloadCheckTask)
        {
            tasks.Add(downloadCheckTask);
        }

        if (SaveRawArchiveTask is { } saveRawArchiveTask)
        {
            tasks.Add(saveRawArchiveTask);
        }

        if (_getPublishedFileDetailsTask != null)
        {
            tasks.Add(_getPublishedFileDetailsTask);
        }

        var baseTask = base.OnDestroyAsync();
        tasks.Add(baseTask);

        return TaskUtils.WhenAllIgnoreCanceled(tasks);
    }

    protected override void OnCreateSave(AddonNodeSave save0)
    {
        base.OnCreateSave(save0);

        var save = (WorkshopVpkAddonSave)save0;
        save.PublishedFileId = PublishedFileId;
        save.DependenciesUnverifiedVersion = DependenciesUnverifiedVersion;
        save.DependenciesVerifiedVersion = DependenciesVerifiedVersion;
        save.DependenciesVerificationReason = DependenciesVerificationReason;
        save.IsAutoUpdate = IsAutoUpdate;
        save.IgnoredUpdateTimeUpdated = IgnoredUpdateTimeUpdated;
        save.RequestAutoSetName = RequestAutoSetName;
        save.RequestApplyTagsFromWorkshop = RequestApplyTagsFromWorkshop;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> s_metaCommitLocks =
        new(StringComparer.OrdinalIgnoreCase);
    internal static Action<string>? BeforeMetaCommitHook { get; set; }

    private static object GetMetaCommitLock(string metaPath)
        => s_metaCommitLocks.GetOrAdd(Path.GetFullPath(metaPath), _ => new object());

    internal static WorkshopVpkMetaInfo? CommitDownloadedMetaInfo(
        string dirPath, ulong id, ulong downloadedTimeUpdated, string downloadedFileName)
    {
        if (!WorkshopVpkMetaInfo.IsValidCurrentFileName(downloadedFileName))
            return null;
        var metaPath = Path.Join(dirPath, MetaInfoFileName);
        BeforeMetaCommitHook?.Invoke("download");
        lock (GetMetaCommitLock(metaPath))
        {
            // A newer installation may have finished while this transfer was running.
            var disk = ReadInstalledMeta(dirPath, id);
            if (disk != null && disk.TimeUpdated > downloadedTimeUpdated)
                return disk;

            bool? unverified = null;
            ulong? unverifiedVersion = null;
            ulong? verifiedVersion = disk?.DependenciesVerifiedVersion;
            WorkshopDependencyVerificationReason? reason = null;
            if (disk != null)
            {
                if (disk.TimeUpdated == downloadedTimeUpdated)
                {
                    unverified = disk.DependenciesUnverified;
                    unverifiedVersion = disk.DependenciesUnverifiedVersion;
                    reason = disk.DependenciesVerificationReason;
                }
                else if (disk.DependenciesVerifiedVersion.HasValue
                    || disk.DependenciesUnverified == true
                    || disk.DependenciesUnverifiedVersion.HasValue)
                {
                    unverified = true;
                    unverifiedVersion = downloadedTimeUpdated;
                    reason = WorkshopDependencyVerificationReason.VersionChanged;
                }
            }

            var metaInfo = new WorkshopVpkMetaInfo
            {
                PublishedFileId = id,
                TimeUpdated = downloadedTimeUpdated,
                CurrentFile = downloadedFileName,
                DependenciesUnverified = unverified,
                DependenciesUnverifiedVersion = unverifiedVersion,
                DependenciesVerifiedVersion = verifiedVersion,
                DependenciesVerificationReason = reason
            };
            FileSystemUtils.AtomicWriteAllText(metaPath, JsonConvert.SerializeObject(metaInfo, s_metaInfoJsonSettings));
            return metaInfo;
        }
    }

    public bool HasUnverifiedDependencies => DependenciesUnverifiedVersion.HasValue;
    public ulong? DependenciesUnverifiedVersion { get; private set; }
    public ulong? DependenciesVerifiedVersion { get; private set; }
    public WorkshopDependencyVerificationReason? DependenciesVerificationReason { get; private set; }

    public void RecordDependencyVerification(WorkshopDependency item, bool graphTruncated = false)
    {
        if (!IsValid || PublishedFileId != item.Id) return;
        if (!item.Available)
        {
            if (item.LookupStatus == WorkshopDependencyLookupStatus.Unverified)
            {
                var pendingReason = item.VerificationReason == WorkshopDependencyVerificationReason.None
                    ? WorkshopDependencyVerificationReason.PendingDetails
                    : item.VerificationReason;
                SetVerification(item.Details?.TimeUpdated ?? 0UL, pendingReason, DependenciesVerifiedVersion, persist: true);
            }
            return;
        }
        bool truncated = graphTruncated || item.VerificationReason == WorkshopDependencyVerificationReason.Truncated;
        if (item.Verified && !truncated)
            SetVerification(null, null, item.Details!.TimeUpdated, persist: true);
        else if (truncated)
            SetVerification(item.Details!.TimeUpdated, WorkshopDependencyVerificationReason.Truncated,
                item.Verified ? item.Details.TimeUpdated : DependenciesVerifiedVersion, persist: true);
        else
            SetVerification(item.Details!.TimeUpdated, item.VerificationReason, DependenciesVerifiedVersion, persist: true);
    }

    private void SetVerification(ulong? unverifiedVersion, WorkshopDependencyVerificationReason? reason,
        ulong? verifiedVersion, bool persist = false)
    {
        if (unverifiedVersion == DependenciesUnverifiedVersion
            && reason == DependenciesVerificationReason
            && verifiedVersion == DependenciesVerifiedVersion) return;
        DependenciesUnverifiedVersion = unverifiedVersion;
        DependenciesVerificationReason = reason;
        DependenciesVerifiedVersion = verifiedVersion;
        NotifyChanged(nameof(DependenciesUnverifiedVersion));
        NotifyChanged(nameof(DependenciesVerificationReason));
        NotifyChanged(nameof(DependenciesVerifiedVersion));
        NotifyChanged(nameof(HasUnverifiedDependencies));
        if (persist)
        {
            Root.RequestSave = true;
            var staleUpdate = PersistVerification();
            if (staleUpdate is { } corrected)
            {
                DependenciesUnverifiedVersion = corrected.UnverifiedVersion;
                DependenciesVerificationReason = corrected.Reason;
                DependenciesVerifiedVersion = corrected.VerifiedVersion;
                NotifyChanged(nameof(DependenciesUnverifiedVersion));
                NotifyChanged(nameof(DependenciesVerificationReason));
                NotifyChanged(nameof(DependenciesVerifiedVersion));
                NotifyChanged(nameof(HasUnverifiedDependencies));
            }
        }
    }

    private (ulong UnverifiedVersion, WorkshopDependencyVerificationReason Reason, ulong? VerifiedVersion)? PersistVerification()
    {
        if (!IsValid || !Root.IsDirectoryPathSet || PublishedFileId is not { } id) return null;
        var dir = FullFilePath;
        if (string.IsNullOrEmpty(dir)) return null;
        var metaPath = Path.Join(dir, MetaInfoFileName);
        bool unverified = HasUnverifiedDependencies;
        ulong? unverifiedVersion = DependenciesUnverifiedVersion;
        ulong? verifiedVersion = DependenciesVerifiedVersion;
        var reason = DependenciesVerificationReason;
        BeforeMetaCommitHook?.Invoke("verify");
        lock (GetMetaCommitLock(metaPath))
        {
            if (!IsValid || PublishedFileId != id || FullFilePath != dir) return null;
            var meta = ReadInstalledMeta(dir, id);
            if (meta is null) return null;
            (ulong UnverifiedVersion, WorkshopDependencyVerificationReason Reason, ulong? VerifiedVersion)? staleCorrection = null;
            ulong recordedVersion = unverifiedVersion ?? verifiedVersion ?? 0;
            if (recordedVersion > 0 && meta.TimeUpdated > recordedVersion)
            {
                meta.DependenciesUnverified = true;
                meta.DependenciesUnverifiedVersion = meta.TimeUpdated;
                meta.DependenciesVerificationReason = WorkshopDependencyVerificationReason.VersionChanged;
                if (verifiedVersion.HasValue)
                    meta.DependenciesVerifiedVersion ??= verifiedVersion;
                staleCorrection = (meta.TimeUpdated, WorkshopDependencyVerificationReason.VersionChanged, meta.DependenciesVerifiedVersion);
            }
            else
            {
                meta.DependenciesUnverified = unverified ? true : null;
                meta.DependenciesUnverifiedVersion = unverifiedVersion;
                meta.DependenciesVerifiedVersion = verifiedVersion;
                meta.DependenciesVerificationReason = reason;
            }
            try
            {
                FileSystemUtils.AtomicWriteAllText(metaPath, JsonConvert.SerializeObject(meta, s_metaInfoJsonSettings));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Could not persist workshop dependency verification for {Id}", id);
                return null;
            }
            return staleCorrection;
        }
    }

    internal static WorkshopVpkMetaInfo? ReadInstalledMeta(string directory, ulong id)
    {
        var path = Path.Join(directory, MetaInfoFileName);
        if (!File.Exists(path)) return null;
        try
        {
            var meta = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(path), s_metaInfoJsonSettings);
            if (meta?.PublishedFileId != id || !WorkshopVpkMetaInfo.IsValidCurrentFileName(meta.CurrentFile)) return null;
            var target = Path.Join(directory, meta.CurrentFile);
            if (FileSystemUtils.IsPathUnderDirectory(target, directory) && File.Exists(target)
                && !File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint)) return meta;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Log.Debug(ex, "Unable to preload workshop metadata at {Path}", path);
        }
        return null;
    }

    protected override void OnLoadSave(AddonNodeSave save0)
    {
        base.OnLoadSave(save0);

        var save = (WorkshopVpkAddonSave)save0;
        if (save.PublishedFileId.HasValue)
        {
            PublishedFileId = save.PublishedFileId;
            var meta = Root.IsDirectoryPathSet ? ReadInstalledMeta(FullFilePath, save.PublishedFileId.Value) : null;
            _currentVpkFileName = meta?.CurrentFile;
            ulong? verifiedVersion = save.DependenciesVerifiedVersion ?? meta?.DependenciesVerifiedVersion;
            if (save.DependenciesUnverifiedVersion is { } version)
            {
                if (meta != null && meta.TimeUpdated > 0 && version > 0 && meta.TimeUpdated > version)
                    SetVerification(meta.TimeUpdated, WorkshopDependencyVerificationReason.VersionChanged, meta.DependenciesVerifiedVersion ?? verifiedVersion);
                else
                    SetVerification(version, save.DependenciesVerificationReason, verifiedVersion);
            }
            else if (meta?.DependenciesUnverified == true)
                SetVerification(meta.DependenciesUnverifiedVersion, meta.DependenciesVerificationReason, verifiedVersion);
            else if (verifiedVersion.HasValue)
            {
                if (meta != null && meta.TimeUpdated > 0 && meta.TimeUpdated != verifiedVersion.Value)
                    SetVerification(meta.TimeUpdated, WorkshopDependencyVerificationReason.VersionChanged, verifiedVersion);
                else
                    SetVerification(null, null, verifiedVersion);
            }
        }
        IsAutoUpdate = save.IsAutoUpdate;
        // After PublishedFileId above: changing the id clears the ignored
        // version, so the loaded record must be applied last.
        IgnoredUpdateTimeUpdated = save.IgnoredUpdateTimeUpdated;
        RequestAutoSetName = save.RequestAutoSetName;
        RequestApplyTagsFromWorkshop = save.RequestApplyTagsFromWorkshop;
    }

    private Task<GetPublishedFileDetailsResult> DoGetPublishedFileDetailsAsync(CancellationToken cancellationToken)
    {
        if (!_publishedFileId.HasValue)
        {
            return Task.FromResult(new GetPublishedFileDetailsResult(null, GetPublishedFileDetailsResultStatus.Failed));
        }
        return Root.FetchWorkshopDetailsAsync(_publishedFileId.Value, cancellationToken);
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var name = e.PropertyName;
        if (name == nameof(Name))
        {
            RequestAutoSetName = false;
        }
        else if (name == nameof(FullFilePath))
        {
            NotifyChanged(nameof(VpkFilePath));
        }
    }
}

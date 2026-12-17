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

    public static readonly object ForceUseWorkshopTitle = new();

    internal static readonly JsonSerializerSettings s_metaInfoJsonSettings = new()
    {
        Formatting = Formatting.Indented,
    }; 

    private ulong? _publishedFileId = null;

    private bool? _isAutoUpdate = null;

    private ulong? _ignoredUpdateTimeUpdated = null;

    private readonly WeakReference<PublishedFileDetails?> _publishedFileDetailsCache = new(null);
    private ProxyGenerationId? _detailsGeneration;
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
                Root.RequestSave = true;
            }
        }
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
            NotifyChanged();
        }
    }

    public Task? DownloadCheckTask { get; private set => NotifyAndSetIfChanged(ref field, value); } = null;

    public bool CanRequestUpdate() => IsValid && PublishedFileId.HasValue
        && DownloadItem is null && DownloadCheckTask is not { IsCompleted: false }
        && Problems.Any(problem => problem is AddonDownloadRequiredProblem or AddonUpdateAvailableProblem);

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
        var result = await GetOrCreateRawDetailsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
        // The details-cache write is an apply-phase action: it always lands
        // on the root task scheduler, never on a scan/background thread.
        var addonTaskCreator = this.GetValidTaskCreator();
        await addonTaskCreator.StartNew(self =>
        {
            if (self.PublishedFileId == id)
                self.PublishedFileDetailsCache = result.IsSucceeded ? result.Content : null;
        }).ConfigureAwait(false);
        return result;
    }

    // Raw details fetch with in-flight deduplication, without writing the
    // details cache. The workshop check scanner uses this and carries the
    // fresh details in its outcome; the cache is written when the outcome
    // is applied.
    private Task<GetPublishedFileDetailsResult> GetOrCreateRawDetailsTask()
    {
        using var lease = Root.ProxyGenerations?.Acquire();
        var task = _getPublishedFileDetailsTask;
        if (task == null || _detailsGeneration != lease?.GenerationId)
        {
            _detailsGeneration = lease?.GenerationId;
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

    protected override void OnClearCacheFiles()
    {
        base.OnClearCacheFiles();

        string imagePath = GetImageCacheFilePath();
        try
        {
            if (File.Exists(imagePath))
            {
                File.Delete(imagePath);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during deleting the image cache file: {FilePath}", imagePath);
        }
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

        if (DownloadItem is not null || DownloadCheckTask is { IsCompleted: false })
        {
            return new(ConvertToLocalStatus.Busy);
        }

        var root = Root;
        var group = Group;
        string dirPath = FullFilePath;
        string name = Name;
        var parentPath = Parent.FileSystemPath;
        if (parentPath is null)
        {
            return new(ConvertToLocalStatus.Failed);
        }

        string? movedFromPath = null;
        string? movedToPath = null;
        string? copiedImagePath = null;
        bool workshopNodeDestroyed = false;
        WorkshopVpkAddonSave? snapshotWorkshopSave = null;

        try
        {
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
                catch (Exception ex)
                {
                    Log.Error(ex, "Exception occurred during reading meta info file: {FilePath}", metaInfoPath);
                }
            }

            string sourceFilePath;
            if (currentFileName is not null)
            {
                sourceFilePath = Path.Join(dirPath, currentFileName);
                if (!WorkshopVpkMetaInfo.IsValidCurrentFileName(currentFileName)
                    || !FileSystemUtils.IsPathUnderDirectory(sourceFilePath, dirPath)
                    || !File.Exists(sourceFilePath))
                {
                    return new(ConvertToLocalStatus.VpkFileMissing);
                }
            }
            else
            {
                if (!Directory.Exists(dirPath))
                {
                    return new(ConvertToLocalStatus.VpkFileMissing);
                }
                var vpkFiles = Directory.EnumerateFiles(dirPath, "*.vpk").ToArray();
                if (vpkFiles.Length == 0)
                {
                    return new(ConvertToLocalStatus.VpkFileMissing);
                }
                if (vpkFiles.Length > 1)
                {
                    return new(ConvertToLocalStatus.AmbiguousVpkFile);
                }
                sourceFilePath = vpkFiles[0];
            }

            string targetFilePath = Path.Join(parentPath, name + ".vpk");
            if (File.Exists(targetFilePath))
            {
                return new(ConvertToLocalStatus.TargetFileExists);
            }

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
                        File.Copy(imageCacheFilePath, targetImagePath);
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
        // The linked-image lookup only accepts .jpg/.jpeg/.png, and the
        // workshop preview cache carries no file extension, so sniff the
        // format from the leading bytes.
        try
        {
            using var stream = File.OpenRead(filePath);
            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) < header.Length)
            {
                return null;
            }
            if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            {
                return ".jpg";
            }
            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                return ".png";
            }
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
            title = SanitizeName(title, out bool empty);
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

    private enum DownloadMode { Check, MissingOnly, Update, Force }

    private ulong _checkingId;
    private DownloadMode _requestedMode;

    public Task CheckDownloadAsync(bool forceDownload = false)
        => StartDownloadCheck(forceDownload ? DownloadMode.Force : DownloadMode.Check);

    public Task UpdateIfNeededAsync() => StartDownloadCheck(DownloadMode.Update);

    internal Task DownloadMissingAsync(ulong id)
        => IsValid && Root.IsValid && PublishedFileId == id
            ? StartDownloadCheck(DownloadMode.MissingOnly) : Task.CompletedTask;

    private Task StartDownloadCheck(DownloadMode mode)
    {
        this.ThrowIfInvalid();
        if (_publishedFileId is not { } id)
        {
            SetProblem<WorkshopVpkNotLoadedProblem>(VpkFilePath is null ? new(this) : null);
            return Task.CompletedTask;
        }

        // Requests are made on the node's owning thread. Join the whole scan,
        // including queueing, transfer, validation and application of results.
        if (DownloadCheckTask is { IsCompleted: false } running)
        {
            if (_checkingId != id)
                return CheckAfterRetargetAsync(running, id, mode);

            // Only a check that didn't attempt a transfer may need a second
            // pass. Never queue a forced retry behind an existing download.
            if (mode == DownloadMode.Update && _requestedMode is DownloadMode.Check or DownloadMode.MissingOnly)
                _requestedMode = mode;
            else if (mode == DownloadMode.MissingOnly && _requestedMode == DownloadMode.Check)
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

        SetProblem<WorkshopVpkNotLoadedProblem>(VpkFilePath is null ? new(this) : null);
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
                PublishedFileDetailsCache,
                // User updates opt into available versions, dependency
                // repairs only opt into missing files. Neither forces a copy.
                mode == DownloadMode.Update || (mode != DownloadMode.MissingOnly && IsAutoUpdateActually),
                mode is DownloadMode.MissingOnly or DownloadMode.Update || Root.IsAutoDownloadOnCheck,
                mode == DownloadMode.Force,
                RequestAutoSetName,
                RequestApplyTagsFromWorkshop);
            var routes = Root.ProxyGenerations;
            var httpClient = routes == null ? Root.HttpClient : null;
            var downloadService = Root.DownloadService;
            var cancellationToken = DestructionCancellationToken;
            // Start the details fetch on the calling thread, as before the
            // split, so in-flight deduplication stays single-threaded.
            var detailsTask = GetOrCreateRawDetailsTask();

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

            invalid = await addonTaskCreator.StartNew(self => self.ApplyWorkshopCheckOutcome(snapshot, outcome, blockMove))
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
    private void ApplyWorkshopCheckOutcome(WorkshopCheckSnapshot snapshot, WorkshopCheckOutcome outcome, MoveBlockHolder blockMove)
    {
        // Cheap stale-result recheck: discard when the node was retargeted
        // to another published file or moved after the scan's last path
        // refresh.
        if (PublishedFileId != snapshot.PublishedFileId || FullFilePath != outcome.FinalDirPath)
        {
            return;
        }

        // The details-cache write lives here, in the apply phase. A failed
        // fetch clears the cache, as before the split; the scan already
        // fell back to the snapshot's cached copy for its own decisions.
        PublishedFileDetailsCache = outcome.FreshDetails;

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
            // The details could not be obtained and no cached copy survived,
            // so nothing could be checked or downloaded for this item. Say
            // so instead of silently doing nothing: the Steam API reports
            // some existing items as not found (see PublishedFileUtils), and
            // those items stay in this state until their details become
            // available.
            SetProblem(new AddonDetailsUnavailableProblem(this));
        }

        switch (outcome.DownloadProblemAction)
        {
            case WorkshopDownloadProblemAction.Failed:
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
                if (outcome.Decision is { FileMissing: true })
                {
                    SetProblem(new AddonDownloadRequiredProblem(this));
                    InvalidateProblem<AddonUpdateAvailableProblem>();
                }
                else
                {
                    // Both check-only and transfer outcomes have details.
                    SetProblem(new AddonUpdateAvailableProblem(this, pfd!.TimeUpdated));
                    InvalidateProblem<AddonDownloadRequiredProblem>();
                }
                break;
            case WorkshopDownloadProblemAction.Clear:
                InvalidateProblem<AddonDownloadRequiredProblem>();
                InvalidateProblem<AddonUpdateAvailableProblem>();
                InvalidateProblem<AddonDownloadFailedProblem>();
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

            var name = Parent.GetUniqueChildName(pfd.Title);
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

        // CurrentVpkFileName was only backfilled above, after this check's
        // OnPostCheck already snapshotted a null FileSizePath/VpkFilePath,
        // so that pass computed no file size and skipped the VPK validity
        // check (B3 timing regression: workshop mods showed no file size
        // for the whole session). Re-run both now that the path is known;
        // placed after the auto-rename so they see the final folder path.
        CheckFiles();
        _ = CheckVpkValidity();
    }

    // Mutable holder so the scan hooks and the apply phase can swap the
    // move-block token across scheduler hops.
    private sealed class MoveBlockHolder
    {
        public required IDisposable Current { get; set; }
    }

    protected override async Task<byte[]?> DoGetImageAsync(CancellationToken cancellationToken)
    {
        byte[]? image = null;

        string imageCacheFilePath = GetImageCacheFilePath();
        try
        {
            var imageCacheInfo = new FileInfo(imageCacheFilePath);
            if (imageCacheInfo.Exists)
            {
                if (imageCacheInfo.Length > PublishedFileUtils.MaxImageDownloadBytes)
                {
                    Log.Warning("Skipped reading oversized cached workshop image ({Size} bytes): {FilePath}", imageCacheInfo.Length, imageCacheFilePath);
                }
                else
                {
                    image = await File.ReadAllBytesAsync(imageCacheFilePath, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during reading the image cache file: {FilePath}", imageCacheFilePath);
        }
        if (image != null)
        {
            return image;
        }

        var publishedFileDetails = await GetPublishedFileDetailsAllowCacheAsync(cancellationToken).ConfigureAwait(false);
        if (publishedFileDetails != null)
        {
            string imageUrl = publishedFileDetails.PreviewUrl;
            using var lease = Root.ProxyGenerations?.Acquire();
            image = await PublishedFileUtils.DownloadImageBytesAsync(lease?.Http ?? Root.HttpClient, imageUrl, cancellationToken).ConfigureAwait(false);
            if (image != null)
            {
                try
                {
                    await File.WriteAllBytesAsync(imageCacheFilePath, image).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Exception occurred during writing the image cache file: {FilePath}", imageCacheFilePath);
                }
            }
        }

        return image;
    }

    private string GetImageCacheFilePath()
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
        save.IsAutoUpdate = IsAutoUpdate;
        save.IgnoredUpdateTimeUpdated = IgnoredUpdateTimeUpdated;
        save.RequestAutoSetName = RequestAutoSetName;
        save.RequestApplyTagsFromWorkshop = RequestApplyTagsFromWorkshop;
    }

    protected override void OnLoadSave(AddonNodeSave save0)
    {
        base.OnLoadSave(save0);

        var save = (WorkshopVpkAddonSave)save0;
        if (save.PublishedFileId.HasValue)
        {
            PublishedFileId = save.PublishedFileId;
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

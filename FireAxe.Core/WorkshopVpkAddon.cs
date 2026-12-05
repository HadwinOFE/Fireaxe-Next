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

    private readonly WeakReference<PublishedFileDetails?> _publishedFileDetailsCache = new(null);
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
            if (currentFile is null)
            {
                return null;
            }
            return Path.Join(FullFilePath, currentFile);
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

            _publishedFileId = value;
            NotifyChanged();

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

    public Task<GetPublishedFileDetailsResult> GetPublishedFileDetailsAsync(CancellationToken cancellationToken = default)
    {
        this.ThrowIfInvalid();

        var task = _getPublishedFileDetailsTask;
        if (task == null)
        {
            var addonTaskCreator = this.GetValidTaskCreator();
            var rawTask = DoGetPublishedFileDetailsAsync(DestructionCancellationToken);
            async Task<GetPublishedFileDetailsResult> RunTask()
            {
                var result = await rawTask.ConfigureAwait(false);
                await addonTaskCreator.StartNew(self => self.PublishedFileDetailsCache = result.IsSucceeded ? result.Content : null).ConfigureAwait(false);
                return result;
            }
            task = RunTask();
            _getPublishedFileDetailsTask = task;
            _getPublishedFileDetailsTask.ContinueWith(_ => addonTaskCreator.StartNew(self =>
            {
                if (self._getPublishedFileDetailsTask == task)
                {
                    self._getPublishedFileDetailsTask = null;
                }
            }));
        }
        return task.WaitAsync(cancellationToken);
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
                if (!File.Exists(sourceFilePath))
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
                        File.Copy(imageCacheFilePath, Path.Join(parentPath, name + extension));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during copying the workshop image cache file for conversion: {DirectoryPath}", dirPath);
            }

            // Destroying this node frees its Id, so the local node created
            // from the save below takes over the same Id.
            await DestroyAsync().ConfigureAwait(false);

            var localAddon = (LocalVpkAddon)AddonNode.LoadSave(localSave, root, group);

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

            root.RequestSave = true;
            Log.Information("Converted workshop addon {PublishedFileId} to a local addon: {FilePath}", workshopSave.PublishedFileId, targetFilePath);
            return new(ConvertToLocalStatus.Succeeded, localAddon);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during converting the workshop addon to a local addon: {DirectoryPath}", dirPath);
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

    public Task CheckDownloadAsync(bool forceDownload = false)
    {
        this.ThrowIfInvalid();

        if (_publishedFileId.HasValue)
        {
            // NOTE: A completed task counts as no task. The completion
            // callback that clears DownloadCheckTask runs on the root's task
            // scheduler and can lag behind callers that awaited the task;
            // without this, a follow-up call (e.g. the manual download
            // right after a check) could be handed the stale finished task
            // and silently do nothing.
            if (DownloadCheckTask is null || DownloadCheckTask.IsCompleted)
            {
                var addonTaskCreator = this.GetValidTaskCreator();
                var checkTask = RunDownloadCheckTask(_publishedFileId.Value, addonTaskCreator, forceDownload);
                DownloadCheckTask = checkTask;
                checkTask.ContinueWith(_ =>
                {
                    if (DownloadCheckTask == checkTask)
                    {
                        DownloadCheckTask = null;
                    }
                }, Root.TaskScheduler);
            }
        }

        WorkshopVpkNotLoadedProblem? vpkNotLoadedProblem = null;
        if (VpkFilePath is null)
        {
            vpkNotLoadedProblem = new(this);
        }
        SetProblem(vpkNotLoadedProblem);

        return DownloadCheckTask ?? Task.CompletedTask;
    }

    protected override void OnCheck(Action<Task> taskSubmitter)
    {
        base.OnCheck(taskSubmitter);

        taskSubmitter(CheckDownloadAsync());
    }

    private async Task RunDownloadCheckTask(ulong publishedFileId, ValidTaskCreator<WorkshopVpkAddon> addonTaskCreator, bool forceDownload = false)
    {
        IDisposable blockMove = BlockMove();
        string dirPath = null!;
        string metaInfoPath = null!;
        void UpdatePaths(WorkshopVpkAddon self)
        {
            dirPath = self.FullFilePath;
            metaInfoPath = Path.Join(dirPath, MetaInfoFileName);
        }
        UpdatePaths(this);

        string imageCacheFilePath = GetImageCacheFilePath();
        var httpClient = Root.HttpClient;
        var cancellationToken = DestructionCancellationToken;
        var pfd = PublishedFileDetailsCache;
        // NOTE: Always fetch fresh details for a check. The cache is a weak
        // reference and may hold data from an earlier check, which would hide
        // workshop updates published in the meantime. If the fresh fetch
        // fails, the code below falls back to the cached details (pfd).
        Task<GetPublishedFileDetailsResult>? getPfdTask = GetPublishedFileDetailsAsync(cancellationToken);
        var downloadService = Root.DownloadService;
        bool invalid = false;
        bool invalidPublishedFileId = false;

        try
        {
            Directory.CreateDirectory(dirPath);

            // Try to read the meta info file.
            WorkshopVpkMetaInfo? metaInfo = null;
            if (File.Exists(metaInfoPath))
            {
                try
                {
                    metaInfo = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaInfoPath), s_metaInfoJsonSettings);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Exception occurred during reading meta info file: {FilePath}", metaInfoPath);
                }
            }

            CurrentVpkFileName = metaInfo?.CurrentFile;

            if (getPfdTask is not null)
            {
                invalid = await addonTaskCreator.StartNew(self => blockMove.Dispose()).ConfigureAwait(false);
                if (invalid)
                {
                    return;
                }
                var result = await getPfdTask.ConfigureAwait(false);
                invalid = await addonTaskCreator.StartNew(self =>
                {
                    blockMove = self.BlockMove();
                    UpdatePaths(self);
                }).ConfigureAwait(false);
                if (invalid)
                {
                    return;
                }

                if (result.IsSucceeded)
                {
                    pfd = result.Content;
                }
                else
                {
                    if (result.Status == GetPublishedFileDetailsResultStatus.InvalidPublishedFileId)
                    {
                        invalid = await addonTaskCreator.StartNew(self => self.SetProblem(new InvalidPublishedFileIdProblem(self, publishedFileId)))
                            .ConfigureAwait(false);
                        if (invalid)
                        {
                            return;
                        }
                        pfd = null;
                        invalidPublishedFileId = true;
                    }
                }
            }

            if (pfd is not null)
            {
                invalid = await addonTaskCreator.StartNew(self =>
                    {
                        self.InvalidateProblem<InvalidPublishedFileIdProblem>();
                        self.InvalidateProblem<AddonDetailsUnavailableProblem>();
                    })
                    .ConfigureAwait(false);
                if (invalid)
                {
                    return;
                }
            }
            else if (!invalidPublishedFileId)
            {
                // The details could not be obtained and no cached copy
                // survived, so nothing can be checked or downloaded for
                // this item. Say so instead of silently doing nothing: the
                // Steam API reports some existing items as not found (see
                // PublishedFileUtils), and those items stay in this state
                // until their details become available.
                invalid = await addonTaskCreator.StartNew(self => self.SetProblem(new AddonDetailsUnavailableProblem(self)))
                    .ConfigureAwait(false);
                if (invalid)
                {
                    return;
                }
            }

            void DeleteDownloadTempFiles(bool all)
            {
                IEnumerable<string> targetDownloadingFiles;
                var downloadingFiles = Directory.EnumerateFiles(dirPath, $"*{IDownloadService.DownloadingFileExtension}");
                if (all)
                {
                    targetDownloadingFiles = downloadingFiles;
                }
                else
                {
                    var downloadingFileList = new List<string>(downloadingFiles);
                    int latestIndex = -1;
                    long maxTicks = 0;
                    for (int i = 0, len = downloadingFileList.Count; i < len; i++)
                    {
                        long ticks = File.GetCreationTimeUtc(downloadingFileList[i]).Ticks;
                        if (latestIndex < 0 || ticks > maxTicks)
                        {
                            latestIndex = i;
                            maxTicks = ticks;
                        }
                    }
                    if (latestIndex >= 0)
                    {
                        downloadingFileList.RemoveAt(latestIndex);
                    }
                    targetDownloadingFiles = downloadingFileList;
                }

                foreach (string downloadingFile in targetDownloadingFiles)
                {
                    string downloadInfoFile = downloadingFile.Substring(0, downloadingFile.Length - IDownloadService.DownloadingFileExtension.Length) + IDownloadService.DownloadInfoFileExtension;
                    if (File.Exists(downloadingFile))
                    {
                        File.Delete(downloadingFile);
                    }
                    if (File.Exists(downloadInfoFile))
                    {
                        File.Delete(downloadInfoFile);
                    }
                }
            }

            if (pfd is not null)
            {
                invalid = await addonTaskCreator.StartNew(self =>
                {
                    if (self.RequestAutoSetName)
                    {
                        blockMove.Dispose();

                        var name = self.Parent.GetUniqueChildName(pfd.Title);
                        try
                        {
                            self.Name = name;
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, "Exception occurred during setting the name of the workshop vpk addon.");
                        }

                        blockMove = self.BlockMove();
                        UpdatePaths(self);
                    }

                    if (self.RequestApplyTagsFromWorkshop)
                    {
                        var tags = pfd.Tags;
                        if (tags is not null)
                        {
                            foreach (var tagObj in tags)
                            {
                                self.AddTag(tagObj?.Tag);
                            }
                            self.RequestApplyTagsFromWorkshop = false;
                        }
                    }
                }).ConfigureAwait(false);
                if (invalid)
                {
                    return;
                }

                byte[]? image = null;
                string imageUrl = pfd.PreviewUrl;
                try
                {
                    invalid = await addonTaskCreator.StartNew(self => blockMove.Dispose()).ConfigureAwait(false);
                    if (invalid)
                    {
                        return;
                    }
                    // NOTE: Only download the preview image when the local cache
                    // file is missing. Refetching it on every check wastes
                    // bandwidth for large libraries (DoGetImageAsync is
                    // cache-first as well).
                    if (!File.Exists(imageCacheFilePath))
                    {
                        image = await httpClient.GetByteArrayAsync(imageUrl, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Exception occurred during downloading the image: {Url}", imageUrl);
                }
                finally
                {
                    if (!invalid)
                    {
                        invalid = await addonTaskCreator.StartNew(self =>
                        {
                            blockMove = self.BlockMove();
                            UpdatePaths(self);
                        }).ConfigureAwait(false);
                    }
                }
                if (invalid)
                {
                    return;
                }
                if (image is not null)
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

                bool needDownload = false;
                bool updateAvailable = false;
                bool fileMissing = false;

                if (metaInfo is null)
                {
                    needDownload = true;
                    fileMissing = true;
                }
                else
                {
                    if (metaInfo.PublishedFileId != publishedFileId)
                    {
                        needDownload = true;
                        fileMissing = true;
                    }
                    if (metaInfo.TimeUpdated != pfd.TimeUpdated)
                    {
                        updateAvailable = true;
                        bool isAutoUpdate = false;
                        invalid = await addonTaskCreator.StartNew(self => isAutoUpdate = self.IsAutoUpdateActually).ConfigureAwait(false);
                        if (invalid)
                        {
                            return;
                        }
                        if (isAutoUpdate)
                        {
                            needDownload = true;
                        }
                    }
                    if (!File.Exists(Path.Join(dirPath, metaInfo.CurrentFile)))
                    {
                        needDownload = true;
                        fileMissing = true;
                    }
                }

                // A manual download always downloads the current version
                // when the details are available (it also repairs a corrupt
                // local file); a plain check only marks the item.
                bool shouldDownload = forceDownload || needDownload;

                if (forceDownload)
                {
                    string fileUrlHost = Uri.TryCreate(pfd.FileUrl, UriKind.Absolute, out var fileUrlUri) ? fileUrlUri.Host : "<invalid>";
                    Log.Information("Manual download for published file {PublishedFileId}: needDownload={NeedDownload}, updateAvailable={UpdateAvailable}, shouldDownload={ShouldDownload}, fileUrlHost={FileUrlHost}.", publishedFileId, needDownload, updateAvailable, shouldDownload, fileUrlHost);
                }

                if ((needDownload || updateAvailable) && !forceDownload && !Root.IsAutoDownloadOnCheck)
                {
                    // Check-only mode: report the state instead of silently
                    // downloading the whole file during a check. A missing
                    // file is labelled "download required"; an update-only
                    // item is labelled "update available". The user can
                    // download manually, or enable the auto-download-on-check
                    // setting.
                    invalid = await addonTaskCreator.StartNew(self =>
                    {
                        if (fileMissing)
                        {
                            self.SetProblem(new AddonDownloadRequiredProblem(self));
                            self.InvalidateProblem<AddonUpdateAvailableProblem>();
                        }
                        else
                        {
                            self.SetProblem(new AddonUpdateAvailableProblem(self));
                            self.InvalidateProblem<AddonDownloadRequiredProblem>();
                        }
                    }).ConfigureAwait(false);
                    if (invalid)
                    {
                        return;
                    }
                }
                else if (shouldDownload)
                {
                    string downloadFileName = $"{pfd.Title}-time_updated-{pfd.TimeUpdated}.vpk";
                    downloadFileName = FileSystemUtils.SanitizeFileName(downloadFileName);
                    if (downloadFileName == "")
                    {
                        downloadFileName = "UNNAMED.vpk";
                    }
                    downloadFileName = FileSystemUtils.GetUniqueFileName(downloadFileName, dirPath);
                    string downloadFilePath = Path.Join(dirPath, downloadFileName);
                    string url = pfd.FileUrl;

                    using (var download = downloadService.Download(url, downloadFilePath))
                    {
                        invalid = await addonTaskCreator.StartNew(self => self.DownloadItem = download).ConfigureAwait(false);
                        if (invalid)
                        {
                            return;
                        }
                        await download.WaitAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                        invalid = await addonTaskCreator.StartNew(self => self.DownloadItem = null).ConfigureAwait(false);
                        if (invalid)
                        {
                            return;
                        }
                        var status = download.Status;
                        Log.Information("Download for published file {PublishedFileId} finished with status {Status}: {FileName}", publishedFileId, status, downloadFileName);
                        if (status == DownloadStatus.Succeeded)
                        {
                            metaInfo = new WorkshopVpkMetaInfo()
                            {
                                PublishedFileId = publishedFileId,
                                TimeUpdated = pfd.TimeUpdated,
                                CurrentFile = downloadFileName
                            };
                            File.WriteAllText(metaInfoPath, JsonConvert.SerializeObject(metaInfo, s_metaInfoJsonSettings));
                            DeleteDownloadTempFiles(true);

                            invalid = await addonTaskCreator.StartNew(self =>
                            {
                                self.InvalidateProblem<AddonDownloadRequiredProblem>();
                                self.InvalidateProblem<AddonUpdateAvailableProblem>();
                            }).ConfigureAwait(false);
                            if (invalid)
                            {
                                return;
                            }

                            invalid = await addonTaskCreator.StartNew(self => self.InvalidateProblem<AddonDownloadFailedProblem>())
                                .ConfigureAwait(false);
                            if (invalid)
                            {
                                return;
                            }
                        }
                        else if (status == DownloadStatus.Failed)
                        {
                            Log.Warning(download.Exception, "Download for published file {PublishedFileId} failed: {FilePath}", publishedFileId, downloadFilePath);
                            invalid = await addonTaskCreator.StartNew(
                                self => self.SetProblem(new AddonDownloadFailedProblem(self)
                                {
                                    Url = url,
                                    FilePath = downloadFilePath,
                                    Exception = download.Exception
                                })).ConfigureAwait(false);
                            if (invalid)
                            {
                                return;
                            }
                        }
                    }
                }
                else
                {
                    DeleteDownloadTempFiles(true);

                    invalid = await addonTaskCreator.StartNew(self =>
                    {
                        self.InvalidateProblem<AddonDownloadRequiredProblem>();
                        self.InvalidateProblem<AddonUpdateAvailableProblem>();
                    }).ConfigureAwait(false);
                    if (invalid)
                    {
                        return;
                    }

                    invalid = await addonTaskCreator.StartNew(self => self.InvalidateProblem<AddonDownloadFailedProblem>())
                        .ConfigureAwait(false);
                    if (invalid)
                    {
                        return;
                    }
                }
            }

            if (metaInfo is not null)
            {
                invalid = await addonTaskCreator.StartNew(self =>
                {
                    self.CurrentVpkFileName = metaInfo.CurrentFile;
                    self.InvalidateProblem<WorkshopVpkNotLoadedProblem>();
                }).ConfigureAwait(false);
                if (invalid)
                {
                    return;
                }
            }

            DeleteDownloadTempFiles(false);
        }
        catch (OperationCanceledException) 
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during WorkshopVpkAddon.RunDownloadCheckTask.");
        }
        finally
        {
            if (!invalid)
            {
                invalid = await addonTaskCreator.StartNew(self =>
                {
                    blockMove.Dispose();
                }).ConfigureAwait(false);
            }
        }
    }

    protected override async Task<byte[]?> DoGetImageAsync(CancellationToken cancellationToken)
    {
        byte[]? image = null;
        var httpClient = Root.HttpClient;

        string imageCacheFilePath = GetImageCacheFilePath();
        try
        {
            if (File.Exists(imageCacheFilePath))
            {
                image = await File.ReadAllBytesAsync(imageCacheFilePath, cancellationToken).ConfigureAwait(false);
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
            try
            {
                image = await httpClient.GetByteArrayAsync(imageUrl, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during downloading the image: {Url}", imageUrl);
            }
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
        RequestAutoSetName = save.RequestAutoSetName;
        RequestApplyTagsFromWorkshop = save.RequestApplyTagsFromWorkshop;
    }

    private Task<GetPublishedFileDetailsResult> DoGetPublishedFileDetailsAsync(CancellationToken cancellationToken)
    {
        if (!_publishedFileId.HasValue)
        {
            return Task.FromResult(new GetPublishedFileDetailsResult(null, GetPublishedFileDetailsResultStatus.Failed));
        }
        return PublishedFileUtils.GetPublishedFileDetailsAsync(_publishedFileId.Value, Root.HttpClient, Root.SteamApiKey, cancellationToken);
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

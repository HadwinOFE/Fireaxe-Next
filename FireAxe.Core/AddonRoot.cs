using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Serilog;
using System;
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;
using ValveKeyValue;

namespace FireAxe;

public sealed partial class AddonRoot : ObservableObject, IAsyncDisposable, IAddonNodeContainer, IAddonNodeContainerInternal, ISaveable, IValidity
{
    public const string SaveFileName = ".addonroot";
    public const string VersionFileName = ".addonrootversion";
    public const string AddonRootDirectoryName = ".addonrootdir";
    public const string CacheDirectoryName = "caches";
    public const string BackupDirectoryName = "backups";

    private static readonly JsonSerializerSettings s_jsonSettings = new()
    {
        Formatting = Formatting.Indented,
        TypeNameHandling = TypeNameHandling.Auto,
        SerializationBinder = AddonRootSaveSerializationBinder.Instance,
        Converters =
        {
            new StringEnumConverter()
        }
    };

    private sealed class AddonRootSaveSerializationBinder : ISerializationBinder
    {
        internal static readonly AddonRootSaveSerializationBinder Instance = new();

        private static readonly FrozenDictionary<string, Type> s_allowedTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            [nameof(AddonRootSave)] = typeof(AddonRootSave),
            [nameof(AddonNodeSave)] = typeof(AddonNodeSave),
            [nameof(AddonGroupSave)] = typeof(AddonGroupSave),
            [nameof(VpkAddonSave)] = typeof(VpkAddonSave),
            [nameof(LocalVpkAddonSave)] = typeof(LocalVpkAddonSave),
            [nameof(WorkshopVpkAddonSave)] = typeof(WorkshopVpkAddonSave),
            [nameof(RefAddonNodeSave)] = typeof(RefAddonNodeSave),
            [nameof(AddonNodeSave) + "[]"] = typeof(AddonNodeSave[]),
        }.ToFrozenDictionary(StringComparer.Ordinal);

        private static bool IsAllowedAssembly(string? assemblyName) =>
            string.IsNullOrEmpty(assemblyName)
            || assemblyName is "FireAxe" or "FireAxe.Core" or "L4D2AddonAssistant" or "L4D2AddonAssistant.Core";

        public Type BindToType(string? assemblyName, string typeName)
        {
            if (!IsAllowedAssembly(assemblyName))
            {
                throw new JsonSerializationException($"Disallowed assembly in .addonroot: \"{assemblyName}\".");
            }
            string shortName;
            if (typeName.StartsWith("FireAxe.", StringComparison.Ordinal))
            {
                shortName = typeName["FireAxe.".Length..];
            }
            else if (typeName.StartsWith("L4D2AddonAssistant.", StringComparison.Ordinal))
            {
                shortName = typeName["L4D2AddonAssistant.".Length..];
            }
            else
            {
                throw new JsonSerializationException($"Disallowed type in .addonroot: \"{typeName}\".");
            }

            if (s_allowedTypes.TryGetValue(shortName, out var type))
            {
                return type;
            }
            throw new JsonSerializationException($"Disallowed type in .addonroot: \"{typeName}\".");
        }

        public void BindToName(Type serializedType, out string? assemblyName, out string? typeName)
        {
            assemblyName = serializedType.Assembly.GetName().Name;
            typeName = serializedType.FullName;
        }
    }

    private static readonly Regex s_backupFileNameRegex = new(@"^backup_(\d+)-(\d+)-(\d+)_(\d+)-(\d+)\.addonroot$");

    private bool _disposed = false;

    private DirectoryInfo? _directory = null;

    private string _gamePath = "";

    private readonly ObservableCollection<string> _customTags = new();
    private readonly ReadOnlyObservableCollection<string> _customTagsReadOnly;
    private readonly HashSet<string> _customTagSet = new();

    private readonly Dictionary<Guid, AddonNode> _idToNode = new();

    private readonly ConcurrentDictionary<string, AddonInfoCacheEntry> _addonInfoCache = new();
    private int _addonInfoCacheLoaded = 0;
    private volatile bool _addonInfoCacheDirty = false;

    private int _problemCount = 0;

    private Task? _checkTask = null; 
    private CancellationTokenSource? _checkVpkConflictsCts = null;
    private Task<VpkAddonConflictResult>? _checkVpkConflictsTask = null;
    private long _conflictTopologyVersion;
    private volatile bool _conflictRescanNeeded;
    private bool _disposing;

    private TaskScheduler? _taskScheduler = null;

    private IDownloadService? _downloadService = null;

    private HttpClient? _httpClient = null;

    private readonly AddonNodeContainerService _containerService;
    private readonly WorkshopDetailsBatcher _workshopDetailsBatcher;
    private readonly object _saveIoLock = new();
    private (int Length, string Sha256Hex)? _lastSavedContent;

    private static (int Length, string Sha256Hex) Fingerprint(string content)
        => (content.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(content))));

    private int _blockAutoCheck = 0;
    
    public AddonRoot()
    {
        Deletions = new(this);
        _containerService = new(this);
        _workshopDetailsBatcher = new(this);
        _customTagsReadOnly = new(_customTags);

        ((INotifyCollectionChanged)Nodes).CollectionChanged += OnCollectionChanged;
        ((INotifyCollectionChanged)_customTags).CollectionChanged += OnCustomTagsCollectionChanged;
    }

    public AddonDeletionQueue Deletions { get; }

    public event Action<IDownloadItem>? NewDownloadItem = null;

    public bool IsValid => !_disposed;

    public TaskScheduler TaskScheduler
    {
        get
        {
            return _taskScheduler ?? throw new InvalidOperationException($"{nameof(TaskScheduler)} is not set.");
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            this.ThrowIfInvalid();
            if (_taskScheduler is not null)
            {
                throw new InvalidOperationException($"{nameof(TaskScheduler)} is already set.");
            }

            _taskScheduler = value;
        }
    }

    public IDownloadService DownloadService
    {
        get
        {
            return _downloadService ?? throw new InvalidOperationException($"{nameof(DownloadService)} is not set.");
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            this.ThrowIfInvalid();

            _downloadService = value;
        }
    }

    public IProxyGenerationProvider? ProxyGenerations { get; set; }

    // Explicit client injection is retained for non-GUI callers.
    public HttpClient HttpClient
    {
        get
        {
            return _httpClient ?? throw new InvalidOperationException($"{nameof(HttpClient)} is not set.");
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            this.ThrowIfInvalid();

            _httpClient = value;
        }
    }

    internal int WrittenSaveCount { get; private set; }

    private bool _saveAllowed = true;
    public bool CanSave => IsValid && IsDirectoryPathSet && _saveAllowed;

    public bool RequestSave { get; set; } = true;

    // Set while loading a save when data had to be corrected/dropped, so the
    // original file is backed up before the next save rewrites it.
    internal bool HasLossyLoadAdjustments { get; set; } = false;

    public ReadOnlyObservableCollection<AddonNode> Nodes => _containerService.Nodes;

    public int ProblemCount
    {
        get => _problemCount;
        internal set => NotifyAndSetIfChanged(ref _problemCount, value);
    }

    public Task? CheckTask
    {
        get => _checkTask;
        private set => NotifyAndSetIfChanged(ref _checkTask, value);
    }

    public Task<VpkAddonConflictResult>? CheckVpkAddonConflictsTask
    {
        get => _checkVpkConflictsTask;
        private set => NotifyAndSetIfChanged(ref _checkVpkConflictsTask, value);
    }

    public string DirectoryPath
    {
        get => _directory?.FullName ?? throw new InvalidOperationException($"{nameof(DirectoryPath)} is not set.");
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            this.ThrowIfInvalid();
            if (_directory is not null)
            {
                throw new InvalidOperationException($"{nameof(DirectoryPath)} is already set.");
            }

            _directory = new(value);
            _directory.Create();
            RequestSave = true;

            Directory.CreateDirectory(CacheDirectoryPath);
        }
    }

    public bool IsDirectoryPathSet => _directory is not null;

    string? IAddonNodeContainer.FileSystemPath => IsDirectoryPathSet ? DirectoryPath : null;

    public string CacheDirectoryPath => Path.Join(DirectoryPath, AddonRootDirectoryName, CacheDirectoryName);

    public string BackupDirectoryPath => Path.Join(DirectoryPath, AddonRootDirectoryName, BackupDirectoryName);

    public string GamePath
    {
        get => _gamePath;
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            _gamePath = value;
        }
    }

    public ReadOnlyObservableCollection<string> CustomTags => _customTagsReadOnly;

    public bool IsAutoCheckEnabled => _blockAutoCheck == 0;

    public IAddonRootParentSettings? ParentSettings
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            InvalidateConflictTopology();
        }
    }

    public bool IsAutoEnableDependenciesOnCheck => ParentSettings?.IsAutoEnableDependenciesOnCheck ?? true;

    public bool IsAutoUpdateWorkshopItem => ParentSettings?.IsAutoUpdateWorkshopItem ?? false;

    public bool IsAutoDownloadOnCheck => ParentSettings?.IsAutoDownloadOnCheck ?? false;

    private readonly object _sourceLock = new();
    private WorkshopSourceGeneration _source = new(0, default, false, false, PublishedFileUtils.ComputeSteamApiKeyHash(""));

    public WorkshopSourceGeneration WorkshopSourceGeneration => UpdateWorkshopSourceGeneration();

    public WorkshopSourceGeneration UpdateWorkshopSourceGeneration(WorkshopMetadataSourcePriority? priority = null,
        bool? useAnonymous = null, bool? useThirdParty = null)
    {
        lock (_sourceLock)
        {
            var next = _source with
            {
                Priority = priority ?? _source.Priority,
                UseAnonymous = useAnonymous ?? _source.UseAnonymous,
                UseThirdParty = useThirdParty ?? _source.UseThirdParty,
                KeyIdentityHash = PublishedFileUtils.ComputeSteamApiKeyHash(SteamApiKey)
            };
            if (next != _source) _source = next with { GenerationId = _source.GenerationId + 1 };
            return _source;
        }
    }

    public bool UseSteamAnonymousWorkshopApi
    {
        get => WorkshopSourceGeneration.UseAnonymous;
        set => UpdateWorkshopSourceGeneration(useAnonymous: value);
    }
    public WorkshopMetadataSourcePriority WorkshopMetadataSourcePriority
    {
        get => WorkshopSourceGeneration.Priority;
        set => UpdateWorkshopSourceGeneration(priority: value);
    }
    public bool UseThirdPartyWorkshopApi
    {
        get => WorkshopSourceGeneration.UseThirdParty;
        set => UpdateWorkshopSourceGeneration(useThirdParty: value);
    }
    public ISteamAnonymousWorkshopMetadataClient? SteamAnonymousMetadataClient { get; set; }

    public WorkshopMetadataQueryOptions MetadataOptions(IProxyLease? lease)
    {
        var source = WorkshopSourceGeneration;
        return new(source.UseAnonymous, source.UseThirdParty, source.Priority, SteamAnonymousMetadataClient, lease, source);
    }

    public string SteamApiKey => ParentSettings?.SteamApiKey ?? "";

    public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings => ParentSettings?.VpkAddonConflictCheckSettings ?? VpkAddonConflictCheckSettings.Default;

    IAddonNodeContainer? IAddonNodeContainer.Parent => null;

    AddonRoot IAddonNodeContainer.Root => this;

    internal bool IsUnstable { get; set; } = false;

    public event Action<AddonNode>? DescendantNodeMoved = null;

    public event Action<AddonNode>? DescendantNodeCreated = null;

    public event Action<AddonNode>? DescendantNodeDestructionStarted = null;

    public event Action<AddonNode>? DescendantNodeDestroyed = null;

    public event Action<AddonNode>? NewNodeIdRegistered = null;

    public event Action<AddonProblem>? ProblemProduced = null;

    public event Action? Pushed = null;

    public bool TryGetNodeById(Guid id, [NotNullWhen(true)] out AddonNode? node)
    {
        this.ThrowIfInvalid();

        return _idToNode.TryGetValue(id, out node);
    }

    public bool ContainsNodeId(Guid id)
    {
        this.ThrowIfInvalid();

        return _idToNode.ContainsKey(id);
    }

    public AddonNode? TryGetNodeByName(string name)
    {
        this.ThrowIfInvalid();

        return _containerService.TryGetByName(name);
    }

    public AddonNode? TryGetNodeByPath(string path)
    {
        this.ThrowIfInvalid();

        return _containerService.TryGetByPath(path);
    }

    public string ConvertFilePathToNodePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        this.ThrowIfInvalid();

        path = Path.ChangeExtension(path, null);
        path = Path.GetRelativePath(DirectoryPath, path);
        path = FileSystemUtils.NormalizePath(path);
        return path;
    }

    public bool AddCustomTag(string? tag)
    {
        this.ThrowIfInvalid();

        if (string.IsNullOrEmpty(tag))
        {
            return false;
        }

        if (AddonTags.BuiltInTags.Contains(tag))
        {
            return false;
        }

        if (!_customTagSet.Add(tag))
        {
            return false;
        }
        _customTags.Add(tag);
        return true;
    }

    public bool RemoveCustomTag(string? tag)
    {
        this.ThrowIfInvalid();

        if (string.IsNullOrEmpty(tag))
        {
            return false;
        }

        bool result = _customTagSet.Remove(tag);
        if (result)
        {
            _customTags.Remove(tag);
        }
        return result;
    }

    public bool RemoveCustomTagCompletely(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);

        this.ThrowIfInvalid();

        if (RemoveCustomTag(tag))
        {
            foreach (var node in this.GetDescendants())
            {
                node.RemoveTag(tag);
            }
            return true;
        }
        else
        {
            return false;
        }
    }

    public void MoveCustomTag(int oldIndex, int newIndex)
    {
        this.ThrowIfInvalid();

        _customTags.Move(oldIndex, newIndex);
    }

    public void RefreshCustomTags()
    {
        this.ThrowIfInvalid();

        foreach (var node in this.GetDescendants())
        {
            foreach (var tag in node.Tags)
            {
                AddCustomTag(tag);
            }
        }
    }

    public void RenameCustomTag(string oldTag, string newTag)
    {
        ArgumentNullException.ThrowIfNull(oldTag);
        ArgumentNullException.ThrowIfNull(newTag);
        if (newTag.Length == 0)
        {
            throw new ArgumentException("empty tag string");
        }

        this.ThrowIfInvalid();

        if (oldTag == newTag)
        {
            return;
        }

        int idx = _customTags.Count;
        if (_customTagSet.Remove(oldTag))
        {
            idx = _customTags.IndexOf(oldTag);
            _customTags.RemoveAt(idx);
        }
        if (_customTagSet.Add(newTag))
        {
            _customTags.Insert(idx, newTag);
        }

        foreach (var node in this.GetDescendants())
        {
            node.RenameTag(oldTag, newTag);
        }
    }

    public string GetUniqueChildName(string name, bool ignoreFileSystem = false)
    {
        this.ThrowIfInvalid();

        return _containerService.GetUniqueChildName(name, ignoreFileSystem);
    }

    internal Task<GetPublishedFileDetailsResult> FetchWorkshopDetailsAsync(ulong publishedFileId, CancellationToken cancellationToken)
    {
        this.ThrowIfInvalid();
        return _workshopDetailsBatcher.FetchAsync(publishedFileId, cancellationToken);
    }

    public void Check()
    {
        this.ThrowIfInvalid();

        var checkStopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Capture counts now, while the tree is alive: the continuation below
        // may run after this root is disposed (app close / directory switch),
        // when GetDescendants() would report an empty tree.
        var descendants = this.GetDescendants().ToList();
        var summaryContext =
            $"nodes={descendants.Count}, vpk={descendants.OfType<VpkAddon>().Count()}, workshop={descendants.OfType<WorkshopVpkAddon>().Count()}";

        var tasks = new List<Task>();

        using (_workshopDetailsBatcher.DeferFlush())
        {
            this.CheckDescendants();
        }
        foreach (var node in this.GetDescendants())
        {
            if (node.CheckTask is { } task)
            {
                tasks.Add(task);
            }
        }

        tasks.Add(CheckVpkAddonConflictsAsync());

        var checkTask = Task.WhenAll(tasks);
        CheckTask = checkTask;
        checkTask.ContinueWith(_ =>
        {
            if (CheckTask == checkTask)
            {
                CheckTask = null;
            }

            if (checkTask.Exception is { } ex)
            {
                Log.Error(ex, "Exception occurred during checking the AddonRoot.");
            }

            PerformanceLog.Record("check-tail", checkStopwatch.ElapsedMilliseconds);
            PerformanceLog.LogSummary(summaryContext);
        }, TaskScheduler);
    }

    public Task<VpkAddonConflictResult> CheckVpkAddonConflictsAsync()
    {
        this.ThrowIfInvalid();

        if (CheckVpkAddonConflictsTask is { IsCompleted: false } task)
        {
            return task;
        }

        _checkVpkConflictsCts ??= new();
        var cancellationToken = _checkVpkConflictsCts.Token;

        // Capture and apply on the model scheduler. Only the frozen snapshot
        // goes to the background scanner.
        _conflictRescanNeeded = false;
        long scanVersion = Volatile.Read(ref _conflictTopologyVersion);
        var settings = VpkAddonConflictCheckSettings;
        var snapshot = AddonConflictUtils.CreateSnapshot(Nodes);
        var rawTask = AddonConflictUtils.ScanConflictsAsync(snapshot, settings, cancellationToken);
        var completion = new TaskCompletionSource<VpkAddonConflictResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CheckVpkAddonConflictsTask = completion.Task;
        _ = rawTask.ContinueWith(FinishScanAsync, TaskScheduler).Unwrap();
        return completion.Task;

        async Task FinishScanAsync(Task<VpkAddonConflictResult> scan)
        {
            try
            {
                VpkAddonConflictResult result;
                try
                {
                    result = await scan;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsValid || _disposing) throw new OperationCanceledException(cancellationToken);

                    // Parent settings have no change event. The GUI replaces its rule
                    // set. Ignore providers constructing a fresh set on every read.
                    var rules = VpkAddonConflictCheckSettings.IgnoringFileSet;
                    if (!ReferenceEquals(rules, settings.IgnoringFileSet)
                        && ReferenceEquals(rules, VpkAddonConflictCheckSettings.IgnoringFileSet))
                        InvalidateConflictTopology();

                    if (Volatile.Read(ref _conflictTopologyVersion) == scanVersion)
                        ApplyConflictResult(result);
                }
                finally
                {
                    if (CheckVpkAddonConflictsTask == completion.Task)
                        CheckVpkAddonConflictsTask = null;
                }

                // Coalesce all edits since the snapshot. Awaiters of this scan
                // must receive the current result, too.
                cancellationToken.ThrowIfCancellationRequested();
                if (IsValid && !_disposing && (_conflictRescanNeeded || Volatile.Read(ref _conflictTopologyVersion) != scanVersion))
                    result = await CheckVpkAddonConflictsAsync();
                completion.TrySetResult(result);
            }
            catch (OperationCanceledException ex)
            {
                completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
                Log.Error(ex, "Exception occurred during checking VPK conflicts.");
            }
        }
    }

    private void ApplyConflictResult(VpkAddonConflictResult result)
    {
        foreach (var addon in this.GetDescendants().OfType<VpkAddon>().ToArray())
        {
            if (!addon.IsValid || addon.IsConflictCheckIgnored) continue;
            addon.InvalidateProblem<VpkAddonConflictProblem>();
            addon._conflictingAddonIdsWithFiles.Clear();
            addon._conflictingFilesWithAddonIds.Clear();
        }

        foreach (var addon in result.ConflictingAddons)
        {
            if (!addon.IsValid || addon.IsConflictCheckIgnored) continue;
            addon.SetProblem(new VpkAddonConflictProblem(addon));
            foreach (var (file, addons) in result.GetConflictingFilesWithAddons(addon))
                addon._conflictingFilesWithAddonIds.Add((file, addons.Select(other => other.Id).ToArray()));
            foreach (var (other, files) in result.GetConflictingAddonsWithFiles(addon))
                addon._conflictingAddonIdsWithFiles.Add((other.Id, files));
        }
    }

    private void InvalidateConflictTopology()
    {
        Interlocked.Increment(ref _conflictTopologyVersion);
        if (CheckVpkAddonConflictsTask != null) _conflictRescanNeeded = true;
    }

    public void CancelCheckVpkConflicts()
    {
        _conflictRescanNeeded = false;
        if (_checkVpkConflictsCts is not null)
        {
            _checkVpkConflictsCts.Cancel();
            _checkVpkConflictsCts.Dispose();
            _checkVpkConflictsCts = null;
        }
        CheckVpkAddonConflictsTask = null;
    }

    private abstract class ImportItem
    {
        protected ImportItem(string filePath, AddonGroup? group)
        {
            FilePath = filePath;
            Group = group;
        }

        public string FilePath { get; }

        public AddonGroup? Group { get; }

        public abstract AddonNode Create(AddonRoot addonRoot, out string? newFilePath);
    }

    private abstract class ImportItem<T> : ImportItem where T : AddonNode
    {
        public ImportItem(string filePath, AddonGroup? group) : base(filePath, group)
        {

        }

        public sealed override AddonNode Create(AddonRoot addonRoot, out string? newFilePath)
        {
            newFilePath = null;

            var addon = AddonNode.Create<T>(addonRoot, Group);

            var name = Path.GetFileNameWithoutExtension(FilePath);
            name = addon.Parent.GetUniqueChildName(name, true);
            addon.Name = name;

            OnCreate(addon);

            var currentFilePath = addon.FullFilePath;
            if (!FileSystemUtils.IsSamePath(FilePath, currentFilePath))
            {
                FileSystemUtils.Move(FilePath, currentFilePath);
                newFilePath = currentFilePath;
            }

            return addon;
        }

        protected abstract void OnCreate(T addon);
    }

    private class LocalVpkImportItem : ImportItem<LocalVpkAddon>
    {
        public LocalVpkImportItem(string filePath, AddonGroup? group) : base(filePath, group)
        {

        }

        protected override void OnCreate(LocalVpkAddon addon)
        {
            
        }
    }

    private class WorkshopVpkImportItem : ImportItem<WorkshopVpkAddon>
    {
        public WorkshopVpkImportItem(string filePath, AddonGroup? group, ulong publishedFileId) : base(filePath, group)
        {
            PublishedFileId = publishedFileId;
        }

        public ulong PublishedFileId { get; }

        protected override void OnCreate(WorkshopVpkAddon addon)
        {
            addon.PublishedFileId = PublishedFileId;
        }
    }

    public abstract class ImportResultItem
    {
        internal ImportResultItem(AddonRoot addonRoot, string filePath, string? newFilePath)
        {
            var addonRootDirPath = addonRoot.DirectoryPath;
            RelativeFilePath = Path.GetRelativePath(addonRootDirPath, filePath);
            if (newFilePath is not null)
            {
                NewRelativeFilePath = Path.GetRelativePath(addonRootDirPath, newFilePath);
            }
        }

        public abstract bool Success { get; }

        public string RelativeFilePath { get; }

        public string? NewRelativeFilePath { get; } = null;

        public abstract AddonNode Addon { get; }

        public abstract Exception Exception { get; }
    }

    private class SuccessfulImportResultItem : ImportResultItem
    {
        internal SuccessfulImportResultItem(AddonRoot addonRoot, string filePath, string? newFilePath, AddonNode addon) : base(addonRoot, filePath, newFilePath)
        {
            Addon = addon;
        }

        public override bool Success => true;

        public override AddonNode Addon { get; }

        public override Exception Exception => throw new InvalidOperationException($"{nameof(Exception)} is not set.");
    }

    private class FailedImportResultItem : ImportResultItem
    {
        internal FailedImportResultItem(AddonRoot addonRoot, string filePath, string? newFilePath, Exception exception) : base(addonRoot, filePath, newFilePath)
        {
            Exception = exception;
        }

        public override bool Success => false;

        public override AddonNode Addon => throw new InvalidOperationException($"{nameof(Addon)} is not set.");

        public override Exception Exception { get; }
    }

    public class ImportResult
    {
        internal ImportResult(IReadOnlyList<ImportResultItem> items)
        {
            Items = items;
        }

        public IReadOnlyList<ImportResultItem> Items { get; }

        public bool HasFailure
        {
            get
            {
                foreach (var item in Items)
                {
                    if (!item.Success)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        public int SuccessCount
        {
            get
            {
                int count = 0;
                foreach (var item in Items)
                {
                    if (item.Success)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public int FailureCount
        {
            get
            {
                int count = 0;
                foreach (var item in Items)
                {
                    if (!item.Success)
                    {
                        count++;
                    }
                }
                return count;
            }
        }
    }

    public ImportResult Import(AddonGroup? group = null)
    {
        ValidateImportGroup(group);
        var plan = ImportScanner.Scan(ImportScanner.CreateSnapshot(this, group));
        return ApplyImport(plan);
    }

    // B1: scan on a background thread against a snapshot of the existing
    // tree, then apply the plan on the root TaskScheduler. The snapshot is
    // taken synchronously on the calling thread, so call this from the
    // scheduler thread (as the GUI does).
    public async Task<ImportResult> ImportAsync(AddonGroup? group = null, CancellationToken cancellationToken = default)
    {
        ValidateImportGroup(group);
        var snapshot = ImportScanner.CreateSnapshot(this, group);
        var plan = await Task.Run(() => ImportScanner.Scan(snapshot, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return await Task.Factory.StartNew(
            () => ApplyImport(plan),
            CancellationToken.None,
            TaskCreationOptions.DenyChildAttach,
            TaskScheduler).ConfigureAwait(false);
    }

    private void ValidateImportGroup(AddonGroup? group)
    {
        this.ThrowIfInvalid();

        if (group is not null)
        {
            group.ThrowIfInvalid();
            if (group.Root != this)
            {
                throw new InvalidOperationException($"different {nameof(AddonRoot)}");
            }
        }
    }

    // Applies an import plan: creates groups by relative path, creates the
    // nodes and moves files. Must run on the root TaskScheduler thread.
    internal ImportResult ApplyImport(ImportPlan plan)
    {
        this.ThrowIfInvalid();
        ValidateImportGroup(plan.BaseGroup);

        var resolvedGroups = new Dictionary<string, AddonGroup?>
        {
            [""] = plan.BaseGroup,
        };

        AddonGroup? ResolveGroup(string groupRelativePath)
        {
            if (resolvedGroups.TryGetValue(groupRelativePath, out var resolved))
            {
                return resolved;
            }

            string[] segments = groupRelativePath.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            AddonGroup? currentGroup = plan.BaseGroup;
            string currentPath = "";
            foreach (string segment in segments)
            {
                currentPath = currentPath == "" ? segment : Path.Join(currentPath, segment);
                if (resolvedGroups.TryGetValue(currentPath, out var cached))
                {
                    currentGroup = cached;
                    continue;
                }

                IAddonNodeContainer container = currentGroup is null ? this : currentGroup;
                AddonGroup? childGroup = null;
                foreach (var node in container.Nodes)
                {
                    if (node is AddonGroup candidate && candidate.Name == segment)
                    {
                        childGroup = candidate;
                        break;
                    }
                }
                if (childGroup is null)
                {
                    childGroup = AddonNode.Create<AddonGroup>(this, currentGroup);
                    childGroup.Name = segment;
                }
                resolvedGroups[currentPath] = childGroup;
                currentGroup = childGroup;
            }
            return currentGroup;
        }

        var importItems = new List<ImportItem>(plan.Items.Count);
        foreach (var planItem in plan.Items)
        {
            var group = ResolveGroup(planItem.GroupRelativePath);
            importItems.Add(planItem.Kind == ImportPlanItemKind.Workshop
                ? new WorkshopVpkImportItem(planItem.SourcePath, group, planItem.PublishedFileId!.Value)
                : new LocalVpkImportItem(planItem.SourcePath, group));
        }

        var resultItems = new ImportResultItem[importItems.Count];
        for (int i = 0, len = importItems.Count; i < len; i++)
        {
            var importItem = importItems[i];
            string? newFilePath = null;
            AddonNode addon;
            try
            {
                addon = importItem.Create(this, out newFilePath);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to import the addon file: {FilePath}", importItem.FilePath);
                resultItems[i] = new FailedImportResultItem(this, importItem.FilePath, newFilePath, ex);
                continue;
            }
            resultItems[i] = new SuccessfulImportResultItem(this, importItem.FilePath, newFilePath, addon);
        }

        return new ImportResult(resultItems);
    }

    public sealed record PushFailedItem(string AddonName, string TargetPath, string ErrorMessage);

    public class PushResult
    {
        internal PushResult(int linkedFileCount, long totalFileSize, IReadOnlyList<PushFailedItem>? failedItems = null)
        {
            LinkedFileCount = linkedFileCount;
            TotalFileSize = totalFileSize;
            FailedItems = failedItems ?? [];
        }

        public int LinkedFileCount { get; }

        public long TotalFileSize { get; }

        public IReadOnlyList<PushFailedItem> FailedItems { get; }

        public bool HasFailures => FailedItems.Count > 0;
    }

    private IEnumerable<(string Name, string Target, int Priority)> EffectivePushPlan(AutoPushCapture? capture = null)
    {
        var targets = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var addon in Nodes.SelectMany(node => node.GetAllNodesEnabledInHierarchy())
            .OrderByDescending(node => node.PriorityInHierarchy))
        {
            if (addon.IsPendingDeletion) continue;
            var source = addon is RefAddonNode reference ? reference.ActualSourceAddon : addon;
            if (source is not VpkAddon vpk || vpk.IsPendingDeletion || vpk.VpkFilePath is not string target)
            {
                if (addon is not AddonGroup) capture?.Missing.Add(source?.Id ?? addon.Id);
                continue;
            }
            // An automatic intent must retain missing targets until they can be explicitly rejected.
            if (capture == null && !File.Exists(target)) continue;
            if (!targets.Add(FileSystemUtils.GetFullAndNormalizedPath(target))) continue;
            capture?.Sources.Add(vpk.Id);
            yield return (addon.NodePath, target, addon.PriorityInHierarchy);
        }
    }

    // null means no game configured. An empty signature marks an inconsistent installation.
    public string? TryComputeInstalledGamePushPlanSignature()
    {
        var game = GamePath;
        if (!GamePathUtils.CheckValidity(game)) return null;
        try
        {
            var directory = GamePathUtils.GetAddonsPath(game);
            var links = new Dictionary<string, string>(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var name = Path.GetFileName(path);
                if (!PushRecovery.IsManaged(name)) continue;
                if (new FileInfo(path).LinkTarget is not { } target) return string.Empty;
                var full = Path.GetFullPath(target, directory);
                if (!File.Exists(full)) return string.Empty;
                links.Add(name, full);
            }

            var targets = new List<string>();
            if (PushRecovery.ReadRegular(GamePathUtils.GetAddonListPath(game)) is { } bytes)
            {
                using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(reader.ReadToEnd()));
                var list = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream).Root;
                foreach (var (name, value) in list)
                {
                    if (!PushRecovery.IsManaged(name)) continue;
                    if (!links.Remove(name, out var target)) return string.Empty;
                    if ((string)value == "1") targets.Add(target);
                    else if ((string)value != "0") return string.Empty;
                }
            }
            return links.Count == 0 ? TargetSignature(game, targets) : string.Empty;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Unable to read installed push plan at {GamePath}", game);
            return string.Empty;
        }
    }

    public string ComputeEffectivePushPlanSignature() => PlanSignature(GamePath, EffectivePushPlan());

    private static string PlanSignature(string gamePath, IEnumerable<(string Name, string Target, int Priority)> plan)
        => TargetSignature(gamePath, plan.Select(item => item.Target));

    private static string Normalize(string path)
    {
        var full = FileSystemUtils.GetFullAndNormalizedPath(path);
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    private static string TargetSignature(string gamePath, IEnumerable<string> targets)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
        writer.Write(GamePathUtils.CheckValidity(gamePath) ? Normalize(gamePath) : gamePath);
        foreach (var target in targets) writer.Write(Normalize(target));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
    }

    public PushResult Push() => Push(
        (path, target) => File.CreateSymbolicLink(path, target), FileSystemUtils.AtomicWriteAllText);

    // Snapshot the observable tree on its owning thread before starting game-directory I/O.
    public Task<(PushResult Result, string Signature)> PushAsync()
    {
        this.ThrowIfInvalid();
        var gamePath = EnsureValidGamePath();
        var plan = EffectivePushPlan().ToList();
        var signature = PlanSignature(gamePath, plan);
        return Task.Run(() => (PublishPlan(gamePath, plan,
            (path, target) => File.CreateSymbolicLink(path, target), FileSystemUtils.AtomicWriteAllText, null), signature));
    }

    internal PushResult Push(Action<string, string> createLink, Action<string, string> writeList,
        Action<string, string>? probeLink = null)
    {
        this.ThrowIfInvalid();
        return PublishPlan(EnsureValidGamePath(), EffectivePushPlan().ToList(), createLink, writeList, probeLink);
    }

    private static void ProbePushLink(string addonsPath, string? target, Action<string, string>? probeLink)
    {
        // Test the actual directory. A token or Developer Mode alone cannot prove
        // that the volume supports links or that this directory is writable.
        if (target != null)
        {
            string probe = Path.Join(addonsPath, $".fireaxe-{Guid.NewGuid():N}.tmp");
            try
            {
                if (probeLink is null) File.CreateSymbolicLink(probe, target);
                else probeLink(probe, target);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException ||
                ex is IOException && (ex.HResult & 0xffff) is 1314 or 5)
            {
                throw new PushPermissionException(ex);
            }
            // Never delete a pre-existing file on failure, or a replacement.
            if (new FileInfo(probe).LinkTarget != target)
                throw new IOException($"Unexpected link target at {probe}.");
            File.Delete(probe);
        }
    }

    private PushResult PublishPlan(string gamePath, List<(string Name, string Target, int Priority)> plan,
        Action<string, string> createLink, Action<string, string> writeList, Action<string, string>? probeLink)
    {
        using var pushLock = PushRecovery.Acquire(gamePath);
        PushRecovery.Recover(gamePath);
        return PublishPlanLocked(gamePath, plan, createLink, writeList, probeLink);
    }

    private PushResult PublishPlanLocked(string gamePath, IReadOnlyList<(string Name, string Target, int Priority)> plan,
        Action<string, string> createLink, Action<string, string> writeList, Action<string, string>? probeLink,
        AutoPushCheck? automatic = null)
    {
        string addonsPath = GamePathUtils.GetAddonsPath(gamePath);
        var failedItems = new List<PushFailedItem>();
        // Reject an inaccessible or redirected snapshot destination before staging links.
        PushRecovery.ReadRegular(PushSnapshot.FilePath(gamePath));

        // Read addonlist.txt before touching any existing symbolic links: if the user's
        // addonlist is corrupted, back it up and abort without losing custom entries.
        string addonListPath = GamePathUtils.GetAddonListPath(gamePath);
        KVObject? addonList = null;
        var kv = KVSerializer.Create(KVSerializationFormat.KeyValues1Text);
        byte[]? previous = PushRecovery.ReadRegular(addonListPath);
        using var input = new StreamReader(new MemoryStream(previous ?? []), Encoding.UTF8, true);
        string existingText = input.ReadToEnd();
        if (!string.IsNullOrWhiteSpace(existingText))
        {
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(existingText));
                addonList = kv.Deserialize(stream).Root;
            }
            catch (Exception ex) when (automatic == null)
            {
                var backupPath = FileSystemUtils.TryQuarantineFile(
                    addonListPath,
                    addonListPath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                    Path.GetFileName(addonListPath) + ".broken-*");
                Log.Error(ex, "Exception occurred during deserializing addonlist.txt; push aborted (backup: {BackupPath}).", backupPath);
                throw new AddonListCorruptedException(addonListPath, backupPath, ex);
            }
        }

        var oldLinks = new Dictionary<string, string>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFileSystemEntries(addonsPath))
        {
            string name = Path.GetFileName(path);
            if (PushRecovery.IsManaged(name) && !Directory.Exists(path) && new FileInfo(path).LinkTarget is { } target)
                oldLinks.Add(name, target);
            else if (automatic != null && PushRecovery.IsManaged(name))
                throw new AutoPushRefusedException(AutoPushRefusal.ExternalDrift);
            else
                reserved.Add(name);
        }

        var addonEntries = new Dictionary<string, (string IsEnabled, int Priority)>();
        if (addonList != null)
        {
            foreach (var (name, value) in addonList)
            {
                if (!PushRecovery.IsManaged(name) || reserved.Contains(name))
                    addonEntries[name] = ((string)value, 0);
            }
        }

        int nextId = 1;
        var links = new Dictionary<string, (string Name, string Target, int Priority)>();
        foreach (var item in plan)
        {
            string name;
            do { name = $"fireaxe_link_{nextId++:x}.vpk"; } while (!reserved.Add(name));
            links.Add(name, item);
        }

        ProbePushLink(addonsPath, plan.FirstOrDefault().Target, probeLink);
        // Use the exact bytes and links going into this transaction, under the same game lock.
        automatic?.VerifyBeforeStaging(previous, oldLinks);
        var savedAtUtc = DateTime.UtcNow;
        var transaction = PushRecovery.Start(gamePath, previous, oldLinks,
            links.ToDictionary(pair => pair.Key, pair => pair.Value.Target));
        var created = new Dictionary<string, string>();
        long totalFileSize = 0;
        try
        {
            transaction.Stage();
            foreach (var (name, item) in links)
            {
                string link = Path.Join(addonsPath, name);
                try
                {
                    createLink(link, item.Target);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Could not create symbolic link {LinkPath} -> {TargetPath}.", link, item.Target);
                    failedItems.Add(new PushFailedItem(item.Name, item.Target, ex.Message));
                    if (automatic != null || failedItems.Count == plan.Count)
                    {
                        throw;
                    }
                    continue;
                }
                created.Add(name, item.Target);
                totalFileSize += AddonNode.ScanFileSize(item.Target) ?? 0;
                addonEntries[Path.GetFileName(link)] = ("1", item.Priority);
            }

            var output = KVObject.ListCollection(addonEntries.Count);
            foreach (var (name, entry) in addonEntries.OrderByDescending(pair => pair.Value.Priority))
            {
                output.Add(name, entry.IsEnabled);
            }
            using var ms = new MemoryStream();
            kv.Serialize(ms, output, "AddonList");
            ms.Position = 0;
            using var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            transaction.Prepare(created, reader.ReadToEnd(), writeList,
                failedItems.Count == 0 ? savedAtUtc : null, previous);
            automatic?.VerifySourcePaths();
            transaction.Commit();
        }
        catch (Exception ex)
        {
            bool restored = false;
            try { restored = !transaction.Finish(); }
            catch (Exception recoveryError)
            {
                Log.Error(recoveryError, "Push rollback stopped in {GamePath}.", gamePath);
            }
            throw new PushRollbackException(restored, ex);
        }

        CompletePushTransaction(transaction, gamePath);
        return new PushResult(created.Count, totalFileSize, failedItems);
    }

    private void CompletePushTransaction(PushRecovery transaction, string gamePath)
    {
        // The atomic list replacement is the commit point. Never roll it back on cleanup failure.
        try { transaction.Finish(); }
        catch (Exception ex)
        {
            throw new PushRecoveryException(PushRecovery.JournalPath(gamePath), ex);
        }
        Interlocked.Increment(ref _pushGeneration);
        Pushed?.Invoke();
    }

    public bool BackUpIfNeed(int maxRetainedFileCount, int backupIntervalMinutes, DateTime? overrideCurrentDateTime = null)
    {
        if (maxRetainedFileCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetainedFileCount));
        }
        if (backupIntervalMinutes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(backupIntervalMinutes));
        }

        var dir = BackupDirectoryPath;
        Directory.CreateDirectory(dir);

        DateTime currentDateTime = overrideCurrentDateTime ?? DateTime.Now;

        // Find existing backup files.
        var existingItems = new List<(string Path, DateTime DateTime)>();
        foreach (var path in Directory.EnumerateFiles(dir))
        {
            var fileName = Path.GetFileName(path);
            if (TryParseBackupFileName(fileName, out var dateTime))
            {
                existingItems.Add((path, dateTime));
            }
        }

        // Sort existing items by date time, check the backup interval, and compare self to the latest backup file.
        string? content = null;
        if (existingItems.Count > 0)
        {
            existingItems.Sort((a, b) => a.DateTime.Ticks.CompareTo(b.DateTime.Ticks));

            // Ignore future items.
            while (existingItems.Count > 0 && existingItems[existingItems.Count - 1].DateTime > currentDateTime)
            {
                existingItems.RemoveAt(existingItems.Count - 1);
            }

            if (existingItems.Count > 0)
            {
                // Check the backup interval.
                var latestDateTime = existingItems[existingItems.Count - 1].DateTime;
                if (currentDateTime - latestDateTime < TimeSpan.FromMinutes(backupIntervalMinutes))
                {
                    return false;
                }

                // The backup file won't be created if it's the same as the latest one.
                content = Serialize(CreateSave());
                var latestFilePath = existingItems[existingItems.Count - 1].Path;
                var latestContent = File.ReadAllText(latestFilePath);
                if (content == latestContent)
                {
                    return false;
                }
            }
        }

        // Create the new backup atomically first, then trim overflowed older ones.
        content ??= Serialize(CreateSave());
        var backupPath = Path.Join(dir, BuildBackupFileName(currentDateTime));
        FileSystemUtils.AtomicWriteAllText(backupPath, content);

        int overflowedCount = existingItems.Count + 1 - maxRetainedFileCount;
        if (overflowedCount > 0)
        {
            for (int i = 0; i < overflowedCount && i < existingItems.Count; i++)
            {
                var path = existingItems[i].Path;
                if (FileSystemUtils.IsSamePath(path, backupPath))
                {
                    continue;
                }
                try
                {
                    if (File.Exists(path))
                    {
                        FileSystemUtils.MoveToRecycleBin(path);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Exception occurred during removing old backup file: {FilePath}", path);
                }
            }
        }
        return true;
    }

    public static string BuildBackupFileName(DateTime dateTime)
    {
        return $"backup_{dateTime.Year}-{dateTime.Month:D2}-{dateTime.Day:D2}_{dateTime.Hour:D2}-{dateTime.Minute:D2}.addonroot";
    }

    public static bool TryParseBackupFileName(string? input, out DateTime dateTime)
    {
        dateTime = default;
        if (input is null)
        {
            return false;
        }
        var match = s_backupFileNameRegex.Match(input);
        if (match.Success)
        {
            var groups = match.Groups;
            if (int.TryParse(groups[1].ValueSpan, out int year)
                && int.TryParse(groups[2].ValueSpan, out int month)
                && int.TryParse(groups[3].ValueSpan, out int day)
                && int.TryParse(groups[4].ValueSpan, out int hour)
                && int.TryParse(groups[5].ValueSpan, out int minute))
            {
                try
                {
                    dateTime = new DateTime(year, month, day, hour, minute, 0);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return false;
                }
                return true;
            }
        }
        return false;
    }

    public IEnumerable<string> EnumerateUserFileSystemEntries()
    {
        if (!IsDirectoryPathSet)
        {
            yield break;
        }
        var comparison = FileSystemUtils.PathComparison;
        var dirQueue = new Queue<(string Path, int Depth)>();
        dirQueue.Enqueue((DirectoryPath, 0));
        while (dirQueue.TryDequeue(out var current))
        {
            var entries = FileSystemUtils.ReadDirectoryEntries(current.Path);
            if (entries is null) continue;
            foreach (var entry in entries)
            {
                if (entry.Name.Equals(AddonRootDirectoryName, comparison)
                    || entry.Name.Equals(SaveFileName, comparison) || entry.Name.Equals(VersionFileName, comparison))
                    continue;
                if (entry is DirectoryInfo child)
                {
                    if (!FileSystemUtils.ShouldScanChild(child, current.Depth)) continue;
                    if (TryGetNodeByPath(ConvertFilePathToNodePath(child.FullName)) is null or AddonGroup)
                        dirQueue.Enqueue((child.FullName, current.Depth + 1));
                }
                yield return entry.FullName;
            }
        }
    }

    internal bool TryGetCachedAddonInfo(string vpkPath, out VpkAddonInfo? info)
    {
        info = null;
        try
        {
            EnsureAddonInfoCacheLoaded();
            var fileInfo = new FileInfo(vpkPath);
            if (!fileInfo.Exists)
            {
                return false;
            }
            if (_addonInfoCache.TryGetValue(vpkPath, out var entry)
                && entry.LastWriteTimeUtc == fileInfo.LastWriteTimeUtc
                && entry.Length == fileInfo.Length)
            {
                info = entry.ToInfo();
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during reading the addoninfo cache.");
        }
        return false;
    }

    internal void CacheAddonInfo(string vpkPath, VpkAddonInfo info)
    {
        try
        {
            EnsureAddonInfoCacheLoaded();
            var fileInfo = new FileInfo(vpkPath);
            if (!fileInfo.Exists)
            {
                return;
            }
            _addonInfoCache[vpkPath] = AddonInfoCacheEntry.FromInfo(fileInfo.LastWriteTimeUtc, fileInfo.Length, info);
            _addonInfoCacheDirty = true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during writing the addoninfo cache.");
        }
    }

    internal void ClearAddonInfoCacheEntry(string? vpkPath)
    {
        if (vpkPath is not null && _addonInfoCache.TryRemove(vpkPath, out _))
        {
            _addonInfoCacheDirty = true;
        }
    }

    private void EnsureAddonInfoCacheLoaded()
    {
        if (Interlocked.Exchange(ref _addonInfoCacheLoaded, 1) != 0 || !IsDirectoryPathSet)
        {
            return;
        }
        try
        {
            string path = Path.Join(CacheDirectoryPath, "addoninfo-cache.json");
            if (!File.Exists(path))
            {
                return;
            }
            var entries = JsonConvert.DeserializeObject<Dictionary<string, AddonInfoCacheEntry>>(File.ReadAllText(path));
            if (entries is null)
            {
                return;
            }
            foreach (var pair in entries)
            {
                if (pair.Value is not null)
                {
                    _addonInfoCache[pair.Key] = pair.Value;
                }
            }
        }
        catch (Exception ex)
        {
            // Corrupt cache is discarded and rebuilt from the VPK files.
            _addonInfoCache.Clear();
            Log.Warning(ex, "Exception occurred during loading the addoninfo cache; discarding it.");
        }
    }

    private void FlushAddonInfoCache()
    {
        if (!IsDirectoryPathSet)
        {
            return;
        }
        try
        {
            string rootDirPath = DirectoryPath;
            foreach (string key in _addonInfoCache.Keys.ToArray())
            {
                bool stale;
                try
                {
                    stale = !FileSystemUtils.IsPathUnderDirectory(key, rootDirPath) || !File.Exists(key);
                }
                catch
                {
                    stale = true;
                }
                if (stale && _addonInfoCache.TryRemove(key, out _))
                {
                    _addonInfoCacheDirty = true;
                }
            }
            if (!_addonInfoCacheDirty)
            {
                return;
            }
            Directory.CreateDirectory(CacheDirectoryPath);
            string path = Path.Join(CacheDirectoryPath, "addoninfo-cache.json");
            FileSystemUtils.AtomicWriteAllText(path, JsonConvert.SerializeObject(_addonInfoCache));
            _addonInfoCacheDirty = false;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Exception occurred during flushing the addoninfo cache.");
        }
    }

    private sealed class AddonInfoCacheEntry
    {
        public DateTime LastWriteTimeUtc { get; set; }
        public long Length { get; set; }
        public string? Version { get; set; }
        public string? Title { get; set; }
        public string? Author { get; set; }
        public string? Description { get; set; }

        public static AddonInfoCacheEntry FromInfo(DateTime lastWriteTimeUtc, long length, VpkAddonInfo info)
        {
            return new AddonInfoCacheEntry
            {
                LastWriteTimeUtc = lastWriteTimeUtc,
                Length = length,
                Version = info.Version,
                Title = info.Title,
                Author = info.Author,
                Description = info.Description
            };
        }

        public VpkAddonInfo ToInfo()
        {
            return new VpkAddonInfo
            {
                Version = Version,
                Title = Title,
                Author = Author,
                Description = Description
            };
        }
    }

    public void LoadFile() => LoadFile(higherVersion: false);

    public void LoadFile(bool higherVersion)
    {
        this.ThrowIfInvalid();

        // Only a missing file or a fully loaded snapshot may become writable.
        _saveAllowed = false;
        RequestSave = false;
        HasLossyLoadAdjustments = false;
        var save = LoadFileFromDirectory(DirectoryPath, out string? rawContent);
        if (save != null)
        {
            using (PerformanceLog.Measure("root-build"))
            {
                LoadSave(save);
            }
            if (higherVersion || HasLossyLoadAdjustments)
            {
                string reason = higherVersion ? "higher_version" : "lossy_load";
                if (CreatePreOverwriteBackupIfPresent(reason) is null)
                {
                    throw new SaveBackupException(BackupDirectoryPath);
                }
                rawContent = null;
            }
        }

        _lastSavedContent = rawContent == null ? null : Fingerprint(rawContent);
        RequestSave = rawContent is null;
        _saveAllowed = true;
    }

    public string? CreatePreOverwriteBackupIfPresent(string reasonTag)
    {
        ArgumentNullException.ThrowIfNull(reasonTag);

        if (!IsDirectoryPathSet)
        {
            return null;
        }
        string savePath = Path.Join(DirectoryPath, SaveFileName);
        if (!File.Exists(savePath))
        {
            return null;
        }
        var result = FileSystemUtils.TryQuarantineFile(
            savePath,
            Path.Join(BackupDirectoryPath, $"{reasonTag}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.addonroot"),
            $"{reasonTag}_*.addonroot");
        if (result is not null)
        {
            Log.Information("Backed up the existing save before it may be rewritten ({Reason}): {BackupPath}", reasonTag, result);
        }
        return result;
    }

    public void Save()
    {
        this.ThrowIfInvalid();

        SaveSnapshotCore(DirectoryPath, CreateSave(), skipIfUnchanged: false);
    }

    public Func<CancellationToken, Task>? CaptureAsyncSaveAction()
    {
        if (!CanSave)
        {
            return null;
        }

        string dirPath = DirectoryPath;
        var save = CreateSave();
        return cancellationToken => Task.Run(() => SaveSnapshotCore(dirPath, save, skipIfUnchanged: true), cancellationToken);
    }

    private void SaveSnapshotCore(string dirPath, AddonRootSave save, bool skipIfUnchanged)
    {
        lock (_saveIoLock)
        {
            if (!CanSave)
            {
                throw new InvalidOperationException("Cannot write a save that did not finish loading.");
            }
            string content = Serialize(save);
            string savePath = Path.Join(dirPath, SaveFileName);
            var fingerprint = Fingerprint(content);
            if (!(skipIfUnchanged
                && _lastSavedContent == fingerprint
                && File.Exists(savePath)))
            {
                WriteSaveContentToDirectory(dirPath, content);
                _lastSavedContent = fingerprint;
                WrittenSaveCount++;
            }
            else
            {
                EnsureVersionFileUpdated(dirPath);
            }

            FlushAddonInfoCache();
        }
    }

    public static void SaveFileToDirectory(string dirPath, AddonRootSave save)
    {
        ArgumentNullException.ThrowIfNull(dirPath);
        ArgumentNullException.ThrowIfNull(save);

        WriteSaveContentToDirectory(dirPath, Serialize(save));
    }

    private static void WriteSaveContentToDirectory(string dirPath, string content)
    {
        string path = Path.Join(dirPath, SaveFileName);
        FileSystemUtils.AtomicWriteAllText(path, content);
        EnsureVersionFileUpdated(dirPath);
    }

    private static void EnsureVersionFileUpdated(string dirPath)
    {
        string versionPath = Path.Join(dirPath, VersionFileName);
        string version = typeof(AddonRoot).Assembly.GetName().Version!.ToString(3);
        bool versionUnchanged = false;
        try
        {
            versionUnchanged = File.Exists(versionPath) && File.ReadAllText(versionPath).Trim() == version;
        }
        catch (IOException)
        {
        }
        if (!versionUnchanged)
        {
            FileSystemUtils.AtomicWriteAllText(versionPath, version);
        }
    }

    public static AddonRootSave? LoadFileFromDirectory(string dirPath)
        => LoadFileFromDirectory(dirPath, out _);

    internal static AddonRootSave? LoadFileFromDirectory(string dirPath, out string? rawContent)
    {
        ArgumentNullException.ThrowIfNull(dirPath);

        rawContent = null;
        string path = Path.Join(dirPath, SaveFileName);
        string content;
        using (PerformanceLog.Measure("root-read"))
        {
            try
            {
                content = File.ReadAllText(path);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }
        rawContent = content;
        using (PerformanceLog.Measure("root-parse"))
        {
            try
            {
                return Deserialize(content);
            }
            catch (AddonRootDeserializationException)
            {
                string backupDir = Path.Join(dirPath, AddonRootDirectoryName, BackupDirectoryName);
                FileSystemUtils.TryQuarantineFile(
                    path,
                    Path.Join(backupDir, $"broken_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.addonroot"),
                    "broken_*.addonroot");
                throw;
            }
        }
    }

    public static string Serialize(AddonRootSave save)
    {
        ArgumentNullException.ThrowIfNull(save);

        return JsonConvert.SerializeObject(save, s_jsonSettings);
    }

    public static AddonRootSave Deserialize(string str)
    {
        ArgumentNullException.ThrowIfNull(str);

        AddonRootSave? save;
        try
        {
            save = JsonConvert.DeserializeObject<AddonRootSave>(str, s_jsonSettings);
        }
        catch (Exception ex)
        {
            throw new AddonRootDeserializationException($"Exception occurred during deserializing {nameof(AddonRootSave)}.", ex);
        }
        if (save is null)
        {
            throw new AddonRootDeserializationException($"The result {nameof(AddonRootSave)} is null.");
        }
        return save;
    }

    public AddonRootSave CreateSave()
    {
        this.ThrowIfInvalid();

        var save = new AddonRootSave();
        save.Nodes = Nodes.Select(node => node.CreateSave()).ToArray();
        save.CustomTags = [.. CustomTags];
        return save;
    }

    public void LoadSave(AddonRootSave save)
    {
        ArgumentNullException.ThrowIfNull(save);

        this.ThrowIfInvalid();

        foreach (var nodeSave in save.Nodes)
        {
            AddonNode.LoadSave(nodeSave, this);
        }
        foreach (var tag in save.CustomTags)
        {
            AddCustomTag(tag);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposing = true;
            using var blockDeletion = Deletions.BlockNew();
            await Deletions.DrainAsync();
            BlockAutoCheck();

            CancelCheckVpkConflicts();

            var tasks = new List<Task>();

            if (CheckTask is { } checkTask)
            {
                tasks.Add(checkTask);
            }

            // Snapshot: DestroyAsync synchronously removes the node from Nodes,
            // so enumerating Nodes directly throws "Collection was modified".
            foreach (var node in Nodes.ToArray())
            {
                tasks.Add(node.DestroyAsync());
            }

            _workshopDetailsBatcher.Dispose();
            FlushAddonInfoCache();

            _disposed = true;
            NotifyChanged(nameof(IsValid));

            try { await TaskUtils.WhenAllIgnoreCanceled(tasks).ConfigureAwait(false); }
            finally
            {
                if (IsDirectoryPathSet) VpkArchiveCache.RemoveByDirectoryPrefix(DirectoryPath);
            }
        }
    }

    private int _batchDepth;
    public bool IsInBatchMutation => _batchDepth > 0;
    public event Action? BatchMutationStarted;
    public event Action? BatchMutationEnded;

    public IDisposable BeginBatchMutation()
    {
        var hold = BlockAutoCheck();
        if (++_batchDepth == 1) BatchMutationStarted?.Invoke();
        bool disposed = false;
        return DisposableUtils.Create(() =>
        {
            if (disposed) return;
            disposed = true;
            hold.Dispose();
            if (--_batchDepth == 0) BatchMutationEnded?.Invoke();
        });
    }

    public IDisposable BlockAutoCheck()
    {
        this.ThrowIfInvalid();

        _blockAutoCheck++;
        bool disposed = false;
        return DisposableUtils.Create(() =>
        {
            if (!disposed)
            {
                disposed = true;
                _blockAutoCheck--;
            }
        });
    }

    public void NotifyDownloadItem(IDownloadItem downloadItem)
    {
        ArgumentNullException.ThrowIfNull(downloadItem);

        this.ThrowIfInvalid();

        NewDownloadItem?.Invoke(downloadItem);
    }

    internal void RunUnstable(Action action)
    {
        ThrowIfUnstable();
        IsUnstable = true;
        try
        {
            action();
        }
        finally
        {
            IsUnstable = false;
        }
    }

    internal async Task RunUnstableAsync(Func<Task> action)
    {
        ThrowIfUnstable();
        IsUnstable = true;
        try
        {
            await action();
        }
        finally
        {
            IsUnstable = false;
        }
    }

    internal void ThrowIfUnstable()
    {
        if (IsUnstable)
        {
            throw new InvalidOperationException($"The {nameof(AddonRoot)} instance is unstable now.");
        }
    }
    
    internal void AddNode(AddonNode node)
    {
        _containerService.AddUnchecked(node);
    }

    internal void RemoveNode(AddonNode node)
    {
        _containerService.Remove(node);
    }

    void IAddonNodeContainerInternal.ThrowIfChildNewNameDisallowed(string name, AddonNode child)
    {
        _containerService.ThrowIfChildNewNameDisallowed(name, child);
    }

    void IAddonNodeContainerInternal.ChangeChildNameUnchecked(string? oldName, string newName, AddonNode child)
    {
        _containerService.ChangeChildNameUnchecked(oldName, newName, child);
    }

    void IAddonNodeContainerInternal.NotifyDescendantNodeMoved(AddonNode node)
    {
        InvalidateConflictTopology();
        DescendantNodeMoved?.Invoke(node);
    }

    internal void NotifyDescendantNodeCreated(AddonNode node)
    {
        node.PropertyChanged += OnConflictNodeChanged;
        if (node is VpkAddon vpk)
            ((INotifyCollectionChanged)vpk.ConflictIgnoringFiles).CollectionChanged += OnConflictIgnoringFilesChanged;
        InvalidateConflictTopology();
        DescendantNodeCreated?.Invoke(node);
    }

    private void OnConflictNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is AddonNode { IsValid: false } node)
        {
            node.PropertyChanged -= OnConflictNodeChanged;
            if (node is VpkAddon vpk)
                ((INotifyCollectionChanged)vpk.ConflictIgnoringFiles).CollectionChanged -= OnConflictIgnoringFilesChanged;
            InvalidateConflictTopology();
        }
        else if (e.PropertyName is nameof(AddonNode.IsEnabled) or nameof(AddonNode.IsEnabledInHierarchy)
            or nameof(AddonNode.Priority) or nameof(AddonNode.Id) or nameof(RefAddonNode.SourceAddonId)
            or nameof(VpkAddon.IsConflictCheckIgnored) or nameof(VpkAddon.VpkFilePath))
            InvalidateConflictTopology();
    }

    private void OnConflictIgnoringFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => InvalidateConflictTopology();

    internal void NotifyDescendantNodeDestructionStarted(AddonNode node)
    {
        DescendantNodeDestructionStarted?.Invoke(node);
    }

    internal void NotifyDescendantNodeDestroyed(AddonNode node)
    {
        DescendantNodeDestroyed?.Invoke(node);
    }

    internal void RegisterNodeId(Guid newId, Guid oldId, AddonNode node)
    {
        if (newId != Guid.Empty)
        {
            if (_idToNode.ContainsKey(newId))
            {
                throw new AddonNodeIdExistsException(newId, node);
            }
            _idToNode[newId] = node;
        }
        if (oldId != Guid.Empty)
        {
            _idToNode.Remove(oldId);
        }
    }

    internal void UnregisterNodeId(Guid id)
    {
        if (id == Guid.Empty)
        {
            return;
        }

        _idToNode.Remove(id);
    }

    internal void NotifyNewNodeIdRegistered(AddonNode node)
    {
        NewNodeIdRegistered?.Invoke(node);
    }

    internal void NotifyProblemProduced(AddonProblem problem)
    {
        ProblemProduced?.Invoke(problem);
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RequestSave = true;
    }

    private void OnCustomTagsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RequestSave = true;
    }

    private string EnsureValidGamePath()
    {
        if (!GamePathUtils.CheckValidity(_gamePath))
        {
            throw new InvalidGamePathException();
        }
        return _gamePath;
    }
}

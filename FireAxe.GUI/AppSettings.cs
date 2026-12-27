using Avalonia.Styling;
using FireAxe.ViewModels;
using FireAxe.Resources;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using ReactiveUI;
using Serilog;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Collections.Frozen;
using System.Reactive;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace FireAxe;

[JsonObject(MemberSerialization = MemberSerialization.OptIn)]
public sealed class AppSettings : ObservableObject, ISaveable, IDisposable
{
    public const string SettingsFileName = "Settings.json";

    public const string CustomVpkAddonConflictIgnoringFilesDirectoryName = "CustomVpkAddonConflictIgnoringFiles";

    private static readonly JsonSerializerSettings s_jsonSettings = new()
    {
        Formatting = Formatting.Indented,
        Converters =
        {
            new StringEnumConverter()
        }
    };

    private bool _disposed = false;
    private CompositeDisposable _disposables = new();

    private readonly App? _app;

    private readonly string _settingsFilePath;
    private readonly SettingsWriteQueue _writes = new();
    private string? _lastSavedContent = null;

    private AddonNodeSortMethod _addonNodeSortMethod = AddonNodeSortMethod.None;
    private bool _isAddonNodeAscendingOrder = true;
    private AddonNodeListItemViewKind _addonNodeListItemViewKind = AddonNodeListItemViewKind.MediumTile;
    private string? _lastOpenDirectory = null;
    private string? _language = null;
    private string _gamePath = "";
    private bool _ignoreHalfLife2FilesForVpkAddonConflicts = true;
    private bool _isAutoEnableDependenciesOnCheck = true;

    private bool _isAutoUpdateWorkshopItem = true;
    private bool _isWorkshopUpdatePromptEnabled = true;
    private string? _suppressedUpdateRequestVersion = null;
    private bool _isAutoDetectWorkshopItemLinkInClipboard = true;
    private bool _isThirdPartyWorkshopMetadataEnabled = false;
    private bool _isAutoRedownload = false;
    private bool _isCheckPrereleaseUpdateEnabled = false;

    // Unknown fields (e.g. written by a newer version) are round-tripped
    // instead of being dropped on the next save.
    [JsonExtensionData]
    private IDictionary<string, JToken>? AdditionalData { get; set; }

    private bool _isAutoDownloadOnCheck = false;
    private bool _isSourceBadgeVisible = true;
    private bool _isGroupCountVisible = false;
    private bool _isPushSuccessMessageVisible = true;
    private bool _isTileVirtualizationEnabled = true;
    private bool _isUiAnimationEnabled = true;
    private bool _isPropertyPanelAnimationEnabled = true;
    private readonly ProtectedSecretStore _steamApiKeySecret = new(
        "Steam API key",
        DpapiProtect,
        DpapiUnprotect,
        trimPlainText: true);
    private static ProtectedSecretStore NewProxySecret() => new("web proxy password", DpapiProtect, DpapiUnprotect);
    public ProxySettings Proxy { get; private set; } = ProxySettings.Extract(new JObject(), NewProxySecret);
    public ProxyGenerationProvider Routes { get; }
    public SteamKitAnonymousMetadataSource SteamAnonymousMetadataClient { get; } = new();

    internal WorkshopMetadataQueryOptions MetadataOptions(IProxyLease lease) =>
        new(IsSteamAnonymousWorkshopMetadataEnabled, IsThirdPartyWorkshopMetadataEnabled,
            WorkshopMetadataSourcePriority, SteamAnonymousMetadataClient, lease);

    private bool _anonymousEnabled;
    private WorkshopMetadataSourcePriority _metadataPriority;

    [JsonProperty]
    public bool IsSteamAnonymousWorkshopMetadataEnabled
    {
        get => _anonymousEnabled;
        set
        {
            if (!NotifyAndSetIfChanged(ref _anonymousEnabled, value)) return;
            if (!value) SteamAnonymousMetadataClient.RetireSessions();
            RequestSave = true;
        }
    }

    [JsonProperty]
    public WorkshopMetadataSourcePriority WorkshopMetadataSourcePriority
    {
        get => _metadataPriority;
        set { if (NotifyAndSetIfChanged(ref _metadataPriority, value)) RequestSave = true; }
    }

    private bool _isFileBackupEnabled = true;
    private int _maxRetainedBackupFileCount = 25;
    private int _fileBackupIntervalMinutes = 30;

    private FrozenSet<string>? _customVpkAddonConflictIgnoringFiles = null;
    private readonly object _customVpkAddonConflictIgnoringFilesLock = new();
    private bool _isLoadingCustomVpkAddonConflictIgnoringFiles = false;

    public AppSettings(App app) : this(app?.DocumentDirectoryPath ?? throw new ArgumentNullException(nameof(app)), app)
    {
    }

    private AppSettings(string directory, App? app)
    {
        _app = app;
        _settingsFilePath = Path.Join(directory, SettingsFileName);

        if (app != null)
        {
            app.WhenAnyValue(x => x.RequestedThemeVariant)
                .Subscribe(_ => NotifyChanged(nameof(ColorTheme)))
                .DisposeWith(_disposables);

            this.WhenAnyValue(x => x.ColorTheme)
                .Subscribe(_ => RequestSave = true);
        }

        LoadCustomVpkAddonConflictIgnoringFilesCommand = ReactiveCommand.CreateFromTask(LoadCustomVpkAddonConflictIgnoringFilesAsync);

        LoadFile();
        Routes = Proxy.Open(AppSettingsExtensions.UserAgent);
    }

    internal App HostApp => _app ?? throw new InvalidOperationException();

    public bool CanSave { get; private set; }

    public bool RequestSave { get; set; } = true;

    public string SettingsFilePath => _settingsFilePath;

    public string CustomVpkAddonConflictIgnoringFilesDirectoryPath => Path.Join(Path.GetDirectoryName(_settingsFilePath), CustomVpkAddonConflictIgnoringFilesDirectoryName);

    public IReadOnlySet<string>? CustomVpkAddonConflictIgnoringFiles
    {
        get
        {
            IReadOnlySet<string>? result = null;
            if (Monitor.TryEnter(_customVpkAddonConflictIgnoringFilesLock))
            {
                result = _customVpkAddonConflictIgnoringFiles;
                Monitor.Exit(_customVpkAddonConflictIgnoringFilesLock);
            }
            return result;
        }
    }

    public bool IsLoadingCustomVpkAddonConflictIgnoringFiles
    {
        get => _isLoadingCustomVpkAddonConflictIgnoringFiles;
        private set => NotifyAndSetIfChanged(ref _isLoadingCustomVpkAddonConflictIgnoringFiles, value);
    }

    [JsonProperty]
    public bool IsAutoCheckAppUpdateEnabled
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    } = true;

    [JsonProperty]
    public GitHubMirrorMode GitHubMirrorMode
    {
        get;
        set
        {
            if (NotifyAndSetIfChanged(ref field, Enum.IsDefined(value) ? value : GitHubMirrorMode.Official))
                RequestSave = true;
        }
    } = GitHubMirrorMode.Official;

    [JsonProperty]
    public string CustomGitHubMirrorPrefix
    {
        get;
        set
        {
            AppUpdateChannel.TryNormalizeCustomPrefix(value, out var normalized);
            if (normalized != null)
            {
                var uri = new Uri(normalized);
                if (uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.TrimEnd('.').Contains('.'))
                    normalized = null;
            }
            if (NotifyAndSetIfChanged(ref field, normalized ?? "")) RequestSave = true;
        }
    } = "";

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public HashSet<string> DismissedAnnouncementIds
    {
        get;
        private set => field = new((value ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim()), StringComparer.Ordinal);
    } = new(StringComparer.Ordinal);

    public void DismissAnnouncement(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !DismissedAnnouncementIds.Add(id.Trim())) return;
        NotifyChanged(nameof(DismissedAnnouncementIds));
        RequestSave = true;
        TrySave();
    }

    [JsonProperty]
    public bool IsCheckPrereleaseUpdateEnabled
    {
        get => _isCheckPrereleaseUpdateEnabled;
        set
        {
            if (NotifyAndSetIfChanged(ref _isCheckPrereleaseUpdateEnabled, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public AddonNodeSortMethod AddonNodeSortMethod
    {
        get => _addonNodeSortMethod;
        set
        {
            if (NotifyAndSetIfChanged(ref _addonNodeSortMethod, value))
            {
                RequestSave = true;
            }
        }
    }

    private bool _showQuickFilterBar = true;

    [JsonProperty]
    public bool ShowQuickFilterBar
    {
        get => _showQuickFilterBar;
        set
        {
            if (NotifyAndSetIfChanged(ref _showQuickFilterBar, value)) RequestSave = true;
        }
    }

    [JsonProperty]
    public bool IsAddonNodeAscendingOrder
    {
        get => _isAddonNodeAscendingOrder;
        set
        {
            if (NotifyAndSetIfChanged(ref _isAddonNodeAscendingOrder, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public AddonNodeListItemViewKind AddonNodeListItemViewKind
    {
        get => _addonNodeListItemViewKind;
        set
        {
            if (NotifyAndSetIfChanged(ref _addonNodeListItemViewKind, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public string? LastOpenDirectory
    {
        get => _lastOpenDirectory;
        set
        {
            if (value == _lastOpenDirectory)
            {
                return;
            }
            if (value != null)
            {
                if (!FileSystemUtils.IsValidPath(value) || !Path.IsPathRooted(value))
                {
                    throw new ArgumentException("The path is invalid.");
                }
            }
            _lastOpenDirectory = value;
            NotifyChanged();
            RequestSave = true;
        }
    }

    [JsonProperty]
    public string? Language
    {
        get => _language;
        set
        {
            if (value is not null && !CultureManager.SupportedCultureStrings.Contains(value))
            {
                value = null;
            }
            if (value == _language)
            {
                return;
            }

            CultureManager.Instance.SetCurrentCulture(value);
            _language = value;
            NotifyChanged();
            RequestSave = true;
        }
    }

    [JsonProperty]
    public AppColorTheme ColorTheme
    {
        get
        {
            var themeVariant = _app?.RequestedThemeVariant;
            if (ThemeVariant.Light.Equals(themeVariant))
            {
                return AppColorTheme.Light;
            }
            else if (ThemeVariant.Dark.Equals(themeVariant))
            {
                return AppColorTheme.Dark;
            }
            else
            {
                return AppColorTheme.Default;
            }
        }
        set
        {
            if (_app == null) return;
            _app.RequestedThemeVariant = value switch
            {
                AppColorTheme.Light => ThemeVariant.Light,
                AppColorTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }
    }

    // Desktop pixel coordinates, unlike the logical client size.
    [JsonProperty]
    public int? MainWindowX
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    }

    [JsonProperty]
    public int? MainWindowY
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    }

    [JsonProperty]
    public bool ShowAddonDetails
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    } = true;

    [JsonProperty]
    public double? MainWindowWidth
    {
        get;
        set
        {
            if (value is not null)
            {
                value = Math.Max(0, value.Value);
            }
            if (value == field)
            {
                return;
            }

            field = value;
            NotifyChanged();

            RequestSave = true;
        }
    } = null;

    [JsonProperty]
    public double? MainWindowHeight
    {
        get;
        set
        {
            if (value is not null)
            {
                value = Math.Max(0, value.Value);
            }
            if (value == field)
            {
                return;
            }

            field = value;
            NotifyChanged();

            RequestSave = true;
        }
    } = null;

    [JsonProperty]
    public bool IsMainWindowMaximized
    {
        get;
        set
        {
            if (NotifyAndSetIfChanged(ref field, value))
            {
                RequestSave = true;
            }
        }
    } = false;

    [JsonProperty]
    public string GamePath
    {
        get => _gamePath;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > 0)
            {
                if (!FileSystemUtils.IsValidPath(value) || !Path.IsPathRooted(value))
                {
                    throw new ArgumentException(Texts.InvalidFilePath);
                }
                value = FileSystemUtils.NormalizePath(value);
            }
            if (value == _gamePath)
            {
                return;
            }

            _gamePath = value;
            NotifyChanged();
            RequestSave = true;
        }
    }

    [JsonProperty]
    public bool IgnoreHalfLife2FilesForVpkAddonConflicts
    {
        get => _ignoreHalfLife2FilesForVpkAddonConflicts;
        set
        {
            if (NotifyAndSetIfChanged(ref _ignoreHalfLife2FilesForVpkAddonConflicts, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsAutoEnableDependenciesOnCheck
    {
        get => _isAutoEnableDependenciesOnCheck;
        set
        {
            if (NotifyAndSetIfChanged(ref _isAutoEnableDependenciesOnCheck, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsAutoUpdateWorkshopItem
    {
        get => _isAutoUpdateWorkshopItem;
        set
        {
            if (NotifyAndSetIfChanged(ref _isAutoUpdateWorkshopItem, value))
            {
                RequestSave = true;
            }
        }
    }

    // Workshop update summary prompt after the first check on opening a
    // directory and after a manual check-all (#52).
    [JsonProperty]
    public bool IsWorkshopUpdatePromptEnabled
    {
        get => _isWorkshopUpdatePromptEnabled;
        set
        {
            if (NotifyAndSetIfChanged(ref _isWorkshopUpdatePromptEnabled, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public string? SuppressedUpdateRequestVersion
    {
        get => _suppressedUpdateRequestVersion;
        set
        {
            if (NotifyAndSetIfChanged(ref _suppressedUpdateRequestVersion, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsAutoDetectWorkshopItemLinkInClipboard
    {
        get => _isAutoDetectWorkshopItemLinkInClipboard;
        set
        {
            if (NotifyAndSetIfChanged(ref _isAutoDetectWorkshopItemLinkInClipboard, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsThirdPartyWorkshopMetadataEnabled
    {
        get => _isThirdPartyWorkshopMetadataEnabled;
        set
        {
            if (NotifyAndSetIfChanged(ref _isThirdPartyWorkshopMetadataEnabled, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsAutoRedownload
    {
        get => _isAutoRedownload;
        set
        {
            if (NotifyAndSetIfChanged(ref _isAutoRedownload, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsAutoDownloadOnCheck
    {
        get => _isAutoDownloadOnCheck;
        set
        {
            if (NotifyAndSetIfChanged(ref _isAutoDownloadOnCheck, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsSourceBadgeVisible
    {
        get => _isSourceBadgeVisible;
        set
        {
            if (NotifyAndSetIfChanged(ref _isSourceBadgeVisible, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsGroupCountVisible
    {
        get => _isGroupCountVisible;
        set
        {
            if (NotifyAndSetIfChanged(ref _isGroupCountVisible, value))
            {
                RequestSave = true;
            }
        }
    }

    public const int DefaultAutoPushDelay = 2000;
    public const int MinimumAutoPushDelay = 200;
    public const int MaximumAutoPushDelay = 5000;

    public static bool IsValidAutoPushDelay(int delay) => delay is >= MinimumAutoPushDelay and <= MaximumAutoPushDelay;

    [JsonProperty]
    public bool IsAutoPushEnabled
    {
        get;
        private set => NotifyAndSetIfChanged(ref field, value);
    }

    [JsonProperty]
    public int AutoPushDebounceMilliseconds
    {
        get;
        private set => NotifyAndSetIfChanged(ref field, value);
    } = DefaultAutoPushDelay;

    private int _manualDecisions;
    public bool CanChangeAutoPushMode => _manualDecisions == 0;

    internal IDisposable HoldManualDecision()
    {
        if (_manualDecisions++ == 0) NotifyChanged(nameof(CanChangeAutoPushMode));
        return System.Reactive.Disposables.Disposable.Create(() =>
        {
            if (--_manualDecisions == 0) NotifyChanged(nameof(CanChangeAutoPushMode));
        });
    }

    public void SaveAutoPush(bool enabled, int delay)
    {
        if (!IsValidAutoPushDelay(delay)) throw new ArgumentOutOfRangeException(nameof(delay));
        if (enabled == IsAutoPushEnabled && delay == AutoPushDebounceMilliseconds) return;
        if (enabled != IsAutoPushEnabled && !CanChangeAutoPushMode)
            throw new InvalidOperationException("Finish the existing deployment decision first.");
        EnsureCanSave();
        var revision = _writes.Capture();
        var snapshot = JObject.Parse(Snapshot(Proxy));
        snapshot[nameof(IsAutoPushEnabled)] = enabled;
        snapshot[nameof(AutoPushDebounceMilliseconds)] = delay;
        var json = snapshot.ToString(Formatting.Indented);
        if (!_writes.Write(revision, () => WriteSettingsJsonCore(json, false)))
            throw new InvalidOperationException("A newer settings snapshot was already saved.");
        // Publish only after the settings queue atomically persisted both fields. Disable first.
        if (!enabled) IsAutoPushEnabled = false;
        AutoPushDebounceMilliseconds = delay;
        if (enabled) IsAutoPushEnabled = true;
    }

    private static void ValidateAutoPushSettings(JObject json)
    {
        foreach (var property in json.Properties())
        {
            if (property.Name.Equals(nameof(AutoPushDebounceMilliseconds), StringComparison.OrdinalIgnoreCase)
                && (property.Value.Type != JTokenType.Integer || !int.TryParse(property.Value.ToString(), out int delay)
                    || !IsValidAutoPushDelay(delay)))
            {
                Log.Warning("Invalid Auto Push delay. Using {DefaultDelay} ms.", DefaultAutoPushDelay);
                property.Value = DefaultAutoPushDelay;
            }
            if (property.Name.Equals(nameof(IsAutoPushEnabled), StringComparison.OrdinalIgnoreCase)
                && property.Value.Type != JTokenType.Boolean)
            {
                Log.Warning("Invalid Auto Push setting. Auto Push is disabled.");
                property.Value = false;
            }
        }
    }

    private bool _showPushPreview = true;

    [JsonProperty]
    public bool ShowPushPreview
    {
        get => _showPushPreview;
        set
        {
            if (NotifyAndSetIfChanged(ref _showPushPreview, value)) RequestSave = true;
        }
    }

    [JsonProperty]
    public bool IsPushSuccessMessageVisible
    {
        get => _isPushSuccessMessageVisible;
        set
        {
            if (NotifyAndSetIfChanged(ref _isPushSuccessMessageVisible, value))
            {
                RequestSave = true;
            }
        }
    }

    // Kill-switch for the tile view virtualizing panel; when off the tile
    // ListBox falls back to a plain WrapPanel that realizes every item.
    [JsonProperty]
    public bool IsTileVirtualizationEnabled
    {
        get => _isTileVirtualizationEnabled;
        set
        {
            if (NotifyAndSetIfChanged(ref _isTileVirtualizationEnabled, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public bool IsUiAnimationEnabled
    {
        get => _isUiAnimationEnabled;
        set
        {
            if (NotifyAndSetIfChanged(ref _isUiAnimationEnabled, value))
            {
                RequestSave = true;
            }
        }
    }

    /// <summary>
    /// Sub-toggle of <see cref="IsUiAnimationEnabled"/>: property-panel
    /// fade only. Effective only while the master switch is on.
    /// </summary>
    [JsonProperty]
    public bool IsPropertyPanelAnimationEnabled
    {
        get => _isPropertyPanelAnimationEnabled;
        set
        {
            if (NotifyAndSetIfChanged(ref _isPropertyPanelAnimationEnabled, value))
            {
                RequestSave = true;
            }
        }
    }

    public string SteamApiKey
    {
        get => _steamApiKeySecret.PlainText;
        set
        {
            var (changed, hadUndecryptable) = _steamApiKeySecret.SetPlainText(value);
            if (changed)
            {
                NotifyChanged();
            }
            if (hadUndecryptable)
            {
                NotifyChanged(nameof(HasUndecryptableSteamApiKey));
            }
            if (changed || hadUndecryptable)
            {
                RequestSave = true;
            }
        }
    }

    // True when Settings.json holds a Steam API key ciphertext that DPAPI
    // could not decrypt here (e.g. synced from another machine/user). The
    // effective key is empty until the user re-enters or clears it, and the
    // original ciphertext is preserved on save in the meantime.
    public bool HasUndecryptableSteamApiKey => _steamApiKeySecret.HasUndecryptable;

    private string _steamApiKeyVerifiedKeyHash = "";

    // Hash (never the key itself) of the key that most recently passed the
    // test in the settings window. Editing the key changes its hash, which
    // automatically un-verifies it until it is tested again.
    [JsonProperty]
    public string SteamApiKeyVerifiedKeyHash
    {
        get => _steamApiKeyVerifiedKeyHash;
        set
        {
            value ??= "";
            if (NotifyAndSetIfChanged(ref _steamApiKeyVerifiedKeyHash, value))
            {
                RequestSave = true;
            }
        }
    }

    public bool IsSteamApiKeyVerified
    {
        get
        {
            string key = _steamApiKeySecret.PlainText;
            return PublishedFileUtils.IsValidSteamApiKeyFormat(key)
                && _steamApiKeyVerifiedKeyHash.Length > 0
                && string.Equals(_steamApiKeyVerifiedKeyHash, ComputeSteamApiKeyHash(key), StringComparison.Ordinal);
        }
    }

    // The key handed to checks: empty unless the current key has passed the
    // test, so an untested or edited key never reaches the Web API.
    public string EffectiveSteamApiKey => IsSteamApiKeyVerified ? _steamApiKeySecret.PlainText : "";

    public static string ComputeSteamApiKeyHash(string key)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    // Secrets are kept in plain text in memory only. In Settings.json they are
    // stored DPAPI-protected (current user scope) behind a "dpapi:" prefix; a
    // value without the prefix is legacy plain text and is re-saved protected
    // on the next save. A ciphertext that cannot be decrypted here is kept
    // verbatim (see ProtectedSecretStore) instead of being overwritten with
    // empty by autosave.
    [JsonProperty("SteamApiKey")]
    private string SteamApiKeySerialized
    {
        get => _steamApiKeySecret.TrySerialize(out var value) ? value : throw new CryptographicException("Cannot protect Steam key.");
        set => _steamApiKeySecret.LoadSerialized(value);
    }

    private static byte[] DpapiProtect(byte[] plainBytes)
        => OperatingSystem.IsWindows() ? ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser)
            : throw new PlatformNotSupportedException();

    private static byte[] DpapiUnprotect(byte[] cipherBytes)
        => OperatingSystem.IsWindows() ? ProtectedData.Unprotect(cipherBytes, null, DataProtectionScope.CurrentUser)
            : throw new PlatformNotSupportedException();

    [JsonProperty]
    public bool IsFileBackupEnabled
    {
        get => _isFileBackupEnabled;
        set
        {
            if (NotifyAndSetIfChanged(ref _isFileBackupEnabled, value))
            {
                RequestSave = true;
            }
        }
    }

    [JsonProperty]
    public int MaxRetainedBackupFileCount
    {
        get => _maxRetainedBackupFileCount;
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException();
            }

            if (value == _maxRetainedBackupFileCount)
            {
                return;
            }

            _maxRetainedBackupFileCount = value;
            NotifyChanged();

            RequestSave = true;
        }
    }

    [JsonProperty]
    public int FileBackupIntervalMinutes
    {
        get => _fileBackupIntervalMinutes;
        set
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException();
            }

            if (value == _fileBackupIntervalMinutes)
            {
                return;
            }

            _fileBackupIntervalMinutes = value;
            NotifyChanged();

            RequestSave = true;
        }
    }

    [AllowNull]
    [JsonProperty]
    public string OpenDirectoryCustomProcessFileName
    {
        get;
        set
        {
            value ??= "";
            if (NotifyAndSetIfChanged(ref field, value))
            {
                Utils.OpenDirectoryCustomProcessFileName = value;
                RequestSave = true;
            }
        }
    } = "";

    [AllowNull]
    [JsonProperty]
    public string OpenDirectoryCustomProcessArguments
    {
        get;
        set
        {
            value ??= "";
            if (NotifyAndSetIfChanged(ref field, value))
            {
                Utils.OpenDirectoryCustomProcessArguments = value;
                RequestSave = true;
            }
        }
    } = "";

    [AllowNull]
    [JsonProperty]
    public string ShowFileCustomProcessFileName
    {
        get;
        set
        {
            value ??= "";
            if (NotifyAndSetIfChanged(ref field, value))
            {
                Utils.ShowFileCustomProcessFileName = value;
                RequestSave = true;
            }
        }
    } = "";

    [AllowNull]
    [JsonProperty]
    public string ShowFileCustomProcessArguments
    {
        get;
        set
        {
            value ??= "";
            if (NotifyAndSetIfChanged(ref field, value))
            {
                Utils.ShowFileCustomProcessArguments = value;
                RequestSave = true;
            }
        }
    } = "";

    public ReactiveCommand<RxVoid, IReadOnlySet<string>?> LoadCustomVpkAddonConflictIgnoringFilesCommand { get; }

    public IReadOnlySet<string>? WaitCustomVpkAddonConflictIgnoringFiles()
    {
        lock (_customVpkAddonConflictIgnoringFilesLock)
        {
            return _customVpkAddonConflictIgnoringFiles;
        }
    }

    private async Task<IReadOnlySet<string>?> LoadCustomVpkAddonConflictIgnoringFilesAsync()
    {
        if (IsLoadingCustomVpkAddonConflictIgnoringFiles)
        {
            return await Task.Run(WaitCustomVpkAddonConflictIgnoringFiles);
        }

        IsLoadingCustomVpkAddonConflictIgnoringFiles = true;
        try
        {
            var dirPath = CustomVpkAddonConflictIgnoringFilesDirectoryPath;

            var oldValue = CustomVpkAddonConflictIgnoringFiles;
            try
            {
                await Task.Run(() =>
                {
                    lock (_customVpkAddonConflictIgnoringFilesLock)
                    {
                        _customVpkAddonConflictIgnoringFiles = null;
                        _customVpkAddonConflictIgnoringFiles = FrozenSet.ToFrozenSet(LoadCustomVpkAddonConflictIgnoringFiles(dirPath));
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during loading custom VPK addon conflict ignoring files.");
            }
            var newValue = CustomVpkAddonConflictIgnoringFiles;
            if (oldValue != newValue)
            {
                NotifyChanged(nameof(CustomVpkAddonConflictIgnoringFiles));
            }
            return newValue;
        }
        finally
        {
            IsLoadingCustomVpkAddonConflictIgnoringFiles = false;
        }
    }

    private static IEnumerable<string> LoadCustomVpkAddonConflictIgnoringFiles(string dirPath)
    {
        if (!Directory.Exists(dirPath))
        {
            yield break;
        }
        foreach (var file in Directory.EnumerateFiles(dirPath))
        {
            if (!file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("readme.txt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using (var reader = File.OpenText(file))
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    line = line.Trim().Replace('\\', '/');
                    yield return line;
                }
            }
        }
    }

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public IReadOnlyList<string> CustomVpkConflictIgnoreRules
    {
        get;
        set
        {
            var normalized = VpkConflictIgnoreRules.Normalize(value ?? []);
            if (field.SequenceEqual(normalized)) return;
            field = Array.AsReadOnly(normalized);
            NotifyChanged();
            RequestSave = true;
        }
    } = [];

    [JsonProperty]
    public bool HasMigratedLegacyConflictIgnoreFiles { get; private set; }

    private void MigrateConflictRules()
    {
        if (!CanSave || HasMigratedLegacyConflictIgnoreFiles) return;
        try
        {
            CustomVpkConflictIgnoreRules = [.. CustomVpkConflictIgnoreRules,
                .. LoadCustomVpkAddonConflictIgnoringFiles(CustomVpkAddonConflictIgnoringFilesDirectoryPath)];
            HasMigratedLegacyConflictIgnoreFiles = true;
            RequestSave = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not import legacy conflict rules. Will retry on next load.");
        }
    }

    public void LoadFile()
    {
        CanSave = false;
        RequestSave = false;
        string rawText;
        try
        {
            rawText = File.ReadAllText(_settingsFilePath);
        }
        catch (FileNotFoundException)
        {
            if (App.InitialMigrationResult is { SettingsMigrationFailed: true } migration
                && Path.GetFullPath(_settingsFilePath).Equals(Path.Join(migration.TargetDirectoryPath, SettingsFileName),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                Log.Error("Settings migration failed. Writing is disabled until the next startup.");
                return;
            }
            CanSave = true;
            MigrateConflictRules();
            RequestSave = true;
            return;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Settings could not be read. Writing is disabled for this session.");
            return;
        }

        bool failed = false;
        bool needsSecretMigration = false;
        try
        {
            var jobj = JObject.Parse(rawText);
            ValidateAutoPushSettings(jobj);
            needsSecretMigration = IsLegacyPlainSecret(jobj["SteamApiKey"]) || IsLegacyPlainSecret(jobj["WebProxyCredentialPassword"]);

            Proxy = ProxySettings.Extract(jobj, NewProxySecret);
            var populateSettings = new JsonSerializerSettings
            {
                Formatting = s_jsonSettings.Formatting,
                Converters = s_jsonSettings.Converters,
                Error = (_, args) =>
                {
                    failed = true;
                    Log.Error("Error populating AppSettings member {Member}", args.ErrorContext.Member);
                    args.ErrorContext.Handled = true;
                }
            };
            JsonConvert.PopulateObject(jobj.ToString(Formatting.None), this, populateSettings);
            if (IsThirdPartyWorkshopMetadataEnabled && !jobj.ContainsKey(nameof(WorkshopMetadataSourcePriority)))
                _metadataPriority = WorkshopMetadataSourcePriority.ThirdPartyFirst;
        }
        catch (Exception ex)
        {
            failed = true;
            Log.Error("Could not load settings ({ErrorType})", ex.GetType().Name);
        }

        if (failed)
        {
            IsAutoPushEnabled = false;
            // Keep the original (it may hold salvageable ciphertext/unknown fields) before the
            // first autosave rewrites it.
            var backup = FileSystemUtils.TryQuarantineFile(
                _settingsFilePath,
                _settingsFilePath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                SettingsFileName + ".broken-*");
            if (backup is null)
            {
                Log.Error("Settings backup failed. Writing is disabled for this session.");
                RequestSave = false;
                return;
            }
            Log.Warning("The settings file was damaged or partly invalid; a copy was kept at {BackupPath}.", backup);
            RequestSave = true;
        }
        else
        {
            _lastSavedContent = needsSecretMigration ? null : rawText;
            RequestSave = needsSecretMigration;
        }
        CanSave = true;
        MigrateConflictRules();
    }

    private static bool IsLegacyPlainSecret(JToken? token)
        => token is JValue { Type: JTokenType.String } value
            && ProtectedSecretStore.IsLegacyPlainSecret(value.Value as string);

    private string Snapshot(ProxySettings proxy)
    {
        var json = JObject.FromObject(this, JsonSerializer.Create(s_jsonSettings));
        proxy.WriteTo(json);
        return json.ToString(Formatting.Indented);
    }

    // Like Save and CaptureAsyncSaveAction, capture on the UI thread. A stale
    // background snapshot cannot overwrite this commit, even if dispatched later.
    public void SaveWorkshopMetadata(bool anonymous, bool thirdParty, WorkshopMetadataSourcePriority priority)
    {
        EnsureCanSave();
        var revision = _writes.Capture();
        var snapshot = JObject.Parse(Snapshot(Proxy));
        snapshot[nameof(IsSteamAnonymousWorkshopMetadataEnabled)] = anonymous;
        snapshot[nameof(IsThirdPartyWorkshopMetadataEnabled)] = thirdParty;
        snapshot[nameof(WorkshopMetadataSourcePriority)] = JToken.FromObject(priority, JsonSerializer.Create(s_jsonSettings));
        var json = snapshot.ToString(Formatting.Indented);
        if (!_writes.Write(revision, () => WriteSettingsJsonCore(json, false)))
            throw new InvalidOperationException("A newer settings snapshot was already saved.");
        WorkshopMetadataSourcePriority = priority;
        IsThirdPartyWorkshopMetadataEnabled = thirdParty;
        IsSteamAnonymousWorkshopMetadataEnabled = anonymous;
    }

    public void SaveProxy(ProxySettings next)
    {
        EnsureCanSave();
        var revision = _writes.Capture();
        var json = Snapshot(next);
        if (!_writes.Write(revision, () => next.Publish(Routes, () => WriteSettingsJsonCore(json, false))))
            throw new InvalidOperationException("A newer settings snapshot was already saved.");
        Proxy = next;
    }

    public void Save()
    {
        EnsureCanSave();
        var revision = _writes.Capture();
        string json = Snapshot(Proxy);
        _writes.Write(revision, () => WriteSettingsJsonCore(json, false));
    }

    public Func<CancellationToken, Task>? CaptureAsyncSaveAction()
    {
        if (_disposed || !CanSave) return null;
        long revision = _writes.Capture();
        string json = Snapshot(Proxy);
        return token => Task.Run(() => _writes.Write(revision, () => WriteSettingsJsonCore(json, true)), token);
    }

    private void EnsureCanSave()
    {
        if (!CanSave)
        {
            throw new InvalidOperationException("Settings are protected after a read or backup failure.");
        }
    }

    private void WriteSettingsJsonCore(string json, bool skipIfUnchanged)
    {
        EnsureCanSave();
        if (skipIfUnchanged
            && _lastSavedContent is not null
            && string.Equals(json, _lastSavedContent, StringComparison.Ordinal)
            && File.Exists(_settingsFilePath))
        {
            return;
        }
        FileSystemUtils.AtomicWriteAllText(_settingsFilePath, json);
        _lastSavedContent = json;
    }

    public bool TrySave()
    {
        if (!CanSave)
        {
            return false;
        }
        try
        {
            Save();
            RequestSave = false;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during AppSettings.TrySave.");
            RequestSave = true;
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        SteamAnonymousMetadataClient.Dispose();
        Routes.Dispose();
        _disposables.Dispose();
    }
}

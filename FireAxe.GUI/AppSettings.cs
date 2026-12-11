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

    private readonly App _app;

    private readonly string _settingsFilePath;
    private readonly object _saveIoLock = new();
    private string? _lastSavedContent = null;

    private AddonNodeSortMethod _addonNodeSortMethod = AddonNodeSortMethod.None;
    private bool _isAddonNodeAscendingOrder = true;
    private AddonNodeListItemViewKind _addonNodeListItemViewKind = AddonNodeListItemViewKind.MediumTile;
    private string? _lastOpenDirectory = null;
    private string? _language = null;
    private string _gamePath = "";
    private bool _ignoreHalfLife2FilesForVpkAddonConflicts = true;
    private bool _isAutoUpdateWorkshopItem = true;
    private bool _isWorkshopUpdatePromptEnabled = true;
    private string? _suppressedUpdateRequestVersion = null;
    private bool _isAutoDetectWorkshopItemLinkInClipboard = true;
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
    private string _steamApiKey = "";
    // Serialized (DPAPI) secret that could not be decrypted on this machine/user.
    // Kept verbatim so autosave never overwrites it with empty; cleared only when
    // the user explicitly replaces or clears the secret.
    private string? _undecryptableSteamApiKeySerialized = null;
    private string _webProxyCredentialPassword = "";
    private string? _undecryptableWebProxyCredentialPasswordSerialized = null;
    private Uri? _webProxyUri = null;
    private string _initialWebProxyAddress = "";
    private string _initialWebProxyCredentialUserName = "";
    private string _initialWebProxyCredentialPassword = "";
    private string? _initialUndecryptableWebProxyPassword = null;
    private bool _isFileBackupEnabled = true;
    private int _maxRetainedBackupFileCount = 25;
    private int _fileBackupIntervalMinutes = 30;

    private FrozenSet<string>? _customVpkAddonConflictIgnoringFiles = null;
    private readonly object _customVpkAddonConflictIgnoringFilesLock = new();
    private bool _isLoadingCustomVpkAddonConflictIgnoringFiles = false;

    public AppSettings(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _app = app;

        _settingsFilePath = Path.Join(app.DocumentDirectoryPath, SettingsFileName);

        _app.WhenAnyValue(x => x.RequestedThemeVariant)
            .Subscribe(_ => NotifyChanged(nameof(ColorTheme)))
            .DisposeWith(_disposables);

        this.WhenAnyValue(x => x.ColorTheme)
            .Subscribe(_ => RequestSave = true);

        LoadCustomVpkAddonConflictIgnoringFilesCommand = ReactiveCommand.CreateFromTask(LoadCustomVpkAddonConflictIgnoringFilesAsync);

        LoadFile();
        CaptureInitialWebProxySnapshot();
        LoadCustomVpkAddonConflictIgnoringFilesCommand.Execute().Subscribe();
    }

    internal App HostApp => _app;

    private void CaptureInitialWebProxySnapshot()
    {
        _initialWebProxyAddress = WebProxyAddress;
        _initialWebProxyCredentialUserName = WebProxyCredentialUserName;
        _initialWebProxyCredentialPassword = _webProxyCredentialPassword;
        _initialUndecryptableWebProxyPassword = _undecryptableWebProxyCredentialPasswordSerialized;
    }

    public bool IsWebProxyRestartRequired =>
        WebProxyAddress != _initialWebProxyAddress
        || WebProxyCredentialUserName != _initialWebProxyCredentialUserName
        || _webProxyCredentialPassword != _initialWebProxyCredentialPassword
        || _undecryptableWebProxyCredentialPasswordSerialized != _initialUndecryptableWebProxyPassword;

    public bool RequestSave { get; set; } = true;

    public string SettingsFilePath => _settingsFilePath;

    public string CustomVpkAddonConflictIgnoringFilesDirectoryPath => Path.Join(_app.DocumentDirectoryPath, CustomVpkAddonConflictIgnoringFilesDirectoryName);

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
            var themeVariant = _app.RequestedThemeVariant;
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
            _app.RequestedThemeVariant = value switch
            {
                AppColorTheme.Light => ThemeVariant.Light,
                AppColorTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }
    }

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
                NotifyChanged(nameof(IsWebProxyRestartRequired));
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
        get => _steamApiKey;
        set
        {
            value = (value ?? "").Trim();
            // Explicitly setting (replacing or clearing) the key is the only
            // thing that drops a preserved undecryptable ciphertext.
            bool hadUndecryptable = _undecryptableSteamApiKeySerialized is not null;
            _undecryptableSteamApiKeySerialized = null;
            bool changed = NotifyAndSetIfChanged(ref _steamApiKey, value);
            if (hadUndecryptable)
            {
                NotifyChanged(nameof(HasUndecryptableSteamApiKey));
            }
            if (changed || hadUndecryptable)
            {
                NotifyChanged(nameof(IsWebProxyRestartRequired));
                RequestSave = true;
            }
        }
    }

    // True when Settings.json holds a Steam API key ciphertext that DPAPI
    // could not decrypt here (e.g. synced from another machine/user). The
    // effective key is empty until the user re-enters or clears it, and the
    // original ciphertext is preserved on save in the meantime.
    public bool HasUndecryptableSteamApiKey => _undecryptableSteamApiKeySerialized is not null;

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
        => PublishedFileUtils.IsValidSteamApiKeyFormat(_steamApiKey)
           && _steamApiKeyVerifiedKeyHash.Length > 0
           && string.Equals(_steamApiKeyVerifiedKeyHash, ComputeSteamApiKeyHash(_steamApiKey), StringComparison.Ordinal);

    // The key handed to checks: empty unless the current key has passed the
    // test, so an untested or edited key never reaches the Web API.
    public string EffectiveSteamApiKey => IsSteamApiKeyVerified ? _steamApiKey : "";

    public static string ComputeSteamApiKeyHash(string key)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    // Secrets are kept in plain text in memory only. In Settings.json they are
    // stored DPAPI-protected (current user scope) behind a "dpapi:" prefix; a
    // value without the prefix is legacy plain text and is re-saved protected
    // on the next save. A ciphertext that cannot be decrypted here is kept
    // verbatim (see _undecryptableSteamApiKeySerialized) instead of being
    // overwritten with empty by autosave.
    [JsonProperty("SteamApiKey")]
    private string SteamApiKeySerialized
    {
        get => SerializeSecret(_steamApiKey, _undecryptableSteamApiKeySerialized, "Steam API key");
        set => (_steamApiKey, _undecryptableSteamApiKeySerialized) =
            UnprotectSecret(value, "Steam API key", trimPlainText: true);
    }

    private const string ProtectedSecretPrefix = "dpapi:";

    private static string SerializeSecret(string plainText, string? undecryptableSerialized, string description)
    {
        if (plainText.Length == 0)
        {
            return undecryptableSerialized ?? "";
        }
        // If protecting fails, keep any preserved ciphertext rather than
        // writing empty over it.
        return ProtectSecret(plainText, description) ?? undecryptableSerialized ?? "";
    }

    private static string? ProtectSecret(string plainText, string description)
    {
        try
        {
            byte[] protectedBytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plainText), null, DataProtectionScope.CurrentUser);
            return ProtectedSecretPrefix + Convert.ToBase64String(protectedBytes);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to protect the {Description}; it will not be saved.", description);
            return null;
        }
    }

    private static (string PlainText, string? UndecryptableSerialized) UnprotectSecret(
        string? value, string description, bool trimPlainText)
    {
        if (string.IsNullOrEmpty(value))
        {
            return ("", null);
        }

        if (!value.StartsWith(ProtectedSecretPrefix, StringComparison.Ordinal))
        {
            // Legacy plain text value; the next save stores it protected.
            return (trimPlainText ? value.Trim() : value, null);
        }

        try
        {
            byte[] plainBytes = ProtectedData.Unprotect(
                Convert.FromBase64String(value[ProtectedSecretPrefix.Length..]),
                null, DataProtectionScope.CurrentUser);
            string plainText = Encoding.UTF8.GetString(plainBytes);
            return (trimPlainText ? plainText.Trim() : plainText, null);
        }
        catch (Exception ex)
        {
            // Preserve the original ciphertext: it may still decrypt on the
            // machine/user it came from, and autosave must not destroy it.
            Log.Error(ex, "Failed to unprotect the {Description}; keeping the stored value unchanged and treating it as not set.", description);
            return ("", value);
        }
    }

    [AllowNull]
    [JsonProperty]
    public string WebProxyAddress
    {
        get => _webProxyUri?.OriginalString ?? "";
        set
        {
            value ??= "";
            if (value == WebProxyAddress)
            {
                return;
            }

            Uri? uri = null;
            if (value.Length > 0)
            {
                try
                {
                    uri = new Uri(value);
                }
                catch (UriFormatException)
                {
                    throw new ArgumentException(Texts.InvalidUri);
                }
            }

            _webProxyUri = uri;
            NotifyChanged();
            NotifyChanged(nameof(IsWebProxyRestartRequired));

            RequestSave = true;
        }
    }

    [AllowNull]
    [JsonProperty]
    public string WebProxyCredentialUserName
    {
        get;
        set
        {
            value ??= "";
            if (NotifyAndSetIfChanged(ref field, value))
            {
                NotifyChanged(nameof(IsWebProxyRestartRequired));
                RequestSave = true;
            }
        }
    } = "";

    [AllowNull]
    public string WebProxyCredentialPassword
    {
        get => _webProxyCredentialPassword;
        set
        {
            value ??= "";
            bool hadUndecryptable = _undecryptableWebProxyCredentialPasswordSerialized is not null;
            _undecryptableWebProxyCredentialPasswordSerialized = null;
            bool changed = NotifyAndSetIfChanged(ref _webProxyCredentialPassword, value);
            if (hadUndecryptable)
            {
                NotifyChanged(nameof(HasUndecryptableWebProxyCredentialPassword));
            }
            if (changed || hadUndecryptable)
            {
                NotifyChanged(nameof(IsWebProxyRestartRequired));
                RequestSave = true;
            }
        }
    }

    // Same preservation contract as HasUndecryptableSteamApiKey, for the
    // web proxy password.
    public bool HasUndecryptableWebProxyCredentialPassword
        => _undecryptableWebProxyCredentialPasswordSerialized is not null;

    [JsonProperty("WebProxyCredentialPassword")]
    private string WebProxyCredentialPasswordSerialized
    {
        get => SerializeSecret(_webProxyCredentialPassword, _undecryptableWebProxyCredentialPasswordSerialized, "web proxy password");
        set => (_webProxyCredentialPassword, _undecryptableWebProxyCredentialPasswordSerialized) =
            UnprotectSecret(value, "web proxy password", trimPlainText: false);
    }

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
            if (!file.EndsWith(".txt"))
            {
                continue;
            }
            var fileName = Path.GetFileName(file);
            if (fileName == "readme.txt")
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

    public void LoadFile()
    {
        if (!File.Exists(_settingsFilePath))
        {
            return;
        }

        string rawText;
        try
        {
            rawText = File.ReadAllText(_settingsFilePath);
        }
        catch (Exception ex)
        {
            // Unreadable (locked/permissions): never let autosave overwrite it with defaults.
            Log.Error(ex, "Exception occurred during reading the settings file; autosave is suppressed until a setting changes.");
            RequestSave = false;
            return;
        }

        bool failed = false;
        bool needsSecretMigration = false;
        try
        {
            var jobj = JObject.Parse(rawText);
            needsSecretMigration = IsLegacyPlainSecret(jobj["SteamApiKey"]) || IsLegacyPlainSecret(jobj["WebProxyCredentialPassword"]);

            var populateSettings = new JsonSerializerSettings
            {
                Formatting = s_jsonSettings.Formatting,
                Converters = s_jsonSettings.Converters,
                Error = (_, args) =>
                {
                    failed = true;
                    Log.Error(args.ErrorContext.Error, "Error populating AppSettings member {Member}", args.ErrorContext.Member);
                    args.ErrorContext.Handled = true;
                }
            };
            JsonConvert.PopulateObject(rawText, this, populateSettings);
        }
        catch (Exception ex)
        {
            failed = true;
            Log.Error(ex, "Exception occurred during AppSettings.LoadFile.");
        }

        if (failed)
        {
            // Keep the original (it may hold salvageable ciphertext/unknown fields) before the
            // first autosave rewrites it.
            var backup = FileSystemUtils.TryQuarantineFile(
                _settingsFilePath,
                _settingsFilePath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                SettingsFileName + ".broken-*");
            Log.Warning("The settings file was damaged or partly invalid; a copy was kept at {BackupPath}.", backup);
            RequestSave = true;
        }
        else
        {
            _lastSavedContent = needsSecretMigration ? null : rawText;
            RequestSave = needsSecretMigration;
        }
    }

    private static bool IsLegacyPlainSecret(JToken? token)
    {
        return token is JValue { Type: JTokenType.String } value
            && value.Value is string text
            && text.Length > 0
            && !text.StartsWith(ProtectedSecretPrefix, StringComparison.Ordinal);
    }

    public void Save()
    {
        // Throws on failure so SaveManager keeps RequestSave set and retries.
        string json = JsonConvert.SerializeObject(this, s_jsonSettings);
        WriteSettingsJsonCore(json, skipIfUnchanged: false);
    }

    public Func<CancellationToken, Task>? CaptureAsyncSaveAction()
    {
        if (_disposed)
        {
            return null;
        }
        string json = JsonConvert.SerializeObject(this, s_jsonSettings);
        return cancellationToken => Task.Run(() => WriteSettingsJsonCore(json, skipIfUnchanged: true), cancellationToken);
    }

    private void WriteSettingsJsonCore(string json, bool skipIfUnchanged)
    {
        lock (_saveIoLock)
        {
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
    }

    public bool TrySave()
    {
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

        _disposables.Dispose();
    }
}

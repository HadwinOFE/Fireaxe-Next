using FireAxe.ViewModels;
using FireAxe.AwAUIApp.Platform;
using FireAxe.Resources;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Serilog;
using System.Security.Cryptography;
using System.Text;

namespace FireAxe;

internal enum AppRendererMode
{
    Software = 0,
    Hardware = 1
}

[JsonObject(MemberSerialization.OptIn)]
internal sealed class AppSettings : ObservableObject, IAddonRootParentSettings, ISaveable, IDisposable
{
    public const string SettingsFileName = "Settings.json";
    private readonly SettingsWriteQueue _writes = new();
    private static readonly JsonSerializerSettings s_jsonSettings = new()
    {
        Formatting = Formatting.Indented, Converters = { new StringEnumConverter() }
    };
    private bool _disposed;
    private readonly string _settingsFilePath;
    private string? _lastSavedContent;
    [JsonExtensionData] private IDictionary<string, JToken>? AdditionalData { get; set; }

    public const string CustomVpkAddonConflictIgnoringFilesDirectoryName = "CustomVpkAddonConflictIgnoringFiles";
    public string CustomVpkAddonConflictIgnoringFilesDirectoryPath =>
        Path.Join(Path.GetDirectoryName(_settingsFilePath), CustomVpkAddonConflictIgnoringFilesDirectoryName);
    internal bool IsSandbox { get; }

    internal AppSettings(string directory, IAppProfilePaths? profile)
        : this(profile ?? new ProductionProfilePaths(directory)) { }

    public AppSettings(IAppProfilePaths profile)
    {
        IsSandbox = profile.IsSandbox;
        Directory.CreateDirectory(profile.SettingsDirectory);
        _settingsFilePath = Path.Join(profile.SettingsDirectory, SettingsFileName);
        if (IsSandbox) SandboxProfilePaths.RejectLink(profile.SettingsDirectory);
        if (IsSandbox && File.Exists(_settingsFilePath)) SandboxProfilePaths.RejectLink(_settingsFilePath);
        IgnoreHalfLife2FilesForVpkAddonConflicts = true;
        LoadFile();
        MigrateConflictRules();
        Routes = Proxy.Open(AppSettingsExtensions.UserAgent);
    }

    public bool CanSave { get; private set; }
    public bool RequestSave { get => CanSave && field; set; }
    public string SettingsFilePath => _settingsFilePath;
    string IAddonRootParentSettings.SteamApiKey => EffectiveSteamApiKey;
    public VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings { get; private set; } = new();

    [JsonProperty] public string Language { get; set; } = "zh-Hans";
    [JsonProperty] public AppColorTheme ColorTheme { get; set; } = AppColorTheme.Dark;
    [JsonProperty]
    public AppRendererMode RendererMode
    {
        get;
        set
        {
            if (NotifyAndSetIfChanged(ref field, Enum.IsDefined(value) ? value : AppRendererMode.Software))
                RequestSave = true;
        }
    } = AppRendererMode.Software;

    [JsonProperty] public string GamePath { get; set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; } } = "";
    [JsonProperty] public bool IsStartupAnnouncementEnabled { get; set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; } } = true;
    [JsonProperty] public bool IsAutoEnableDependenciesOnCheck { get; set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; } } = true;
    [JsonProperty] public bool IsSourceBadgeVisible { get; set; } = true;
    [JsonProperty] public bool IsGroupCountVisible { get; set; }
    [JsonProperty]
    public AddonNodeSortMethod AddonNodeSortMethod
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    } = AddonNodeSortMethod.None;

    [JsonProperty]
    public bool IsAddonNodeAscendingOrder
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    } = true;

    [JsonProperty]
    public AddonNodeListItemViewKind AddonNodeListItemViewKind
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    } = AddonNodeListItemViewKind.MediumTile;

    [JsonProperty]
    public bool ShowQuickFilterBar
    {
        get;
        set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; }
    } = true;

    private string? _lastOpenDirectory;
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

    [JsonProperty] public double? DetailsPanelWidth { get; set; }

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

    [JsonProperty] public bool IsTileVirtualizationEnabled { get; set; } = true;
    [JsonProperty] public bool IsUiAnimationEnabled { get; set; } = true;
    [JsonProperty] public bool IsPropertyPanelAnimationEnabled { get; set; } = true;
    [JsonProperty] public bool ShowPushPreview { get; set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; } } = true;
    [JsonProperty] public bool IsPushSuccessMessageVisible { get; set; } = true;
    [JsonProperty] public bool IsAutoUpdateWorkshopItem { get; set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; } } = true;
    [JsonProperty] public bool IsWorkshopUpdatePromptEnabled { get; set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; } } = true;
    [JsonProperty] public bool IsAutoDetectWorkshopItemLinkInClipboard { get; set { if (NotifyAndSetIfChanged(ref field, value)) RequestSave = true; } } = true;
    [JsonProperty] public bool IsThirdPartyWorkshopMetadataEnabled { get; set; }
    [JsonProperty] public bool IsAutoRedownload { get; set; }
    [JsonProperty] public bool IsAutoDownloadOnCheck { get; set; }
    [JsonProperty] public string? SuppressedUpdateRequestVersion { get; set; }
    [JsonProperty] public bool IsCheckPrereleaseUpdateEnabled { get; set; }
    [JsonProperty]
    public bool IgnoreHalfLife2FilesForVpkAddonConflicts
    {
        get;
        set
        {
            if (!NotifyAndSetIfChanged(ref field, value)) return;
            UpdateConflictRules();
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
            UpdateConflictRules();
            NotifyChanged();
        }
    } = [];

    [JsonProperty] public bool HasMigratedLegacyConflictIgnoreFiles { get; private set; }

    private void UpdateConflictRules()
    {
        bool hl2 = IgnoreHalfLife2FilesForVpkAddonConflicts;
        VpkAddonConflictCheckSettings = new()
        {
            IgnoringFileSet = new VpkConflictIgnoreRules(CustomVpkConflictIgnoreRules,
                new VpkAddonConflictIgnoringFileSet([], [() => hl2 ? CommonVpkAddonConflictIgnoringFiles.HalfLife2 : null]))
        };
        RequestSave = true;
        NotifyChanged(nameof(VpkAddonConflictCheckSettings));
    }

    private void MigrateConflictRules()
    {
        if (!CanSave || HasMigratedLegacyConflictIgnoreFiles) return;
        try
        {
            string dir = CustomVpkAddonConflictIgnoringFilesDirectoryPath;
            if (Directory.Exists(dir))
            {
                if (IsSandbox) SandboxProfilePaths.RejectLink(dir);
                var files = Directory.EnumerateFiles(dir).Where(f =>
                    f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                    && !Path.GetFileName(f).Equals("readme.txt", StringComparison.OrdinalIgnoreCase));
                CustomVpkConflictIgnoreRules = [.. CustomVpkConflictIgnoreRules,
                    .. files.SelectMany(f => File.ReadLines(IsSandbox ? SandboxProfilePaths.CheckImportPath(dir, f) : f))];
            }
            HasMigratedLegacyConflictIgnoreFiles = true;
            RequestSave = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not migrate legacy conflict rules");
        }
    }
    [JsonProperty] public bool IsFileBackupEnabled { get; set; } = true;
    [JsonProperty] public int MaxRetainedBackupFileCount { get; set => field = value > 0 ? value : throw new ArgumentOutOfRangeException(); } = 25;
    [JsonProperty] public int FileBackupIntervalMinutes { get; set => field = value > 0 ? value : throw new ArgumentOutOfRangeException(); } = 30;
    [JsonProperty] public string OpenDirectoryCustomProcessFileName { get; set; } = "";
    [JsonProperty] public string OpenDirectoryCustomProcessArguments { get; set; } = "";
    [JsonProperty] public string ShowFileCustomProcessFileName { get; set; } = "";
    [JsonProperty] public string ShowFileCustomProcessArguments { get; set; } = "";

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


    private sealed class Decision(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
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
        return new Decision(() =>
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

    private static void ValidateSettings(JObject json)
    {
        foreach (var property in json.Properties())
        {
            // An unknown name would fail in StringEnumConverter before the setter runs,
            // quarantining otherwise valid settings and disabling Auto Push.
            if (property.Name.Equals(nameof(RendererMode), StringComparison.OrdinalIgnoreCase)
                && (property.Value.Type is not (JTokenType.String or JTokenType.Integer)
                    || property.Value.ToString().Contains(',')
                    || !Enum.TryParse<AppRendererMode>(property.Value.ToString(), true, out var mode)
                    || !Enum.IsDefined(mode)))
            {
                Log.Warning("Invalid rendering mode. Using software rendering.");
                property.Value = nameof(AppRendererMode.Software);
            }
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


    public void LoadFile()
    {
        CanSave = false;
        RequestSave = false;
        if (App.InitialMigrationResult is { SettingsMigrationFailed: true } migration
            && Path.GetFullPath(_settingsFilePath).Equals(Path.Join(migration.TargetDirectoryPath, SettingsFileName),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            Log.Error("Settings migration failed. Writing is disabled until the next startup.");
            return;
        }
        string rawText;
        try
        {
            rawText = File.ReadAllText(_settingsFilePath);
        }
        catch (FileNotFoundException)
        {
            CanSave = true;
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
            ValidateSettings(jobj);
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

    public void SaveVerifiedKey(string key)
    {
        EnsureCanSave();
        var revision = _writes.Capture();
        var snapshot = JObject.Parse(Snapshot(Proxy));
        var secret = new ProtectedSecretStore("Steam API key", DpapiProtect, DpapiUnprotect, trimPlainText: true);
        secret.SetPlainText(key);
        if (!secret.TrySerialize(out var cipher)) throw new CryptographicException();
        snapshot[nameof(SteamApiKey)] = cipher;
        var hash = key.Length == 0 ? "" : ComputeSteamApiKeyHash(key);
        snapshot[nameof(SteamApiKeyVerifiedKeyHash)] = hash;
        if (!_writes.Write(revision, () => WriteSettingsJsonCore(snapshot.ToString(Formatting.Indented), false)))
            throw new InvalidOperationException();
        SteamApiKey = key;
        SteamApiKeyVerifiedKeyHash = hash;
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
        if (IsSandbox && File.Exists(_settingsFilePath)) SandboxProfilePaths.RejectLink(_settingsFilePath);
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

    }
}

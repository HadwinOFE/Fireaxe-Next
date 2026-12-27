using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using FireAxe.Resources;
using System.IO;
using Serilog;

namespace FireAxe.ViewModels;

public class AppSettingsViewModel : ViewModelBase, IActivatableViewModel
{
    private readonly AppSettings _settings;

    private readonly IEnumerable<string?> _languageItemsSource;

    private bool _addonRootNotNull = false;

    private string _steamApiKeyStatusText = "";

    // Fresh-entry draft for the Steam API key field. The stored key itself is
    // never put into the text box; it is only shown masked as placeholder
    // text (SteamApiKeyPlaceholder), which cannot be selected or copied.
    private string _steamApiKeyInput = "";

    public ProxyDraft Proxy { get; }

    public AppSettingsViewModel(AppSettings settings, MainWindowViewModel mainWindowViewModel)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(mainWindowViewModel);
        _settings = settings;
        Main = mainWindowViewModel;
        _mirrorPrefixInput = settings.CustomGitHubMirrorPrefix;
        OpenIgnoreManagerCommand = mainWindowViewModel.OpenIgnoreManagerCommand;
        Proxy = new(settings);
        AnonymousTest = new(Proxy, (routes, token) =>
            WorkshopSourceTest.AnonymousAsync(settings.SteamAnonymousMetadataClient, routes, token));
        ThirdPartyTest = new(Proxy, WorkshopSourceTest.ThirdPartyAsync);
        KeyTest = new(Proxy, async (routes, token) =>
        {
            string candidate = string.IsNullOrWhiteSpace(SteamApiKeyInput) ? settings.SteamApiKey : SteamApiKeyInput.Trim();
            if (candidate.Length == 0) return Texts.SteamApiKeyStatusInvalidFormat;
            string result = await WorkshopSourceTest.KeyAsync(candidate, routes, token);
            if (result == Texts.Success && !token.IsCancellationRequested)
            {
                settings.SteamApiKey = candidate;
                settings.SteamApiKeyVerifiedKeyHash = AppSettings.ComputeSteamApiKeyHash(candidate);
                _steamApiKeyInput = "";
                this.RaisePropertyChanged(nameof(SteamApiKeyInput));
                RefreshSteamApiKeyPresentation();
            }
            return result;
        });

        _languageItemsSource = [null, .. CultureManager.SupportedCultureStrings];

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            _settings.WhenAnyValue(x => x.GitHubMirrorMode)
                .Subscribe(_ => this.RaisePropertyChanged(nameof(IsCustomMirror)))
                .DisposeWith(disposables);
            mainWindowViewModel.WhenAnyValue(x => x.AddonRoot)
                .Subscribe(addonRoot => AddonRootNotNull = addonRoot is not null)
                .DisposeWith(disposables);
            Disposable.Create(() => AddonRootNotNull = false)
                .DisposeWith(disposables);

            _settings.WhenAnyValue(x => x.MaxRetainedBackupFileCount)
                .Subscribe(_ => this.RaisePropertyChanged(nameof(MaxRetainedBackupFileCount)))
                .DisposeWith(disposables);
            _settings.WhenAnyValue(x => x.FileBackupIntervalMinutes)
                .Subscribe(_ => this.RaisePropertyChanged(nameof(FileBackupIntervalMinutes)))
                .DisposeWith(disposables);
            _settings.WhenAnyValue(x => x.SteamApiKey, x => x.HasUndecryptableSteamApiKey)
                .Subscribe(_ => RefreshSteamApiKeyPresentation())
                .DisposeWith(disposables);
            Disposable.Create(Proxy.CancelTests).DisposeWith(disposables);
        });

        ShowSettingsFileCommand = ReactiveCommand.Create(() => Utils.ShowInFileExplorer(_settings.SettingsFilePath));
        OpenLogDirectoryCommand = ReactiveCommand.Create(Utils.OpenLogDirectory);
        SelectGamePathCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var path = await ChooseGamePathDirectoryInteraction.Handle(Unit.Default);
            if (path != null)
            {
                _settings.GamePath = path;
            }
        });
        FindGamePathCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var gamePath = GamePathUtils.TryFind();
            if (gamePath is null)
            {
                await ReportGamePathNotFoundInteraction.Handle(Unit.Default);
                return;
            }
            bool confirm = await ConfirmFoundGamePathInteraction.Handle(gamePath);
            if (!confirm)
            {
                return;
            }
            Settings.GamePath = gamePath;
        });
        OpenCustomVpkAddonConflictIgnoringFilesDirectory = ReactiveCommand.Create(() =>
        {
            var dirPath = _settings.CustomVpkAddonConflictIgnoringFilesDirectoryPath;
            try
            {
                Directory.CreateDirectory(dirPath);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during creating the directory: {Path}", dirPath);
                return;
            }
            try
            {
                var readmeFilePath = Path.Join(dirPath, "readme.txt");
                if (!FileSystemUtils.Exists(readmeFilePath))
                {
                    using var sourceStream = AppGlobal.OpenExportedAsset("CustomVpkAddonConflictIgnoringFiles_ReadMe.asset");
                    using var targetStream = File.Create(readmeFilePath);
                    sourceStream.CopyTo(targetStream);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during creating CustomVpkAddonConflictIgnoringFiles readme file.");
            }
            Utils.ShowInFileExplorer(dirPath, openDir: true);
        });
        OpenBackupDirectoryCommand = ReactiveCommand.Create(() =>
        {
            if (mainWindowViewModel.AddonRoot?.BackupDirectoryPath is { } path)
            {
                Utils.ShowInFileExplorer(path, openDir: true);
            }
        }, this.WhenAnyValue(x => x.AddonRootNotNull));
        ClearSteamApiKeyCommand = ReactiveCommand.Create(() =>
        {
            SteamApiKeyInput = "";
            InvalidateWorkshopTests();
            _settings.SteamApiKey = "";
            RefreshSteamApiKeyPresentation();
        });
        RefreshSteamApiKeyPresentation();
    }

    public ViewModelActivator Activator { get; } = new();

    public ReactiveCommand<RxVoid, RxVoid> OpenIgnoreManagerCommand { get; }

    public AppSettings Settings => _settings;
    public MainWindowViewModel Main { get; }
    public string AutoPushError { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = "";

    public bool AutoPushEnabled
    {
        get => Settings.IsAutoPushEnabled;
        set
        {
            if (value == Settings.IsAutoPushEnabled) return;
            SaveAutoPush(value, Settings.AutoPushDebounceMilliseconds);
        }
    }

    private static bool TryParseDelay(string? text, out int delay) =>
        int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out delay);

    public bool IsAutoPushDelayChanged(string? text) => !TryParseDelay(text, out var delay) || delay != SavedDelay;

    public void ApplyAutoPushDelay(string? text)
    {
        if (!Settings.IsAutoPushEnabled) return;
        if (!TryParseDelay(text, out int delay) || !AppSettings.IsValidAutoPushDelay(delay))
        {
            AutoPushError = Texts.AutoPushDelayRange;
            return;
        }
        if (delay == SavedDelay) AutoPushError = "";
        else SaveAutoPush(true, delay);
    }

    private void SaveAutoPush(bool enabled, int delay)
    {
        try
        {
            Settings.SaveAutoPush(enabled, delay);
            AutoPushError = "";
        }
        catch (Exception ex)
        {
            Log.Warning("Auto Push settings could not be saved ({Error})", ex.GetType().Name);
            AutoPushError = Settings.CanChangeAutoPushMode ? Texts.ProxySaveFailed : Texts.AutoPushDecision;
        }
        this.RaisePropertyChanged(nameof(AutoPushEnabled));
        this.RaisePropertyChanged(nameof(SavedDelay));
    }

    public decimal SavedDelay => Settings.AutoPushDebounceMilliseconds;
    public static decimal MinimumDelay => AppSettings.MinimumAutoPushDelay;
    public static decimal MaximumDelay => AppSettings.MaximumAutoPushDelay;

    public bool IsCustomMirror => Settings.GitHubMirrorMode == GitHubMirrorMode.Custom;

    // Keep unfinished input in the editor, including any sensitive URL components.
    private string _mirrorPrefixInput;
    public string MirrorPrefixInput
    {
        get => _mirrorPrefixInput;
        set
        {
            this.RaiseAndSetIfChanged(ref _mirrorPrefixInput, value ?? "");
            Settings.CustomGitHubMirrorPrefix = _mirrorPrefixInput;
            this.RaisePropertyChanged(nameof(IsMirrorPrefixInvalid));
        }
    }

    public bool IsMirrorPrefixInvalid => Settings.CustomGitHubMirrorPrefix.Length == 0;

    public IEnumerable<string?> LanguageItemsSource => _languageItemsSource;

    public string MaxRetainedBackupFileCount
    {
        get => _settings.MaxRetainedBackupFileCount.ToString();
        set
        {
            if (!int.TryParse(value, out int count))
            {
                throw new ArgumentException(Texts.ValueMustBeInteger);
            }

            _settings.MaxRetainedBackupFileCount = count;
        }
    }

    public string FileBackupIntervalMinutes
    {
        get => _settings.FileBackupIntervalMinutes.ToString();
        set
        {
            if (!int.TryParse(value, out int minutes))
            {
                throw new ArgumentException(Texts.ValueMustBeInteger);
            }

            _settings.FileBackupIntervalMinutes = minutes;
        }
    }

    public string LogDirectoryPath => App.GetLogDirectoryPath();

    public ReactiveCommand<RxVoid, RxVoid> ShowSettingsFileCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenLogDirectoryCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SelectGamePathCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> FindGamePathCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenCustomVpkAddonConflictIgnoringFilesDirectory { get; }

    public ReactiveCommand<RxVoid, RxVoid> OpenBackupDirectoryCommand { get; }

    public WorkshopSourceTest AnonymousTest { get; }
    public WorkshopSourceTest ThirdPartyTest { get; }
    public WorkshopSourceTest KeyTest { get; }
    public string MetadataSaveError { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = "";

    private void InvalidateWorkshopTests()
    {
        AnonymousTest.Invalidate();
        ThirdPartyTest.Invalidate();
        KeyTest.Invalidate();
    }

    public bool IsSteamAnonymousWorkshopMetadataEnabled
    {
        get => _settings.IsSteamAnonymousWorkshopMetadataEnabled;
        set => SaveSources(value, IsThirdPartyWorkshopMetadataEnabled, PriorityIndex);
    }

    public bool IsThirdPartyWorkshopMetadataEnabled
    {
        get => _settings.IsThirdPartyWorkshopMetadataEnabled;
        set => SaveSources(IsSteamAnonymousWorkshopMetadataEnabled, value, PriorityIndex);
    }

    public int PriorityIndex
    {
        get => (int)_settings.WorkshopMetadataSourcePriority;
        set => SaveSources(IsSteamAnonymousWorkshopMetadataEnabled, IsThirdPartyWorkshopMetadataEnabled, value);
    }

    private void SaveSources(bool anonymous, bool thirdParty, int index)
    {
        if (index is < 0 or > 2 || (anonymous == IsSteamAnonymousWorkshopMetadataEnabled
            && thirdParty == IsThirdPartyWorkshopMetadataEnabled && index == PriorityIndex)) return;
        InvalidateWorkshopTests();
        try
        {
            _settings.SaveWorkshopMetadata(anonymous, thirdParty, (WorkshopMetadataSourcePriority)index);
            MetadataSaveError = "";
        }
        catch (Exception) { MetadataSaveError = Texts.MetadataSaveFailed; }
        this.RaisePropertyChanged(nameof(IsSteamAnonymousWorkshopMetadataEnabled));
        this.RaisePropertyChanged(nameof(IsThirdPartyWorkshopMetadataEnabled));
        this.RaisePropertyChanged(nameof(PriorityIndex));
    }

    public ReactiveCommand<RxVoid, RxVoid> ClearSteamApiKeyCommand { get; }

    public string SteamApiKeyInput
    {
        get => _steamApiKeyInput;
        set
        {
            if (_steamApiKeyInput == (value ?? "")) return;
            InvalidateWorkshopTests();
            this.RaiseAndSetIfChanged(ref _steamApiKeyInput, value ?? "");
            if (_steamApiKeyInput.Length == 0) RefreshSteamApiKeyStatusText();
            else SteamApiKeyStatusText = "";
        }
    }

    // Shows [Hidden] as placeholder when a key is stored; typing starts from empty.
    public string SteamApiKeyPlaceholder => HasStoredSteamApiKey ? Texts.Hidden : "";

    public bool HasStoredSteamApiKey
        => _settings.SteamApiKey.Length > 0 || _settings.HasUndecryptableSteamApiKey;

    // Commits a freshly typed key when needed (key testing already auto-saves on success).
    public void CommitSteamApiKeyInput()
    {
        bool verified = KeyTest.Verified;
        string input = _steamApiKeyInput.Trim();
        SteamApiKeyInput = "";
        if (input.Length > 0)
        {
            _settings.SteamApiKey = input;
        }
        if (verified && _settings.SteamApiKey.Length > 0)
            _settings.SteamApiKeyVerifiedKeyHash = AppSettings.ComputeSteamApiKeyHash(_settings.SteamApiKey);
        RefreshSteamApiKeyPresentation();
    }

    public void CancelSteamApiKeyInput()
    {
        SteamApiKeyInput = "";
    }

    private void RefreshSteamApiKeyPresentation()
    {
        this.RaisePropertyChanged(nameof(SteamApiKeyPlaceholder));
        this.RaisePropertyChanged(nameof(HasStoredSteamApiKey));
        RefreshSteamApiKeyStatusText();
    }

    public string SteamApiKeyStatusText
    {
        get => _steamApiKeyStatusText;
        private set => this.RaiseAndSetIfChanged(ref _steamApiKeyStatusText, value);
    }

    private void RefreshSteamApiKeyStatusText()
    {
        SteamApiKeyStatusText =
            _settings.SteamApiKey.Length == 0 ? "" :
            !PublishedFileUtils.IsValidSteamApiKeyFormat(_settings.SteamApiKey) ? Texts.SteamApiKeyStatusInvalidFormat :
            _settings.IsSteamApiKeyVerified ? Texts.SteamApiKeyStatusVerified :
            Texts.SteamApiKeyStatusNotTested;
    }

    public Interaction<Unit, string?> ChooseGamePathDirectoryInteraction { get; } = new();

    public Interaction<string, bool> ConfirmFoundGamePathInteraction { get; } = new();

    public Interaction<Unit, Unit> ReportGamePathNotFoundInteraction { get; } = new();

    internal bool AddonRootNotNull
    {
        get => _addonRootNotNull;
        set => this.RaiseAndSetIfChanged(ref _addonRootNotNull, value);
    }
}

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
    private readonly MainWindowViewModel _mainWindowViewModel;

    private readonly IEnumerable<string?> _languageItemsSource;

    private bool _addonRootNotNull = false;

    private string _steamApiKeyStatusText = "";

    // Fresh-entry draft for the Steam API key field. The stored key itself is
    // never put into the text box; it is only shown masked as placeholder
    // text (SteamApiKeyPlaceholder), which cannot be selected or copied.
    private string _steamApiKeyInput = "";

    // Same fresh-entry draft contract for the web proxy password: never
    // populate the stored plaintext into the edit box.
    private string _webProxyCredentialPasswordInput = "";

    public AppSettingsViewModel(AppSettings settings, MainWindowViewModel mainWindowViewModel)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(mainWindowViewModel);
        _settings = settings;
        _mainWindowViewModel = mainWindowViewModel;

        _languageItemsSource = [null, .. CultureManager.SupportedCultureStrings];

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            _mainWindowViewModel.WhenAnyValue(x => x.AddonRoot)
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
            _settings.WhenAnyValue(x => x.WebProxyCredentialPassword, x => x.HasUndecryptableWebProxyCredentialPassword)
                .Subscribe(_ => RefreshWebProxyCredentialPasswordPresentation())
                .DisposeWith(disposables);
            _settings.WhenAnyValue(x => x.IsWebProxyRestartRequired)
                .Subscribe(_ => this.RaisePropertyChanged(nameof(IsWebProxyRestartNoticeVisible)))
                .DisposeWith(disposables);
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
            if (_mainWindowViewModel.AddonRoot?.BackupDirectoryPath is { } path)
            {
                Utils.ShowInFileExplorer(path, openDir: true);
            }
        }, this.WhenAnyValue(x => x.AddonRootNotNull));
        ClearSteamApiKeyCommand = ReactiveCommand.Create(() =>
        {
            SteamApiKeyInput = "";
            _settings.SteamApiKey = "";
            RefreshSteamApiKeyPresentation();
        });
        ClearWebProxyCredentialPasswordCommand = ReactiveCommand.Create(() =>
        {
            WebProxyCredentialPasswordInput = "";
            _settings.WebProxyCredentialPassword = "";
            RefreshWebProxyCredentialPasswordPresentation();
        });
        RestartApplicationCommand = ReactiveCommand.Create(() =>
        {
            CommitSteamApiKeyInput();
            CommitWebProxyCredentialPasswordInput();
            _settings.HostApp.Restart();
        });
        TestSteamApiKeyCommand = ReactiveCommand.CreateFromTask(async (CancellationToken cancellationToken) =>
        {
            // A typed-but-not-yet-committed key is what the user means to test.
            CommitSteamApiKeyInput();
            string keyToTest = _settings.SteamApiKey;
            if (keyToTest.Length == 0)
            {
                RefreshSteamApiKeyPresentation();
                return;
            }
            SteamApiKeyStatusText = Texts.SteamApiKeyStatusTesting;
            var result = await PublishedFileUtils.TestSteamApiKeyAsync(keyToTest, _mainWindowViewModel.HttpClient, cancellationToken);
            if (result == SteamApiKeyTestResult.Valid)
            {
                _settings.SteamApiKeyVerifiedKeyHash = AppSettings.ComputeSteamApiKeyHash(keyToTest);
            }
            SteamApiKeyStatusText = result switch
            {
                SteamApiKeyTestResult.Valid => Texts.SteamApiKeyStatusVerified,
                SteamApiKeyTestResult.InvalidFormat => Texts.SteamApiKeyStatusInvalidFormat,
                SteamApiKeyTestResult.Rejected => Texts.SteamApiKeyTestRejected,
                SteamApiKeyTestResult.NetworkError => Texts.SteamApiKeyTestNetworkError,
                _ => Texts.SteamApiKeyTestInconclusive,
            };
        });
        RefreshSteamApiKeyPresentation();
        RefreshWebProxyCredentialPasswordPresentation();
    }

    public ViewModelActivator Activator { get; } = new();

    public AppSettings Settings => _settings;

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

    public ReactiveCommand<RxVoid, RxVoid> TestSteamApiKeyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearSteamApiKeyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearWebProxyCredentialPasswordCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> RestartApplicationCommand { get; }

    public bool IsWebProxyRestartNoticeVisible =>
        _settings.IsWebProxyRestartRequired || _webProxyCredentialPasswordInput.Length > 0;

    public string WebProxyCredentialPasswordInput
    {
        get => _webProxyCredentialPasswordInput;
        set
        {
            var normalized = value ?? "";
            if (_webProxyCredentialPasswordInput != normalized)
            {
                this.RaiseAndSetIfChanged(ref _webProxyCredentialPasswordInput, normalized);
                this.RaisePropertyChanged(nameof(IsWebProxyRestartNoticeVisible));
            }
        }
    }

    public bool HasStoredWebProxyCredentialPassword
        => _settings.WebProxyCredentialPassword.Length > 0 || _settings.HasUndecryptableWebProxyCredentialPassword;

    public string WebProxyCredentialPasswordPlaceholder
        => HasStoredWebProxyCredentialPassword ? Texts.Hidden : "";

    // Commits a freshly typed proxy password without trimming (passwords may
    // legally contain leading/trailing spaces). An empty draft preserves the
    // stored password and any preserved undecryptable ciphertext.
    public void CommitWebProxyCredentialPasswordInput()
    {
        string input = _webProxyCredentialPasswordInput;
        WebProxyCredentialPasswordInput = "";
        if (input.Length > 0)
        {
            _settings.WebProxyCredentialPassword = input;
        }
        RefreshWebProxyCredentialPasswordPresentation();
    }

    public void CancelWebProxyCredentialPasswordInput()
    {
        WebProxyCredentialPasswordInput = "";
    }

    private void RefreshWebProxyCredentialPasswordPresentation()
    {
        this.RaisePropertyChanged(nameof(WebProxyCredentialPasswordPlaceholder));
        this.RaisePropertyChanged(nameof(HasStoredWebProxyCredentialPassword));
    }

    public string SteamApiKeyInput
    {
        get => _steamApiKeyInput;
        set => this.RaiseAndSetIfChanged(ref _steamApiKeyInput, value ?? "");
    }

    // Masked placeholder for the stored key: first/last two characters
    // with one asterisk per hidden character, preserving total length.
    // This is
    // placeholder/background text only, never the text box's actual text.
    public string SteamApiKeyPlaceholder => MaskSteamApiKey(_settings.SteamApiKey);

    public bool HasStoredSteamApiKey
        => _settings.SteamApiKey.Length > 0 || _settings.HasUndecryptableSteamApiKey;

    // Commits a freshly typed key. An empty draft preserves the stored key
    // (and any preserved undecryptable ciphertext); clearing is explicit via
    // ClearSteamApiKeyCommand.
    public void CommitSteamApiKeyInput()
    {
        string input = _steamApiKeyInput.Trim();
        SteamApiKeyInput = "";
        if (input.Length > 0)
        {
            _settings.SteamApiKey = input;
        }
        RefreshSteamApiKeyPresentation();
    }

    public void CancelSteamApiKeyInput()
    {
        SteamApiKeyInput = "";
    }

    private static string MaskSteamApiKey(string key)
        => key.Length switch
        {
            0 => "",
            // Too short to reveal first/last two without exposing most of
            // it; mask fully, still preserving length.
            <= 4 => new string('*', key.Length),
            _ => $"{key[..2]}{new string('*', key.Length - 4)}{key[^2..]}",
        };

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

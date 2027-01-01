using System.ComponentModel;
using System.Globalization;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class SettingsWindowView : ToolWindowContent
{
    private readonly LibrarySession _session;
    private AppSettings S => _session.Settings;
    private readonly Action _ignoreManager;
    private readonly Func<bool> _pushing;
    private readonly SettingsTests _tests;
    private readonly Ref<Element> _keyField = new();
    private readonly Ref<Element> _scrollHost = new();
    private readonly ScrollController _scroll = new();
    private readonly bool _focusKey;
    private readonly IModalWindowRouter? _windows;
    protected override IDialogService? FileDialogs => _windows == null ? null : new AwAuiDialogService(Platform, _windows, HostWindow, _session.Root);
    private string _game, _mirror, _delay;
    private string _draft = "";
    private CancellationTokenSource? _routes;
    internal ProxyDraft Proxy { get; }
    internal ConnectionProbe[] Sources { get; }
    internal ConnectionProbe[] Rows { get; }
    internal string KeyInput => _draft;
    internal string KeyPlaceholder => S.SteamApiKey.Length > 0 || S.HasUndecryptableSteamApiKey ? Texts.Hidden : "";

    public SettingsWindowView(LibrarySession session, AppState state, Action ignoreManager, Func<bool> pushing,
        bool focusKey = false, IModalWindowRouter? windows = null) : base(state)
    {
        _session = session;
        _ignoreManager = ignoreManager;
        _pushing = pushing;
        _focusKey = focusKey;
        _windows = windows;
        _game = session.GamePath;
        _mirror = S.CustomGitHubMirrorPrefix;
        _delay = S.AutoPushDebounceMilliseconds.ToString();
        _tests = new(session);
        Proxy = new(S);
        Sources = [new(Refresh), new(Refresh), new(Refresh), new(Refresh)];
        Rows = [new(Refresh), new(Refresh), new(Refresh)];
        Proxy.Edited += ResetTests;
    }

    protected override void OnMount()
    {
        base.OnMount();
        if (S.CanSave && !File.Exists(S.SettingsFilePath) && !S.TrySave()) ErrorText = Texts.ProxySaveFailed;
        S.PropertyChanged += Changed;
        if (_focusKey) FocusSteamApiKey();
    }
    private void Changed(object? sender, PropertyChangedEventArgs e) => Refresh();
    protected override void Cleanup()
    {
        S.PropertyChanged -= Changed;
        Proxy.Edited -= ResetTests;
        ResetTests();
        _draft = "";
        Proxy.ResetPassword();
    }

    public void FocusSteamApiKey() => Root?.RequestAfterLayout(() =>
    {
        if (Disposed || _keyField.Current is not { } field || _scrollHost.Current is not { } host) return;
        var bounds = field.GetBoundingClientRect();
        var viewport = host.GetBoundingClientRect();
        _scroll.JumpTo(0, Math.Max(0, _scroll.OffsetY + bounds.Top - viewport.Top + (bounds.Height - viewport.Height) / 2));
        field.Focus();
    });

    private void ResetTests()
    {
        _routes?.Cancel();
        foreach (var test in Sources.Concat(Rows)) test.Reset();
    }

    private void Publish()
    {
        _session.ApplySettings();
        State.Load(S, Platform.Get<IAppearancePreference>()?.PrefersDark ?? State.Dark);
        State.NotifyChanged();
        Refresh();
    }

    private void Change(Action apply, bool save = true)
    {
        ErrorText = null;
        try
        {
            apply();
            if (save) S.Save();
            Publish();
        }
        catch (Exception e)
        {
            ErrorText = e is ArgumentException ? e.Message : Texts.ProxySaveFailed;
            Refresh();
        }
    }

    private void ChangeRenderer(int index) => Change(() =>
    {
        var previous = S.RendererMode;
        S.RendererMode = (AppRendererMode)index;
        try { S.Save(); }
        catch
        {
            // The restart notice must describe a preference that was actually saved.
            S.RendererMode = previous;
            throw;
        }
    }, save: false);

    internal void ApplyDelay(string value)
    {
        if (!S.IsAutoPushEnabled) return;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && AppSettings.IsValidAutoPushDelay(ms))
            Change(() => S.SaveAutoPush(true, ms), false);
        else ErrorText = Texts.AutoPushDelayRange;
        _delay = S.AutoPushDebounceMilliseconds.ToString();
        Refresh();
    }

    private void SaveSources(bool anonymous, bool third, WorkshopMetadataSourcePriority priority)
    {
        ResetTests();
        Change(() => S.SaveWorkshopMetadata(anonymous, third, priority), false);
    }

    internal void SetPriority(WorkshopMetadataSourcePriority priority) =>
        SaveSources(S.IsSteamAnonymousWorkshopMetadataEnabled, S.IsThirdPartyWorkshopMetadataEnabled, priority);

    internal static WorkshopSource[] Order(WorkshopMetadataSourcePriority priority) => priority switch
    {
        WorkshopMetadataSourcePriority.ThirdPartyFirst => [WorkshopSource.ThirdParty, WorkshopSource.Key, WorkshopSource.Public, WorkshopSource.Anonymous],
        WorkshopMetadataSourcePriority.AnonymousBeforeKeylessHttp => [WorkshopSource.Key, WorkshopSource.Anonymous, WorkshopSource.Public, WorkshopSource.ThirdParty],
        _ => [WorkshopSource.Key, WorkshopSource.Public, WorkshopSource.Anonymous, WorkshopSource.ThirdParty]
    };

    internal void EditKey(string input)
    {
        Sources[(int)WorkshopSource.Key].Reset();
        _draft = input;
        Refresh();
    }

    internal async Task TestSourceAsync(WorkshopSource source)
    {
        if (Proxy.Snapshot() is not { } proxy) { Refresh(); return; }
        string key = source == WorkshopSource.Key ? (string.IsNullOrWhiteSpace(_draft) ? S.SteamApiKey : _draft.Trim()) : "";
        await Sources[(int)source].TestAsync(ct => _tests.SourceAsync(source, proxy, key, ct), () =>
        {
            if (Disposed || source != WorkshopSource.Key) return;
            S.SaveVerifiedKey(key);
            _draft = "";
            Publish();
        });
    }

    internal async Task TestProxyAsync()
    {
        if (Proxy.Snapshot() is not { } proxy) { Refresh(); return; }
        _routes?.Cancel();
        using var lifetime = _routes = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        var report = _tests.RoutesAsync(proxy, lifetime.Token);
        RouteProbeStage[] stages = [RouteProbeStage.SteamApi, RouteProbeStage.PreviewCdn, RouteProbeStage.VpkCdn];
        try
        {
            await Task.WhenAll(Rows.Select((row, i) => row.TestAsync(async ct =>
            {
                var stage = (await report.WaitAsync(ct)).GetStage(stages[i]);
                return stage.Kind switch
                {
                    RouteProbeOutcomeKind.Succeeded => Texts.Success,
                    RouteProbeOutcomeKind.Cancelled => Texts.ProxyCancelled,
                    RouteProbeOutcomeKind.Skipped => Texts.DiscoveryStateSkipped,
                    _ => ProxyDraft.Explain(stage.Error ?? NetworkError.Network, stage.Status)
                };
            })));
        }
        finally
        {
            lifetime.Cancel();
            if (_routes == lifetime) _routes = null;
        }
    }

    private static Div Card(params Node[] nodes)
    {
        var card = Box("fa-settings-card");
        foreach (var node in nodes)
        {
            if (card.Children.Count > 0) card.Children.Add(Box("fa-settings-divider"));
            card.Children.Add(node);
        }
        return card;
    }
    private static Div Row(string name, Node control, string? help = null, string? title = null) =>
        Box("fa-settings-row", SettingsHelpLabel(name, help, title), control);

    private Node Toggle(string name, bool value, Action<bool> set, string? help = null, string? title = null,
        bool enabled = true, bool save = true)
    {
        var button = ActionButton(name, () => Change(() => set(!value), save), enabled, content: Box("fa-switch-thumb"));
        button.Class = "fa-switch" + (value ? " on" : "") + (enabled ? "" : " unavailable");
        return Row(name, button, help, title);
    }

    private static Input Field(string name, string value, Action<string> edit, string? placeholder = null) => new()
    {
        Class = "fa-tool-field", AriaLabel = name, Value = value, Placeholder = placeholder ?? "", OnInput = e => edit(e.Value)
    };
    private Node CommitField(string name, string value, Action<string> commit, string? placeholder = null)
    {
        var input = Field(name, value, s => value = s, placeholder);
        void Apply() => Change(() => commit(value));
        input.OnBlur = _ => Apply();
        input.OnKeyDown = e => { if (e.Key == "Enter") { e.StopPropagation(); Apply(); } };
        return Row(name, input);
    }

    private void SetGame(string path) => Change(() =>
    {
        if (!_pushing()) S.GamePath = _game = _session.ValidateGamePath(path);
    });

    private async Task PickGame()
    {
        var chosen = await new AwAuiFilePicker(Platform).PickFolderAsync(Texts.SelectGamePath, Lifetime);
        if (!Disposed && chosen.IsOk && chosen.Value != null) SetGame(chosen.Value);
    }

    private async Task FindGame()
    {
        var path = _session.IsSandbox ? _session.DefaultGamePath : GamePathUtils.TryFind();
        if (!Directory.Exists(path)) { ErrorText = Texts.GamePathNotFoundMessage; return; }
        var message = Texts.ConfirmFoundGamePathMessage.FormatNoThrow(path);
        bool confirmed = FileDialogs is { } dialogs
            ? await dialogs.ConfirmAsync(Texts.GamePath, message, ct: Lifetime)
            : Platform.Dialogs.IsSupported && await Platform.Dialogs.ConfirmAsync(message);
        if (confirmed && !Disposed) SetGame(path);
    }

    private Div SourceCard(WorkshopSource source)
    {
        var probe = Sources[(int)source];
        var card = Box("fa-settings-card");
        card.Key = source;
        if (source == WorkshopSource.Public)
        {
            card.Children.Add(Box("fa-settings-row",
                Box("fa-stack fa-grow", T(Texts.MetadataOfficialTitle, "fa-dependency-title"),
                    T(Texts.MetadataOfficialSubtitle, "fa-tool-muted")),
                T(Texts.MetadataAlwaysEnabled, "fa-badge status-on")));
            return card;
        }

        var test = probe.Running ? ActionButton(Texts.Cancel, probe.Cancel) :
            ActionButton(source == WorkshopSource.Key ? Texts.TestSteamApiKey : Texts.ProxyTest,
                () => Run(() => TestSourceAsync(source)));
        if (source == WorkshopSource.Key)
        {
            const string address = "steamcommunity.com/dev/apikey";
            var link = ActionButton(Texts.GetSteamApiKey,
                () => Run(() => new AwAuiLauncherService(Platform).LaunchUriAsync(new("https://" + address), Lifetime)));
            link.Class = "fa-action fa-key-link";
            card.Children.Add(Row(Texts.SteamApiKey, Tip(address, link), Texts.SteamApiKeyHelp, Texts.SteamApiKeyHelpTitle));
            var key = Field(Texts.SteamApiKey, _draft, EditKey, KeyPlaceholder);
            key.Ref = _keyField;
            key.Id = "steamApiKeyTextBox";
            key.OnKeyDown = e =>
            {
                if (e.Key == "Enter") Run(() => TestSourceAsync(source));
                else if (e.Key == "Escape") EditKey("");
                else return;
                e.StopPropagation();
                e.PreventDefault();
            };
            card.Children.Add(key);
            if (S.HasUndecryptableSteamApiKey)
                card.Children.Add(T(Texts.SteamApiKeyDecryptFailed, "fa-tool-muted fa-text-danger"));
            var actions = Box("fa-wrap", test);
            if (KeyPlaceholder.Length > 0)
                actions.Children.Add(ActionButton(Texts.ClearSteamApiKey, () => Change(() =>
                {
                    EditKey("");
                    S.SaveVerifiedKey("");
                }, false)));
            card.Children.Add(actions);
        }
        else
        {
            bool anon = source == WorkshopSource.Anonymous;
            var name = anon ? Texts.MetadataAnonymous : Texts.ThirdPartyWorkshopMetadata;
            var toggle = new C.ToggleSwitch
            {
                Class = "fa-switch", AriaLabel = name,
                IsChecked = anon ? S.IsSteamAnonymousWorkshopMetadataEnabled : S.IsThirdPartyWorkshopMetadataEnabled,
                IsCheckedChanged = on => SaveSources(anon ? on : S.IsSteamAnonymousWorkshopMetadataEnabled,
                    anon ? S.IsThirdPartyWorkshopMetadataEnabled : on, S.WorkshopMetadataSourcePriority)
            };
            card.Children.Add(Row(name, Box("fa-inline", test, toggle),
                anon ? Texts.MetadataAnonymousHelp : Texts.ThirdPartyWorkshopMetadataHelp,
                anon ? Texts.MetadataAnonymousHelpTitle : Texts.ThirdPartyWorkshopMetadataHelpTitle));
            card.Children.Add(T(anon ? Texts.MetadataAnonymousHint : Texts.MetadataThirdPartyHint, "fa-tool-muted"));
        }
        if (probe.Result.Length > 0) card.Children.Add(T(probe.Result, "fa-tool-muted"));
        if (source == WorkshopSource.Key && KeyPlaceholder.Length > 0)
            card.Children.Add(T(S.IsSteamApiKeyVerified ? Texts.SteamApiKeyStatusVerified : Texts.SteamApiKeyStatusNotTested, "fa-tool-muted"));
        return card;
    }

    private Div ProxyCard()
    {
        var card = Card(Row(Texts.ProxyModeLabel, Combo(Texts.ProxyModeLabel,
            [Texts.ProxySystem, Texts.ProxyDirect, Texts.ProxyCustom], Proxy.Mode, index =>
            {
                Proxy.Mode = index;
                if (!Proxy.Custom) Proxy.Apply();
                Refresh();
            }), Texts.ProxyHelp, Texts.ProxyHelpTitle));
        if (Proxy.Custom)
        {
            var password = Field(Texts.WebProxyCredentialPassword, Proxy.Password, s => { Proxy.Password = s; Refresh(); }, Proxy.Placeholder);
            password.InputType = "password";
            password.OnKeyDown = e => { if (e.Key == "Escape") { e.StopPropagation(); Proxy.ResetPassword(); Refresh(); } };
            card.Children.Add(Row(Texts.WebProxyAddress, Field(Texts.WebProxyAddress, Proxy.Address,
                s => { Proxy.Address = s; Refresh(); }, "http://127.0.0.1:7890")));
            card.Children.Add(Row(Texts.WebProxyCredentialUserName, Field(Texts.WebProxyCredentialUserName, Proxy.User,
                s => { Proxy.User = s; Refresh(); })));
            card.Children.Add(Row(Texts.WebProxyCredentialPassword, password));
            card.Children.Add(ActionButton(Texts.ClearWebProxyCredentialPassword, () => { Proxy.Clear(); Refresh(); }));
        }
        var controls = Box("fa-wrap", ActionButton(Texts.ProxyTest, () => Run(TestProxyAsync)),
            ActionButton(Texts.RoutingGuide, () => Run(() => new AwAuiLauncherService(Platform)
                .LaunchUriAsync(new("https://github.com/HadwinOFE/Fireaxe-Next#常见问题"), Lifetime))));
        if (Proxy.HasChanges)
        {
            controls.Children.Add(ActionButton(Texts.ProxyApply, () => { Proxy.Apply(); Refresh(); }, primary: true));
            controls.Children.Add(ActionButton(Texts.ProxyReset, () => { Proxy.Reset(); Refresh(); }));
        }
        card.Children.Add(controls);
        if (Proxy.Message.Length != 0) card.Children.Add(T(Proxy.Message));
        string[] names = ["Steam API", Texts.PreviewCdn, Texts.ModFileCdn];
        for (int i = 0; i < Rows.Length; ++i)
        {
            var row = Rows[i];
            if (row.Result.Length == 0) continue;
            var line = Row(names[i], T(row.Result));
            line.Key = i;
            if (row.Running) line.Children.Add(ActionButton(Texts.Cancel, row.Cancel));
            card.Children.Add(line);
        }
        return card;
    }

    protected override Node Build()
    {
        var scroll = Box("fa-tool-scroll fa-stack");
        scroll.Ref = _scrollHost;
        scroll.ScrollController = _scroll;
        void Section(string label) => scroll.Children.Add(T(label, "fa-settings-section"));
        void Add(params Node[] rows) => scroll.Children.Add(Card(rows));
        Add(Row(Texts.AppSettingsFileLocationNote.FormatNoThrow(S.SettingsFilePath), ActionButton(Texts.Open, () => Reveal(S.SettingsFilePath, S))),
            Row(Texts.AppSettingsLogDirectoryNote.FormatNoThrow(_session.Profile.LogsDirectory), ActionButton(Texts.Open, () => Reveal(_session.Profile.LogsDirectory, S))));
        Section(Texts.DependencyGeneral);
        Add(Toggle(Texts.DependencyAuto, S.IsAutoEnableDependenciesOnCheck, v => S.IsAutoEnableDependenciesOnCheck = v, Texts.DependencyAutoHelp));
        Section(Texts.UserInterface);
        var renderer = Box("fa-stack", Row(Texts.RendererMode, Combo(Texts.RendererMode,
            [Texts.Enum_AppRendererMode_Software, Texts.Enum_AppRendererMode_Hardware],
            (int)S.RendererMode, ChangeRenderer),
            Texts.RendererModeHelp, Texts.RendererModeHelpTitle));
        if (S.RendererMode != State.ActiveRenderer)
            renderer.Children.Add(T(Texts.RendererRestartRequired, "fa-tool-muted"));
        var delay = Field(Texts.AutoPushDelay, _delay, text => { _delay = text; Refresh(); });
        delay.Id = "autoPushDelay";
        delay.ReadOnly = !S.IsAutoPushEnabled;
        delay.OnKeyDown = e =>
        {
            if (e.Key == "Enter") ApplyDelay(_delay);
            else if (e.Key == "Escape") { _delay = S.AutoPushDebounceMilliseconds.ToString(); Refresh(); }
            else return;
            e.StopPropagation();
        };
        var auto = Box("fa-stack", Toggle(Texts.AutoPush, S.IsAutoPushEnabled, v =>
        {
            S.SaveAutoPush(v, S.AutoPushDebounceMilliseconds);
            _delay = S.AutoPushDebounceMilliseconds.ToString();
        }, Texts.AutoPushHelp, enabled: S.CanChangeAutoPushMode, save: false),
            Row(Texts.AutoPushDelay, Box("fa-inline", Tip(Texts.AutoPushDelayRange, delay),
                ActionButton(Texts.Apply, () => ApplyDelay(_delay), S.IsAutoPushEnabled && _delay != S.AutoPushDebounceMilliseconds.ToString())), Texts.AutoPushDelayHelp),
            T(Texts.AutoPushDelayRecommended, "fa-tool-muted"));
        if (!S.CanChangeAutoPushMode) auto.Children.Add(T(Texts.AutoPushDecision));
        if (S.IsAutoPushEnabled) auto.Children.Add(T(Texts.AutoPushManualHelp));
        Add(Row(Texts.Language, Combo(Texts.Language, ["简体中文", "English"], State.English ? 1 : 0, i => Change(() => S.Language = i == 0 ? "zh-Hans" : "en"))),
            Row(Texts.ColorTheme, Combo(Texts.ColorTheme, [Texts.Enum_AppColorTheme_Default, Texts.Enum_AppColorTheme_Light, Texts.Enum_AppColorTheme_Dark],
                (int)S.ColorTheme, i => Change(() => S.ColorTheme = (AppColorTheme)i))),
            renderer,
            Toggle(Texts.ShowSourceBadge, S.IsSourceBadgeVisible, v => S.IsSourceBadgeVisible = v, Texts.ShowSourceBadgeHelp, Texts.ShowSourceBadgeHelpTitle),
            Toggle(Texts.ShowGroupCount, S.IsGroupCountVisible, v => S.IsGroupCountVisible = v, Texts.ShowGroupCountHelp, Texts.ShowGroupCountHelpTitle),
            Toggle(Texts.ShowQuickFilterBar, S.ShowQuickFilterBar, v => S.ShowQuickFilterBar = v),
            Toggle(Texts.TileVirtualization, S.IsTileVirtualizationEnabled, v => S.IsTileVirtualizationEnabled = v, Texts.TileVirtualizationHelp, Texts.TileVirtualizationHelpTitle),
            auto, Toggle(Texts.DeploymentSetting, S.ShowPushPreview, v => S.ShowPushPreview = v, Texts.AutoPushManualHelp, enabled: !S.IsAutoPushEnabled),
            Toggle(Texts.ShowPushSuccessMessage, S.IsPushSuccessMessageVisible, v => S.IsPushSuccessMessageVisible = v),
            Toggle(Texts.UiAnimation, S.IsUiAnimationEnabled, v => S.IsUiAnimationEnabled = v),
            Toggle(Texts.PropertyPanelAnimation, S.IsPropertyPanelAnimationEnabled, v => S.IsPropertyPanelAnimationEnabled = v, enabled: S.IsUiAnimationEnabled));
        Section(Texts.Update);
        var update = Card(Toggle(Texts.AutoCheckAppUpdate, S.IsAutoCheckAppUpdateEnabled, v => S.IsAutoCheckAppUpdateEnabled = v, Texts.AutoCheckAppUpdateHelp),
            Toggle(Texts.CheckPrereleaseUpdates, S.IsCheckPrereleaseUpdateEnabled, v => S.IsCheckPrereleaseUpdateEnabled = v),
            Toggle(Texts.CheckAnnouncementsOnStartup, S.IsStartupAnnouncementEnabled, v => S.IsStartupAnnouncementEnabled = v),
            Row(Texts.GitHubMirrorChannel, Combo(Texts.GitHubMirrorChannel, [Texts.Enum_GitHubMirrorMode_Official,
                Texts.Enum_GitHubMirrorMode_GhProxyCom, Texts.Enum_GitHubMirrorMode_GhFastTop, Texts.Enum_GitHubMirrorMode_Custom],
                (int)S.GitHubMirrorMode, i => Change(() => S.GitHubMirrorMode = (GitHubMirrorMode)i)), Texts.GitHubMirrorHelp));
        if (S.GitHubMirrorMode == GitHubMirrorMode.Custom)
        {
            update.Children.Add(Row(Texts.CustomMirrorPrefix, Field(Texts.CustomMirrorPrefix, _mirror,
                v => Change(() => S.CustomGitHubMirrorPrefix = _mirror = v), "https://mirror.example.com/")));
            if (S.CustomGitHubMirrorPrefix.Length == 0) update.Children.Add(T(Texts.CustomMirrorInvalid, "fa-tool-error"));
        }
        scroll.Children.Add(update);
        Section(Texts.GameInformation);
        var game = Field(Texts.GamePath, _game, value => _game = value);
        game.OnKeyDown = e => { if (e.Key == "Enter") SetGame(_game); };
        game.OnBlur = _ => { if (_game != _session.GamePath) SetGame(_game); };
        Add(T(Texts.GamePath), Box("fa-inline", game, ActionButton(Texts.Select, () => Run(PickGame), !_pushing()),
            ActionButton(Texts.Find, () => Run(FindGame), !_pushing())));
        Section(Texts.VpkAddonConflict);
        Add(Toggle(Texts.IgnoreHalfLife2FilesForVpkAddonConflicts, S.IgnoreHalfLife2FilesForVpkAddonConflicts, v => S.IgnoreHalfLife2FilesForVpkAddonConflicts = v),
            Row(Texts.ConflictIgnoreHint, ActionButton(Texts.ConflictIgnoreManager, _ignoreManager, _session.Root != null)));
        Section(Texts.Workshop);
        Add(Toggle(Texts.WorkshopItemAutoUpdate, S.IsAutoUpdateWorkshopItem, v => S.IsAutoUpdateWorkshopItem = v, Texts.WorkshopItemAutoUpdateHelp),
            Toggle(Texts.ShowWorkshopUpdatePrompt, S.IsWorkshopUpdatePromptEnabled, v => S.IsWorkshopUpdatePromptEnabled = v),
            Toggle(Texts.AutoDetectWorkshopItemLinkInClipboard, S.IsAutoDetectWorkshopItemLinkInClipboard, v => S.IsAutoDetectWorkshopItemLinkInClipboard = v,
                Texts.AutoDetectWorkshopItemLinkInClipboardHelp));
        Section(Texts.MetadataSourcesHeader);
        Add(Row(Texts.MetadataPriority, Combo(Texts.MetadataPriority, [Texts.MetadataOfficialFirst, Texts.MetadataThirdFirst, Texts.MetadataAnonymousFirst],
            (int)S.WorkshopMetadataSourcePriority, i => SetPriority((WorkshopMetadataSourcePriority)i)), Texts.MetadataPriorityHelp, Texts.MetadataPriorityHelpTitle));
        foreach (var source in Order(S.WorkshopMetadataSourcePriority)) scroll.Children.Add(SourceCard(source));
        Section(Texts.Download);
        Add(Toggle(Texts.AutoRedownload, S.IsAutoRedownload, v => S.IsAutoRedownload = v),
            Toggle(Texts.AutoDownloadOnCheck, S.IsAutoDownloadOnCheck, v => S.IsAutoDownloadOnCheck = v));
        Section(Texts.WebProxy);
        scroll.Children.Add(ProxyCard());
        Section(Texts.FileBackup);
        var backup = Card(Toggle(Texts.FileBackup, S.IsFileBackupEnabled, v => S.IsFileBackupEnabled = v, Texts.FileBackupHelp, Texts.FileBackupHelpTitle));
        static int Positive(string text) => int.TryParse(text, out int n) && n > 0 ? n : throw new ArgumentException(Texts.ValueMustBeInteger);
        if (S.IsFileBackupEnabled)
        {
            backup.Children.Add(CommitField(Texts.MaxRetainedBackupFileCount, S.MaxRetainedBackupFileCount.ToString(), v => S.MaxRetainedBackupFileCount = Positive(v)));
            backup.Children.Add(CommitField(Texts.FileBackupIntervalMinutes, S.FileBackupIntervalMinutes.ToString(), v => S.FileBackupIntervalMinutes = Positive(v)));
        }
        backup.Children.Add(Row(Texts.AddonRootBackupDirectoryLocationNote, ActionButton(Texts.Open, () =>
        {
            if (_session.Root is { } root) Reveal(root.BackupDirectoryPath, S);
        }, _session.Root != null)));
        scroll.Children.Add(backup);
        scroll.Children.Add(SettingsHelpLabel(Texts.ProcessFileCustomization, Texts.ProcessFileCustomizationHelp, Texts.ProcessFileCustomizationHelpTitle));
        Add(T(Texts.OpenDirectory), CommitField(Texts.ProcessFileName, S.OpenDirectoryCustomProcessFileName, v => S.OpenDirectoryCustomProcessFileName = v),
            CommitField(Texts.ProcessArguments, S.OpenDirectoryCustomProcessArguments, v => S.OpenDirectoryCustomProcessArguments = v, Texts.OpenDirectoryCustomProcessArgumentsWatermark),
            T(Texts.ShowFile), CommitField(Texts.ProcessFileName, S.ShowFileCustomProcessFileName, v => S.ShowFileCustomProcessFileName = v),
            CommitField(Texts.ProcessArguments, S.ShowFileCustomProcessArguments, v => S.ShowFileCustomProcessArguments = v, Texts.ShowFileCustomProcessArgumentsWatermark));
        return WindowBody(ToolWindowHeader(Icons.Sliders, Texts.Settings), scroll);
    }
}

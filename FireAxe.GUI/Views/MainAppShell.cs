using AwAUI;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;
using FireAxe.Views;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell : Component, IDisposable
{
    private LibrarySession _session;
    private readonly AppState _state;
    private readonly IAppWindowRouter _toolWindows;
    private readonly bool _unattended;
    private readonly ThumbnailCacheService _thumbs = new();
    private readonly List<AddonNode> _movingNodes = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Ref<Element> _splitter = new();
    private readonly Ref<Element> _details = new();
    private NoticeService? _notices;
    private bool _disposed, _closed;
    private AddonGroup? _currentGroup;
    private double _windowWidth = 1145, _windowHeight = 700, _detailsWidth;
    private long? _resizePointer;
    private double _startWidth, _startX;
    private const int BodyMargins = 24;
    private double MaxDetails => ExplorerLayout.DetailsMaximum(_windowWidth - BodyMargins);
    private double ListWidth => _windowWidth - BodyMargins - (_session.Settings.ShowAddonDetails ? _detailsWidth + ExplorerLayout.SplitterWidth : 0);
    private static readonly ObjectExplanationManager Explanations = ProductionText.Explanations;

    internal ExplorerViewport Viewport { get; }
    internal AppState State => _state;
    internal ThumbnailCacheService Thumbs => _thumbs;
    internal IReadOnlyList<AddonNode> Selected => Viewport.Selected;
    internal AddonGroup? CurrentGroup => _currentGroup;
    internal int BuildCount { get; private set; }
    public int RealizedRows => Viewport.Realized;
    internal Action<Exception>? BenchmarkError { get; set; }

    internal void BenchmarkFilter(bool enabled)
    {
        if (!enabled) { ResetFilters(); return; }
        _search = "Riverside evacuation";
        _enable = AddonEnableFilter.Enabled;
        QuickFilter();
    }

    public MainAppShell(LibrarySession session, AppState state, IAppWindowRouter toolWindows, Action<string, object?> log,
        bool flatten = false, bool unattended = false)
    {
        _session = session;
        _state = state;
        _toolWindows = toolWindows;
        _unattended = unattended;
        _detailsWidth = PreferredDetailsWidth;
        _flatten = flatten;
        AppLocalization.SetEnglish(state.English);
        _closed = session.Root == null;
        if (session.IsSandbox) _thumbs.EnsureSandboxCovers(session.Profile.CacheDirectory);
        Viewport = new ExplorerViewport(this) { Key = "explorer" };
        _autoPush = new(_deployments, post: Post);
    }

    private void Post(Action callback)
    {
        if (_disposed) return;
        Root?.Host?.Dispatcher?.Post(() => { if (!_disposed) callback(); });
    }

    private void StartNotices()
    {
        _notices = new NoticeService(Root!.Clock ?? UIClock.CreateSystem(Root.Host!.Dispatcher!));
        _notices.Changed += Invalidate;
    }

    protected override void OnMount()
    {
        _state.LoadQuickFilters(_session.Profile);
        _state.Changed += OnSharedStateChanged;
        StartNotices();
        ConnectAutoPush();
        _saves.Run(Root!.Clock ?? UIClock.CreateSystem(Root.Host!.Dispatcher!));
        BindLibrary();
        if (!_unattended) Post(() => _ = RestoreStartupAsync());
        if (_session.StartupError is { } error) Error(error);
        if (_session.Settings.IsStartupAnnouncementEnabled) ReadAnnouncements(false);
        if (_session.Settings.IsAutoCheckAppUpdateEnabled && (!_session.IsSandbox || File.Exists(Path.Join(_session.Profile.CacheDirectory, "latest-release.json"))))
            _ = CheckUpdatesAsync(true);
        WatchClipboard();
        ScheduleMaintenance();
        if (Platform.Get<IAppearancePreference>() is { } appearance)
        {
            appearance.PrefersDarkChanged += AppearanceChanged;
            AppearanceChanged(appearance.PrefersDark);
        }
    }

    private async Task RestoreStartupAsync()
    {
        var settings = _session.Settings;
        string? message = !settings.CanSave ? Texts.SettingsWriteProtected
            : !settings.Proxy.Invalid ? null
            : settings.Proxy.DecryptionFailed ? Texts.WebProxyCredentialPasswordDecryptFailed : Texts.ProxyInvalid;
        if (message != null)
        {
            try
            {
                await _toolWindows.ShowDialogAsync<bool>(new("startup-error", Texts.Error, 520, 160, 320, 120, CompactDialog: true),
                    close => new FireAxeDialogContent(_state, Texts.Error, message, FireAxeDialogSemantic.Error, close),
                    _lifetime.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Error(ex); }
        }
        if (!_disposed && _session.PendingDirectory is { } pending) await OpenDirectoryAsync(pending);
    }

    private void AppearanceChanged(bool dark)
    {
        if (_state.Theme != AppColorTheme.Default || _state.Dark == dark) return;
        _state.Dark = dark;
        _state.NotifyChanged();
    }

    protected override void OnUnmount() => Dispose();

    private string? _lastGamePath;
    private bool _invalidGamePath, _dismissedGamePath;

    private void RefreshGamePath()
    {
        string path = _session.GamePath;
        if (_lastGamePath != path) _dismissedGamePath = false;
        _lastGamePath = path;
        _invalidGamePath = !GamePathUtils.CheckValidity(path);
    }

    private void OnSharedStateChanged()
    {
        RefreshGamePath();
        AppLocalization.SetEnglish(_state.English);
        _session.Settings.AddonNodeListItemViewKind = _state.ViewKind;
        _autoPush.Configure(_state.AutoPushMode, _state.AutoPushDelay);
        UpdateSyncMotion();
        Guard(() =>
        {
            _state.SaveQuickFilters();
            if (_session.Settings.ShowQuickFilterBar != _state.ShowQuickFilters)
            {
                _session.Settings.ShowQuickFilterBar = _state.ShowQuickFilters;
                _session.Settings.Save();
            }
        });
        Viewport.Refresh();
        Invalidate();
    }

    private double PreferredDetailsWidth => Math.Clamp(
        _session.Settings.DetailsPanelWidth is double width && double.IsFinite(width) ? width : 400,
        ExplorerLayout.DetailsMinimum, MaxDetails);

    public void Resize(double width, double height)
    {
        if (width <= 0 || height <= 0 || (_windowWidth == width && _windowHeight == height)) return;
        _windowWidth = width;
        _windowHeight = height;
        _detailsWidth = _resizePointer == null ? PreferredDetailsWidth
            : Math.Clamp(_detailsWidth, ExplorerLayout.DetailsMinimum, MaxDetails);
        if (IsMounted) Invalidate();
    }

    private void EndResize()
    {
        if (_resizePointer is not long id) return;
        _resizePointer = null;
        _session.Settings.DetailsPanelWidth = _detailsWidth;
        _session.Settings.RequestSave = true;
        _splitter.Current?.ReleasePointerCapture(id);
        _details.Current?.ClearStyleOverrides();
        Invalidate();
    }

    private Div Splitter() => new()
    {
        Class = "fa-splitter", Ref = _splitter,
        OnPointerDown = e =>
        {
            if (e.Button != PointerButtons.Left) return;
            _startX = e.Position.X;
            _startWidth = _detailsWidth;
            _resizePointer = e.PointerId;
            _splitter.Current?.SetPointerCapture(e.PointerId);
        },
        OnPointerMove = e =>
        {
            if (e.PointerId != _resizePointer) return;
            _detailsWidth = Math.Clamp(_startWidth + _startX - e.Position.X, ExplorerLayout.DetailsMinimum, MaxDetails);
            _details.Current?.SetStyleOverride("width", FormattableString.Invariant($"{_detailsWidth:0}px"));
        },
        OnPointerUp = _ => EndResize(), OnPointerCancel = _ => EndResize(),
        Children = { new Div { Class = "fa-splitter-grip" } }
    };

    private bool Fallback => _windowWidth < 800 || Viewport.Dragging || _fileDrag || _resizePointer != null;
    private void Notify(string text, NoticeKind kind = NoticeKind.Success)
    {
        if (!_disposed) _notices?.Show(text, statusBarFallback: Fallback, kind: kind);
    }
    private void Error(Exception error)
    {
        if (_disposed) return;
        BenchmarkError?.Invoke(error);
        _notices?.ShowAction(Explanations.Get(error, ExceptionExplanationScene.Notice), Texts.Details,
            () => _ = ShowExceptionAsync(error), Fallback, NoticeKind.Warning, details: error.Message);
    }

    private async Task ShowExceptionAsync(Exception error)
    {
        try
        {
            await _toolWindows.ShowDialogAsync<bool>(new("exception", Texts.Error, 520, 160, 320, 120, CompactDialog: true),
                close => new FireAxeDialogContent(_state, Texts.Error, "", FireAxeDialogSemantic.Exception, close,
                    error, _session.Profile.LogsDirectory), _lifetime.Token);
        }
        catch (OperationCanceledException) { }
    }
    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) { Error(error); }
    }

    private static Div Box(string cls, params Node[] children) =>
        new() { Class = cls, Children = new NodeList(children) };

    private static Div Button(string cls, string label, Action action, params Node[] children) => new()
    {
        Class = cls, Role = Role.Button, AriaLabel = label, TabIndex = 0,
        Children = new NodeList(children.Length == 0 ? [new TextBlock(label)] : children),
        OnClick = e => { e.StopPropagation(); action(); },
        OnKeyDown = e =>
        {
            if (e.Key is not ("Enter" or " ")) return;
            e.PreventDefault();
            e.StopPropagation();
            action();
        }
    };

    private static Div ActionButton(string text, Action action) => Button("fa-action", text, action);
    private static Node Tip(string text, Node node) => new C.ToolTip { Content = text, Children = new NodeList([node]) };

    private void HandleKey(KeyEvent e)
    {
        if (e.DefaultPrevented) return;
        if (e.Key is "Enter" or "Escape" or " ")
            for (var target = e.Target; target != null; target = target.Parent)
                if (target.HasClass("fa-toast")) return;
        bool handled = true;
        if (HasDialog) return;
        else if (MenuKey(e)) { }
        else if (e.Modifiers == KeyModifiers.Control && e.Key.Equals("o", StringComparison.OrdinalIgnoreCase))
            _ = PickFolderAndOpenAsync();
        else if (e.Modifiers == KeyModifiers.Control && e.Key == ",") OpenSettingsWindow();
        else if (_closed) return;
        else if (e.Modifiers == KeyModifiers.Control && e.Key.Equals("p", StringComparison.OrdinalIgnoreCase))
        {
            if (!_pushKeyDown) Push();
            _pushKeyDown = true;
        }
        else if (e.Modifiers == KeyModifiers.Control && e.Key.Equals("f", StringComparison.OrdinalIgnoreCase))
            _searchRef.Current?.Focus();
        else if (e.Target is InputElement || Root?.FocusManager.FocusedElement is InputElement) return;
        else if (e.Modifiers == KeyModifiers.Control && e.Key.Equals("x", StringComparison.OrdinalIgnoreCase)) StartMove();
        else if (e.Modifiers == KeyModifiers.Control && e.Key.Equals("v", StringComparison.OrdinalIgnoreCase)) MoveNodesHere(_movingNodes);
        else if (e.Modifiers == KeyModifiers.Alt && e.Key == "ArrowLeft") Up();
        else if (e.Key == "Delete" && Selected.Count > 0) DeleteNodes(Selected, e.Modifiers.HasFlag(KeyModifiers.Shift));
        else if (e.Key == "F2" && Selected.Count == 1) BeginRename(Selected[0]);
        else if (e.Key == "Enter" && e.Target?.Role == Role.Button) return;
        else handled = Viewport.HandleKey(e);
        if (handled) { e.PreventDefault(); e.StopPropagation(); }
    }

    internal void SelectionCommitted()
    {
        ResetEditors();
        Invalidate();
    }

    internal void OpenGroup(AddonNode node)
    {
        if ((node as AddonGroup ?? (node as RefAddonNode)?.ActualSourceAddon as AddonGroup) is { } group)
            Navigate(group);
    }

    private void Up() { if (_currentGroup != null) Navigate(_currentGroup.Group); }
    private void Navigate(AddonGroup? group)
    {
        if (group is { IsPendingDeletion: true } or { IsValid: false }) return;
        _currentGroup = group;
        ResetEditors();
        Refresh(true);
    }

    private void LocateNode(AddonNode node)
    {
        if (node.Root != _session.Root || !node.IsValid || node.IsPendingDeletion) return;
        _currentGroup = node.Group;
        ResetFilters([node]);
        _toolWindows.ActivateMain();
    }

    private void LocateNodeById(Guid id)
    {
        if (_session.Root is { } root && root.TryGetNodeById(id, out var found)) LocateNode(found);
    }

    private void TriggerRootCheck()
    {
        if (_closed || _session.Root is not { } root) return;
        Guard(() =>
        {
            root.Check();
            PromptAfterCheck(_session);
            Viewport.Refresh();
            Invalidate();
        });
    }

    private void OpenPushPreview()
    {
        _toolWindows.OpenOrActivate(new AppWindowSpec(
            "deployment-preview",
            Texts.DeploymentTitle, 900, 620, 640, 420, _session.Root),
            () => new DeploymentWindow(_session, _state, _thumbs, LocateNode, ManualPushAsync, RollbackAsync, () => CanRollbackPush, canPush: () => CanPreviewDeployment));
    }

    private LibraryTools Tools => new(_session, _state, _thumbs, LocateNode, _toolWindows);

    internal void OpenProblemListWindow() => _toolWindows.OpenOrActivate(
        new("problems", Texts.ProblemList, 700, 700, 560, 420, _session.Root),
        () => new AddonProblemListWindow(Tools, TriggerRootCheck));

    internal void OpenConflictListWindow() => _toolWindows.OpenOrActivate(
        new("conflicts", Texts.VpkConflictList, 980, 700, 760, 450, _session.Root),
        () => new VpkAddonConflictListWindow(Tools, OpenConflictIgnoreManager));

    internal void OpenConflictIgnoreManager() => _toolWindows.OpenOrActivate(
        new("conflict-ignore", Texts.ConflictIgnoreManager, 850, 700, 680, 550, _session.Root),
        () => new VpkConflictIgnoreManagerWindow(Tools));

    internal void OpenResourceUsage() => _toolWindows.OpenOrActivate(
        new("resource-usage", Texts.VpkResourceUsage, 1040, 680, 840, 540, _session.Root),
        () => new VpkResourceUsageWindow(Tools));

    internal void OpenDuplicateFinder() => _toolWindows.OpenOrActivate(
        new("duplicate-finder", Texts.VpkDuplicateFinder, 920, 640, 760, 480, _session.Root),
        () => new VpkDuplicateFinderWindow(Tools));

    internal void OpenSettingsWindow()
    {
        _toolWindows.OpenOrActivate(new AppWindowSpec(
            "settings",
            Texts.Settings + " - FireAxe Next",
            660, 680, 520, 420, _session.Root),
            () => new SettingsWindowView(_session, _state, OpenConflictIgnoreManager, () => IsPushing, windows: _toolWindows));
    }

    private WeakReference<AddonDependencyTreeWindow>? _dependencyTree;

    internal void OpenDependencyTreeWindow(AddonNode? focus = null)
    {
        _toolWindows.OpenOrActivate(new("dependency-tree", Texts.DependencyTree, 940, 660, 760, 500, _session.Root), () =>
        {
            var tree = new AddonDependencyTreeWindow(Tools);
            _dependencyTree = new(tree);
            return tree;
        });
        if (_dependencyTree?.TryGetTarget(out var current) == true) current.FocusOn(new(focus));
    }

    private async Task PickFolderAndOpenAsync()
    {
        var owner = HostWindow;
        if (owner is null) return;
        try
        {
            IFilePicker picker = new AwAuiFilePicker(Platform);
            var result = await picker.PickFolderAsync(Texts.OpenDirectory, _lifetime.Token);
            if (!IsMounted || result.Status == FilePickStatus.Cancelled) return;
            if (!result.IsOk || string.IsNullOrWhiteSpace(result.Value))
            {
                Notify(result.Error?.Message ?? Texts.FolderPickerUnavailable, NoticeKind.Warning);
                return;
            }

            await OpenDirectoryAsync(result.Value);
        }
        catch (Exception ex)
        {
            Notify(Texts.OpenFailed.FormatNoThrow(ex.Message), NoticeKind.Warning);
        }
    }

    private void OpenInExplorer(string path) => Launch(path, null);

    private void OpenWorkshop(ulong id) => Launch(null, new Uri($"https://steamcommunity.com/sharedfiles/filedetails/?id={id}"));

    private async void Launch(string? path, Uri? uri)
    {
        try
        {
            ILauncherService launcher = new AwAuiLauncherService(Platform, _session.Settings,
                new AwAuiDialogService(Platform, _toolWindows, HostWindow, _session.Root));
            bool opened = uri is not null
                ? await launcher.LaunchUriAsync(uri, _lifetime.Token)
                : !string.IsNullOrWhiteSpace(path) && await launcher.RevealAsync(path, _lifetime.Token);
            if (!opened) Notify(Texts.UnableToOpenTarget, NoticeKind.Warning);
        }
        catch (Exception ex) { Notify(ex.Message, NoticeKind.Warning); }
    }
    protected override Node Build()
    {
        BuildCount++;
        var root = new Div
        {
            Class = _state.RootClass, OnKeyDownCapture = HandleKey,
            OnKeyUp = e => { if (e.Key is "p" or "P" or "Control") _pushKeyDown = false; },
            OnPointerUp = e => { if (e.Button == PointerButtons.X1) Up(); },
            OnPointerDownCapture = OutsideMenu,
            Children = { Header() }
        };
        if (!_closed && _invalidGamePath && !_dismissedGamePath)
            root.Children.Add(Box("fa-banner warning", Icons.Make(Icons.Warning, 18),
                Box("fa-grow", Value(string.IsNullOrWhiteSpace(_lastGamePath)
                    ? Texts.GamePathNotConfiguredBannerMessage : Texts.GamePathInvalidBannerMessage)),
                ActionButton(Texts.OpenSettings, OpenSettingsWindow),
                Button("fa-icon-btn", Texts.Dismiss, () => { _dismissedGamePath = true; Invalidate(); }, Icons.Make(Icons.Dismiss, 14))));
        if (Announcement() is { } banner) root.Children.Add(banner);
        Div body;
        if (_closed)
            body = Box("fa-inspector-empty", ActionButton(Texts.OpenDirectory, () => _ = PickFolderAndOpenAsync()));
        else if (!_session.Settings.ShowAddonDetails) body = Box("fa-body", Explorer());
        else
        {
            var details = Inspector();
            details.Ref = _details;
            details.Style = FormattableString.Invariant($"width:{_detailsWidth:0}px;");
            body = Box("fa-body", Explorer(), Splitter(), details);
        }
        body.Ref = _noticeArea;
        root.Children.Add(body);
        AddFooterAndNotices(root, body);
        AddMenus(root);
        return root;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Inspect(null);
        _state.Changed -= OnSharedStateChanged;
        if (Root?.Host is { } host)
        {
            host.WindowActivated -= Activated;
            host.WindowStateChanged -= WindowStateChanged;
        }
        UpdateSyncMotion();
        _saves.Dispose();
        _maintenance?.Dispose();
        _clipboardTimer?.Dispose();
        if (Root != null && Platform.Get<IAppearancePreference>() is { } appearance)
            appearance.PrefersDarkChanged -= AppearanceChanged;
        _pendingMenu?.Dispose();
        _searchTimer?.Dispose();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        ClearUpdate();
        _notices?.Dispose();
        _lifetime.Cancel();
        CancelImport();
        _lifetime.Dispose();
        StopWatchingPlan();
        _autoPush.Dispose();
        _thumbs.Dispose();
        _session.Dispose();
    }
}

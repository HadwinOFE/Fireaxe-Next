using System.ComponentModel;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;

namespace FireAxe.AwAUIApp.Services;

internal sealed class ToolWindowManager(AppState state, Bitmap? appIcon, IAppProfilePaths paths, bool unattended = false) : IAppWindowRouter
{
    private readonly WindowPlacementStore _placements = new(paths);
    private readonly Dictionary<Window, AddonRoot> _bindings = [];
    private WindowManager? _windows;
    private Window? _main;
    private bool _dark, _english;

    public void AttachMain(Window window, WindowManager windows, AppSettings? settings = null)
    {
        _windows = windows;
        _main = window;
        _dark = state.Dark;
        _english = state.English;
        Configure(window, "main", settings);
        state.Changed += SyncAllWindowThemes;
        window.Closed += _ => state.Changed -= SyncAllWindowThemes;
    }

    internal AppState State => state;
    internal bool Attached => _main is { IsShown: true, IsClosed: false };
    internal Window? Find(string key) => _windows?.Find(key);
    public void ActivateMain()
    {
        if (_main is not { IsClosed: false } main) return;
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
        if (OperatingSystem.IsWindows() && main.TryGetPlatformHandle() is { IsValid: true, HandleDescriptor: "HWND" } hwnd
            && GetForegroundWindow() != hwnd.Handle)
        {
            var flash = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = hwnd.Handle,
                Flags = 2, // FLASHW_TRAY
                Count = 3
            };
            FlashWindowEx(ref flash);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    // One placement per kind even when multiple targets or import reports are open.
    private static string WindowKind(string? key) => key switch
    {
        { } value when value.StartsWith("tag-editor-", StringComparison.Ordinal) => "tag-editor",
        { } value when value.StartsWith("custom-image-", StringComparison.Ordinal) => "custom-image",
        { } value when value.StartsWith("import-result-", StringComparison.Ordinal) => "import-result",
        _ => key ?? ""
    };

    public void OpenOrActivate(AppWindowSpec spec, Func<IAppWindowContent> create)
    {
        if (_windows is null || spec.Root is { IsValid: false }) return;
        _windows.OpenOrActivate(spec.Key, () => CreateWindow(spec, _ => create()), spec.Owner ?? _main);
    }

    public Task<T?> ShowDialogAsync<T>(AppWindowSpec spec, Func<Action<T>, IAppWindowContent> create,
        CancellationToken ct = default)
    {
        if (_main is not { IsShown: true, IsClosed: false } || spec.Root is { IsValid: false })
            throw new InvalidOperationException("A modal dialog requires a live owner and library.");
        ct.ThrowIfCancellationRequested();
        var dialog = CreateWindow(spec, w => create(result => w.Close(result)));
        return dialog.ShowDialogAsync<T>(spec.Owner ?? _main, ct);
    }

    internal WindowOptions OptionsFor(AppWindowSpec spec, Rect? workArea = null)
    {
        var options = new WindowOptions
        {
            Title = spec.Title,
            Size = new Size(spec.Width, spec.Height),
            MinWidth = spec.MinWidth,
            MinHeight = spec.MinHeight,
            StartupLocation = unattended ? WindowStartupLocation.Manual : WindowStartupLocation.CenterOwner,
            Position = unattended ? new Point(-30000, -30000) : null,
            ShowActivated = !unattended,
            ShowInTaskbar = !unattended,
            Resizable = true,
            Theme = state.Dark ? WindowTheme.Dark : WindowTheme.Light,
            Icon = appIcon
        };
        if (!spec.CompactDialog) return options;

        double maxWidth = Math.Clamp((workArea?.Width ?? 584) - 64, 1, 520);
        double maxHeight = Math.Max(1, (workArea?.Height ?? 664) - 64);
        options.Resizable = false;
        options.ShowInTaskbar = false;
        // AwAUI 0.4.2 ExtendClientArea retains WS_SYSMENU on opaque Win32 windows
        // and reserves a 1 px top inset on Windows 11. None avoids both the inset and the caption.
        options.Decorations = WindowDecorations.None;
        options.CornerPreference = WindowCornerPreference.Round;
        options.MinWidth = Math.Min(320, maxWidth);
        options.MinHeight = Math.Min(spec.MinHeight, maxHeight);
        options.MaxWidth = maxWidth;
        options.MaxHeight = maxHeight;
        options.Size = new Size((float)Math.Clamp(spec.Width, options.MinWidth.Value, maxWidth),
            (float)Math.Min(spec.Height, maxHeight));
        options.SizeToContent = SizeToContent.Height;
        return options;
    }

    private Window CreateWindow(AppWindowSpec spec, Func<Window, IAppWindowContent> create)
    {
        var screen = spec.CompactDialog ? (spec.Owner ?? _main)?.CurrentScreen : null;
        var window = new Window(OptionsFor(spec, screen?.WorkingArea)) { Key = spec.Key };
        if (spec.CompactDialog) ConfigureDialog(window);
        else Configure(window, WindowKind(spec.Key));
        var view = create(window);
        window.Content = view as Node ?? throw new ArgumentException("Expected an AwAUI window view.");
        window.Closed += _ => view.Dispose();
        if (spec.Root is { } root)
        {
            _bindings.Add(window, root);
            var dispatcher = new AwAuiDispatcher(_main!.Host!.Dispatcher!);
            void RootChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName != nameof(AddonRoot.IsValid) || root.IsValid) return;
                if (dispatcher.CheckAccess()) CloseForRoot(root);
                else dispatcher.Post(() => CloseForRoot(root));
            }
            root.PropertyChanged += RootChanged;
            window.Closed += w =>
            {
                root.PropertyChanged -= RootChanged;
                _bindings.Remove(w);
            };
        }
        return window;
    }

    private void ConfigureDialog(Window window)
    {
        window.Opened += w =>
        {
            ApplyTheme(w);
            if (unattended || w.Host is not { } host) return;
            // SizeToContent applies the measured client size at the end of layout.
            Size? previous = null;
            void Fit(UIHost _)
            {
                if (w.IsClosed || previous == w.ClientSize) return;
                if (previous == null) w.CenterOnOwner();
                previous = w.ClientSize;
                w.EnsureOnScreen();
            }
            host.FrameCompleted += Fit;
            w.Closed += _ => host.FrameCompleted -= Fit;
        };
    }

    public void CloseForRoot(AddonRoot root)
    {
        foreach (var (window, bound) in _bindings.ToArray())
            if (ReferenceEquals(bound, root) && !window.IsClosed) window.Close();
    }

    private static WindowPlacement? LegacyPlacement(AppSettings? settings)
    {
        if (settings is not { MainWindowWidth: > 0 and double width, MainWindowHeight: > 0 and double height }
            || !double.IsFinite(width) || !double.IsFinite(height)
            || Application.Current?.Platform.Screens is not { } screens) return null;

        // 0.8.x stored desktop pixels for position but DIPs for client size. AwAUI uses DIPs for both.
        var saved = new WindowBounds(settings.MainWindowX, settings.MainWindowY, width, height);
        static WorkArea Pixels(Screen screen)
        {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            return new((int)Math.Round(area.X * scale), (int)Math.Round(area.Y * scale),
                (int)Math.Round(area.Width * scale), (int)Math.Round(area.Height * scale), scale);
        }
        var screen = screens.All.FirstOrDefault(s => saved.X is int x && saved.Y is int y && Pixels(s).Contains(x, y))
            ?? screens.Primary;
        if (screen == null) return null;
        var work = Pixels(screen);
        var layout = WindowLayout.Restore(saved, work, 0, 0);
        return new WindowPlacement(new Point((float)(layout.X / work.Scale), (float)(layout.Y / work.Scale)),
            new Size((float)layout.Width, (float)layout.Height),
            settings.IsMainWindowMaximized ? WindowState.Maximized : WindowState.Normal);
    }

    private void Configure(Window window, string key, AppSettings? legacy = null)
    {
        window.Icon = appIcon;
        if (!unattended && (_placements.Load(key) ?? LegacyPlacement(legacy)) is { } placement)
            window.ApplyPlacement(placement);
        window.Opened += w =>
        {
            if (!unattended) w.EnsureOnScreen();
            ApplyTheme(w);
        };
        // Forced lifetime shutdown can bypass ClosingRequested. Save only once closure is certain.
        WindowPlacement? closing = null;
        window.ClosingRequested += e => closing = e.Cancel ? null : window.GetPlacement();
        window.Closed += w => _placements.Save(key, closing ?? w.GetPlacement());
    }

    private void SyncAllWindowThemes()
    {
        if (_windows is null) return;
        bool themeChanged = _dark != state.Dark, languageChanged = _english != state.English;
        if (!themeChanged && !languageChanged) return;
        _dark = state.Dark;
        _english = state.English;
        if (languageChanged) AppLocalization.SetEnglish(_english);
        foreach (var window in _windows.Windows)
        {
            if (themeChanged) ApplyTheme(window);
            if (!languageChanged) continue;
            window.Title = WindowKind(window.Key) switch
            {
                "settings" => Texts.Settings + " - FireAxe Next",
                "settings-key" => Texts.Settings,
                "problems" => Texts.ProblemList,
                "conflicts" => Texts.VpkConflictList,
                "conflict-ignore" => Texts.ConflictIgnoreManager,
                "conflict-picker" => Texts.ConflictIgnoreAddMods,
                "resource-usage" => Texts.VpkResourceUsage,
                "duplicate-finder" => Texts.VpkDuplicateFinder,
                "dependency-tree" => Texts.DependencyTree,
                "dependency-unlink" => Texts.DependencyUnlink,
                "workshop-addon" => Texts.WorkshopAddon,
                "workshop-collection" => Texts.WorkshopCollection,
                "workshop-dependencies" => Texts.CheckRequiredItems,
                "workshop-updates" => Texts.WorkshopUpdatesAvailable,
                "downloads" => Texts.DownloadList,
                "ignored-updates" => Texts.IgnoredWorkshopUpdates,
                "deployment-preview" or "deployment-confirm" => Texts.DeploymentTitle,
                "workshop-local" => Texts.WorkshopToLocal,
                "workshop-finder" => Texts.WorkshopVpkFinder,
                "file-cleaner" => Texts.FileCleaner,
                "auto-name" => Texts.AddonNameAutoSetter,
                "filename-fixer" => Texts.FileNameFixer,
                "tag-manager" => Texts.TagManager,
                "tag-editor" => Texts.TagEditor,
                "add-tag" => Texts.AddTag,
                "custom-image" => Texts.CustomizePreviewImage,
                "import-result" => Texts.Import,
                "zip-encoding" => Texts.ZipNameEncoding,
                "node-picker" => Texts.Select,
                "about" => Texts.AboutApp,
                "licenses" => Texts.OpenSourceLicenses,
                "app-update" => Texts.Update,
                "push-permission" => Texts.Warning,
                _ => window.Title
            };
        }
    }

    private void ApplyTheme(Window window)
    {
        window.Theme = state.Dark ? WindowTheme.Dark : WindowTheme.Light;
        if (window.Decorations == WindowDecorations.None && window.Host is { } host)
        {
            // Keep the uncovered pixels behind the settling content on the same opaque surface.
            host.ClearColor = state.Dark ? Color.FromRgb(0x23, 0x23, 0x24) : Color.FromRgb(255, 255, 255);
            window.BorderColor = state.Dark ? Color.FromRgb(0x48, 0x48, 0x49) : Color.FromRgb(0xE5, 0xE6, 0xEB);
        }
        window.TitleBarColor = state.Dark ? Color.FromRgb(0x2A, 0x2A, 0x2B) : Color.FromRgb(0xF7, 0xF8, 0xFA);
        window.TitleBarTextColor = state.Dark ? Color.FromRgb(0xE5, 0xE6, 0xEB) : Color.FromRgb(0x1D, 0x21, 0x29);
        FireAxeTheme.ApplyVariant(window.Host, state.Dark);
    }
}

using FireAxe.ViewModels;
using FireAxe.AwAUIApp.Platform;

namespace FireAxe.AwAUIApp.Services;

internal sealed class AppState
{
    public AppRendererMode ActiveRenderer { get; init; } = AppRendererMode.Software;
    public bool Dark { get; set; } = true;
    public bool English { get; set; }
    public bool Animations { get; set; } = true;
    public bool AutoPushMode { get; set; }
    public int AutoPushDelay { get; set => field = Math.Clamp(value, 200, 5000); } = 2000;
    public bool ShowSourceBadge { get; set; } = true;
    public bool ShowGroupCount { get; set; }
    public bool ShowQuickFilters { get; set; } = true;
    public AddonNodeListItemViewKind ViewKind { get; set; } = AddonNodeListItemViewKind.MediumTile;
    public int TileSize
    {
        get => ViewKind switch
        {
            AddonNodeListItemViewKind.SmallTile => 75,
            AddonNodeListItemViewKind.LargeTile => 150,
            _ => 100
        };
        set => ViewKind = value switch
        {
            75 => AddonNodeListItemViewKind.SmallTile,
            150 => AddonNodeListItemViewKind.LargeTile,
            _ => AddonNodeListItemViewKind.MediumTile
        };
    }

    private string? _quickFile;

    public void LoadQuickFilters(IAppProfilePaths paths)
    {
        if (!paths.IsSandbox) return;
        _quickFile = Path.Join(paths.SettingsDirectory, "quick-filters.txt");
        if (!File.Exists(_quickFile)) return;
        SandboxProfilePaths.RejectLink(_quickFile);
        if (bool.TryParse(File.ReadAllText(_quickFile), out var visible)) ShowQuickFilters = visible;
    }

    public void SaveQuickFilters()
    {
        if (_quickFile is null) return;
        if (File.Exists(_quickFile)) SandboxProfilePaths.RejectLink(_quickFile);
        File.WriteAllText(_quickFile, ShowQuickFilters.ToString());
    }

    public bool TileVirtualization { get; set; } = true;
    public bool PropertyPanelAnimation { get; set; } = true;
    public AppColorTheme Theme { get; set; } = AppColorTheme.Dark;

    internal void Load(AppSettings settings, bool systemDark)
    {
        English = settings.Language == "en";
        AppLocalization.SetEnglish(English);
        Theme = settings.ColorTheme;
        Dark = Theme == AppColorTheme.Dark || Theme == AppColorTheme.Default && systemDark;
        Animations = settings.IsUiAnimationEnabled;
        PropertyPanelAnimation = settings.IsPropertyPanelAnimationEnabled;
        TileVirtualization = settings.IsTileVirtualizationEnabled;
        ShowSourceBadge = settings.IsSourceBadgeVisible;
        ShowGroupCount = settings.IsGroupCountVisible;
        ViewKind = settings.AddonNodeListItemViewKind;
        ShowQuickFilters = settings.ShowQuickFilterBar;
        AutoPushMode = settings.IsAutoPushEnabled;
        AutoPushDelay = settings.AutoPushDebounceMilliseconds;
    }

    public event Action? Changed;

    public string RootClass => (Dark ? "fa-root dark" : "fa-root light") + (Animations ? "" : " no-motion");

    public void NotifyChanged() => Changed?.Invoke();
}

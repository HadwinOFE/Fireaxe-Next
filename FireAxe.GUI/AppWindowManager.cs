using Avalonia.Controls;
using FireAxe.ViewModels;
using FireAxe.Views;
using System;
using System.ComponentModel;
using System.Threading.Tasks;

namespace FireAxe;

public class AppWindowManager : IAppWindowManager
{
    private readonly AppSettings _settings;
    private readonly DownloadItemListViewModel _downloadItemListViewModel;
    private readonly IProxyGenerationProvider _routes;

    private MainWindow? _mainWindow = null;
    private MainWindowViewModel? _mainWindowViewModel = null;
    private WindowReference<AppSettingsWindow>? _settingsWindowRef = null;
    private WindowReference<DownloadItemListWindow>? _downloadItemListWindowRef = null;
    private WindowReference<AboutWindow>? _aboutWindowRef = null;
    private WindowReference<AddonTagManagerWindow>? _tagManagerWindowRef = null;
    private WindowReference<AddonProblemListWindow>? _problemListWindowRef = null;
    private WindowReference<IgnoredWorkshopUpdatesWindow>? _ignoredWorkshopUpdatesWindowRef = null;
    private WindowReference<AddonDependencyTreeWindow>? _dependencyTree;
    private WindowReference<VpkConflictIgnoreManagerWindow>? _ignoreManager;
    private WindowReference<VpkAddonConflictListWindow>? _vpkConflictListWindowRef = null;

    public AppWindowManager(AppSettings settings, DownloadItemListViewModel downloadItemListViewModel, IProxyGenerationProvider routes)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(downloadItemListViewModel);
        ArgumentNullException.ThrowIfNull(routes);
        _settings = settings;
        _downloadItemListViewModel = downloadItemListViewModel;
        _routes = routes;
    }

    public MainWindow? MainWindow => _mainWindow;

    public MainWindowViewModel? MainWindowViewModel => _mainWindowViewModel;

    public MainWindow CreateMainWindow(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        if (_mainWindow is not null)
        {
            throw new InvalidOperationException("The main window already exists.");
        }

        _mainWindowViewModel = viewModel;
        _mainWindow = new MainWindow()
        {
            DataContext = viewModel
        };
        return _mainWindow;
    }

    public void OpenSettingsWindow()
    {
        var mainWindowViewModel = MainWindowViewModel;
        if (mainWindowViewModel is null)
        {
            return;
        }
        OpenWindow(ref _settingsWindowRef, () => new AppSettingsWindow
        {
            DataContext = new AppSettingsViewModel(_settings, mainWindowViewModel)
        });
    }

    public async Task OpenSettingsWindowForSteamApiKeyAsync(Window? owner = null)
    {
        var mainWindowViewModel = MainWindowViewModel;
        if (mainWindowViewModel is null)
        {
            return;
        }
        if (owner is null)
        {
            OpenSettingsWindow();
            _settingsWindowRef?.Get()?.FocusSteamApiKey();
            return;
        }

        // If a modeless settings window is already open, close it so only one
        // instance manages the Steam API key draft while this dialog is active.
        _settingsWindowRef?.Get()?.Close();
        var window = new AppSettingsWindow
        {
            DataContext = new AppSettingsViewModel(_settings, mainWindowViewModel)
        };
        window.Opened += (_, _) => window.FocusSteamApiKey();
        _settingsWindowRef = new(window);
        await window.ShowDialog(owner);
    }

    public void OpenDownloadListWindow()
    {
        OpenWindow(ref _downloadItemListWindowRef, () => new DownloadItemListWindow()
        {
            DataContext = _downloadItemListViewModel
        });
    }

    public void OpenAboutWindow()
    {
        OpenWindow(ref _aboutWindowRef, () => new AboutWindow());
    }

    public void OpenProblemListWindow()
    {
        var addonRoot = MainWindowViewModel?.AddonRoot;
        if (addonRoot is null)
        {
            return;
        }
        OpenWindow(ref _problemListWindowRef, () => new AddonProblemListWindow
        {
            DataContext = new AddonProblemListViewModel(addonRoot)
        });
    }

    public void OpenIgnoredWorkshopUpdatesWindow()
    {
        var addonRoot = MainWindowViewModel?.AddonRoot;
        if (addonRoot is null)
        {
            return;
        }
        // Single instance bound to the root it was opened with; it closes
        // itself when that root goes away, so reopening after a directory
        // switch creates a fresh window for the new root.
        OpenWindow(ref _ignoredWorkshopUpdatesWindowRef, () => new IgnoredWorkshopUpdatesWindow
        {
            DataContext = new IgnoredWorkshopUpdatesViewModel(addonRoot)
        });
    }

    private WindowReference<DeploymentWindow>? _deployment;

    public void OpenDeploymentWindow()
    {
        if (MainWindowViewModel is { CanPreviewDeployment: true, AddonRoot: { } root })
            OpenWindow(ref _deployment, () => CreateDeploymentWindow(root, false));
    }

    public Task<DeploymentDecision> ConfirmDeploymentAsync(AddonRoot root) =>
        (_settings.IsAutoPushEnabled || MainWindowViewModel?.IsAutoPushMode == true)
        && MainWindowViewModel?.AutoPush.NeedsManualSync != true
            ? Task.FromResult(DeploymentDecision.Cancel)
            : CreateDeploymentWindow(root, true).ShowDialog<DeploymentDecision>(MainWindow!);

    private DeploymentWindow CreateDeploymentWindow(AddonRoot root, bool confirm)
    {
        var main = MainWindowViewModel!;
        var window = new DeploymentWindow { DataContext = new DeploymentViewModel(root, confirm) };
        var hold = _settings.HoldManualDecision();
        void RootChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(main.AddonRoot) && main.AddonRoot != root) window.Close();
        }
        main.PropertyChanged += RootChanged;
        window.Closed += (_, _) =>
        {
            hold.Dispose();
            main.PropertyChanged -= RootChanged;
        };
        return window;
    }

    private WindowReference<VpkResourceUsageWindow>? _usage;

    public void OpenVpkResourceUsageWindow()
    {
        if (MainWindowViewModel is not { AddonRoot: { } root } main) return;
        OpenWindow(ref _usage, () =>
        {
            var window = new VpkResourceUsageWindow { DataContext = new VpkResourceUsageViewModel(root) };
            void RootChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(main.AddonRoot) && main.AddonRoot != root) window.Close();
            }
            main.PropertyChanged += RootChanged;
            window.Closed += (_, _) => main.PropertyChanged -= RootChanged;
            return window;
        });
    }

    private WindowReference<VpkDuplicateFinderWindow>? _duplicateFinder;

    public void OpenVpkDuplicateFinderWindow()
    {
        if (MainWindowViewModel is not { AddonRoot: { } root } main) return;
        OpenWindow(ref _duplicateFinder, () =>
        {
            var window = new VpkDuplicateFinderWindow { DataContext = new VpkDuplicateFinderViewModel(root) };
            void RootChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(main.AddonRoot) && main.AddonRoot != root) window.Close();
            }
            main.PropertyChanged += RootChanged;
            window.Closed += (_, _) => main.PropertyChanged -= RootChanged;
            return window;
        });
    }

    public void OpenTagManagerWindow()
    {
        var mainWindowViewModel = MainWindowViewModel;
        if (mainWindowViewModel is null)
        {
            return;
        }
        OpenWindow(ref _tagManagerWindowRef, () => new AddonTagManagerWindow()
        {
            DataContext = new AddonTagManagerViewModel(mainWindowViewModel)
        });
    }

    public void OpenDependencyTreeWindow(AddonNode? focusAddon = null)
    {
        if (MainWindowViewModel is not { AddonRoot: { } root } main) return;
        OpenWindow(ref _dependencyTree, () =>
        {
            var window = new AddonDependencyTreeWindow { DataContext = new AddonDependencyTreeViewModel(root) };
            void RootChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(main.AddonRoot) && main.AddonRoot != root) window.Close();
            }
            main.PropertyChanged += RootChanged;
            window.Closed += (_, _) => main.PropertyChanged -= RootChanged;
            return window;
        });
        if (_dependencyTree?.Get()?.DataContext is AddonDependencyTreeViewModel model)
            model.Focus(focusAddon);
    }

    public void OpenVpkConflictIgnoreManager()
    {
        if (MainWindowViewModel?.AddonRoot is not { } root) return;
        OpenWindow(ref _ignoreManager, () => new VpkConflictIgnoreManagerWindow
        {
            DataContext = new VpkConflictIgnoreManagerViewModel(root, _settings)
        });
    }

    public void OpenVpkConflictListWindow()
    {
        var addonRoot = MainWindowViewModel?.AddonRoot;
        if (addonRoot is null)
        {
            return;
        }
        OpenWindow(ref _vpkConflictListWindowRef, () => new VpkAddonConflictListWindow
        {
            DataContext = new VpkAddonConflictListViewModel(addonRoot, this)
        });
    }

    public void OpenWorkshopVpkFinderWindow()
    {
        var mainWindowViewModel = MainWindowViewModel;
        if (mainWindowViewModel is null)
        {
            return;
        }
        var window = new WorkshopVpkFinderWindow
        {
            DataContext = new WorkshopVpkFinderViewModel(mainWindowViewModel, _routes)
        };
        window.Show();
    }

    public void OpenFileCleanerWindow()
    {
        var addonRoot = MainWindowViewModel?.AddonRoot;
        if (addonRoot is null)
        {
            return;
        }
        var window = new FileCleanerWindow
        {
            DataContext = new FileCleanerViewModel(addonRoot)
        };
        window.Show();
    }

    public void OpenAddonNameAutoSetterWindow()
    {
        var addonRoot = MainWindowViewModel?.AddonRoot;
        if (addonRoot is null)
        {
            return;
        }
        var window = new AddonNameAutoSetterWindow
        {
            DataContext = new AddonNameAutoSetterViewModel(addonRoot)
        };
        window.Show();
    }

    public void OpenFileNameFixerWindow()
    {
        var addonRoot = MainWindowViewModel?.AddonRoot;
        if (addonRoot is null)
        {
            return;
        }
        var window = new FileNameFixerWindow
        {
            DataContext = new FileNameFixerViewModel(addonRoot)
        };
        window.Show();
    }

    private static void OpenWindow<T>(ref WindowReference<T>? windowRef, Func<T> windowFactory) where T : Window
    {
        if (windowRef is null || windowRef.Get() is null)
        {
            windowRef = new(windowFactory());
        }
        var window = windowRef.Get()!;
        window.Show();
        window.Activate();
    }
}

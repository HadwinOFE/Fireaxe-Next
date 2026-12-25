using Avalonia.Controls;
using FireAxe.ViewModels;
using FireAxe.Views;
using System;
using System.Threading.Tasks;

namespace FireAxe;

public interface IAppWindowManager
{
    MainWindow? MainWindow { get; }

    MainWindowViewModel? MainWindowViewModel { get; }

    MainWindow CreateMainWindow(MainWindowViewModel viewModel);

    void OpenSettingsWindow();

    Task OpenSettingsWindowForSteamApiKeyAsync(Window? owner = null)
    {
        OpenSettingsWindow();
        return Task.CompletedTask;
    }

    void OpenDownloadListWindow();

    void OpenIgnoredWorkshopUpdatesWindow();

    void OpenAboutWindow();

    void OpenProblemListWindow();

    void OpenDeploymentWindow();

    Task<DeploymentDecision> ConfirmDeploymentAsync(AddonRoot root);

    void OpenVpkResourceUsageWindow();
    void OpenVpkDuplicateFinderWindow();

    void OpenTagManagerWindow();

    void OpenDependencyTreeWindow(AddonNode? focusAddon = null);

    void OpenVpkConflictIgnoreManager();

    void OpenVpkConflictListWindow();

    void OpenWorkshopVpkFinderWindow();

    void OpenFileCleanerWindow();

    void OpenAddonNameAutoSetterWindow();

    void OpenFileNameFixerWindow();
}

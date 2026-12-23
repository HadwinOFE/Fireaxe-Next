using FireAxe.ViewModels;
using FireAxe.Views;
using System;

namespace FireAxe;

public interface IAppWindowManager
{
    MainWindow? MainWindow { get; }

    MainWindowViewModel? MainWindowViewModel { get; }

    MainWindow CreateMainWindow(MainWindowViewModel viewModel);

    void OpenSettingsWindow();

    void OpenDownloadListWindow();

    void OpenIgnoredWorkshopUpdatesWindow();

    void OpenAboutWindow();

    void OpenProblemListWindow();

    void OpenVpkResourceUsageWindow();

    void OpenTagManagerWindow();

    void OpenDependencyTreeWindow(AddonNode? focusAddon = null);

    void OpenVpkConflictIgnoreManager();

    void OpenVpkConflictListWindow();

    void OpenWorkshopVpkFinderWindow();

    void OpenFileCleanerWindow();

    void OpenAddonNameAutoSetterWindow();

    void OpenFileNameFixerWindow();
}

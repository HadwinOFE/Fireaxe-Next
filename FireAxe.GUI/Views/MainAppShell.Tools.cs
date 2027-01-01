using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell
{
    private WeakReference<WorkshopToLocalWindow>? _conversion;

    private void ConvertLocal(IEnumerable<AddonNode> nodes)
    {
        _toolWindows.OpenOrActivate(new("workshop-local", Texts.WorkshopToLocal, 780, 640, 680, 580, _session.Root), () =>
        {
            var window = new WorkshopToLocalWindow(Tools);
            _conversion = new(window);
            return window;
        });
        if (_conversion != null && _conversion.TryGetTarget(out var current) && nodes.Any()) current.Preselect(nodes);
    }

    private void OpenFinder() => _toolWindows.OpenOrActivate(
        new("workshop-finder", Texts.WorkshopVpkFinder, 700, 700, 600, 440, _session.Root),
        () => new WorkshopVpkFinderWindow(Tools, () => _currentGroup));

    private void OpenCleaner() => _toolWindows.OpenOrActivate(
        new("file-cleaner", Texts.FileCleaner, 700, 700, 640, 500, _session.Root), () => new FileCleanerWindow(Tools));

    private void OpenAutoName() => _toolWindows.OpenOrActivate(
        new("auto-name", Texts.AddonNameAutoSetter, 700, 700, 660, 500, _session.Root), () => new AddonNameAutoSetterWindow(Tools));

    private void OpenFixer() => _toolWindows.OpenOrActivate(
        new("filename-fixer", Texts.FileNameFixer, 700, 700, 600, 440, _session.Root), () => new FileNameFixerWindow(Tools));

    private void OpenTagManager() => _toolWindows.OpenOrActivate(
        new("tag-manager", Texts.TagManager, 520, 620, 460, 440, _session.Root), () => new AddonTagManagerWindow(Tools));

    private void OpenAbout() => _toolWindows.OpenOrActivate(
        new("about", Texts.AboutApp, 640, 520, 460, 320), () => new AboutWindow(_state, _toolWindows, _session.Profile));

    private void OpenLicenses() => _toolWindows.OpenOrActivate(
        new("licenses", Texts.OpenSourceLicenses, 880, 600, 540, 360), () => new OpenSourceLicensesWindow(_state));
}

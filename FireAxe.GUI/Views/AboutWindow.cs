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

internal sealed partial class AboutWindow(AppState state, IAppWindowRouter windows, IAppProfilePaths profile)
    : ToolWindowContent(state)
{
    private readonly AwAUI.Graphics.Bitmap? _icon = IconLoader.TryLoadAppIcon();
    protected override void Cleanup() => _icon?.Dispose();

    private Node Link(string caption, string name, string url) => Box("fa-inline", T(caption),
        Tip(url, ActionButton(name, () => Run(() => new AwAuiLauncherService(Platform).LaunchUriAsync(new Uri(url), Lifetime)))));

    internal Task OpenLicensesAsync() => windows.ShowDialogAsync<bool>(
        new("licenses", Texts.OpenSourceLicenses, 880, 600, 540, 360, Owner: HostWindow),
        _ => new OpenSourceLicensesWindow(State), Lifetime);

    protected override Node Build()
    {
        var name = Box("fa-inline");
        if (_icon != null) name.Children.Add(new Image { Source = ImageSource.FromBitmap(_icon), Width = 64, Height = 64 });
        name.Children.Add(Box("fa-stack", T("FireAxe Next", "fa-section-title fa-selectable"),
            T(Texts.VersionColon + AppGlobal.VersionString, "fa-selectable"), T("Powered by AwAUI", "fa-tool-muted"),
            T("Framework: " + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, "fa-tool-muted fa-selectable")));
        return WindowBody(ToolWindowHeader(Icons.Info, Texts.AboutApp),
            Box("fa-stack fa-tool-scroll", name, T(Texts.AppDescription, "fa-selectable"),
                T(Texts.MaintainerColon + "HadwinOFE", "fa-selectable"),
                Link(Texts.GitHubRepoColon, "HadwinOFE/Fireaxe-Next", "https://github.com/HadwinOFE/Fireaxe-Next"),
                Link(Texts.BasedOnUpstreamColon, "ktxiaok/FireAxe (KtOrangeeK)", "https://github.com/ktxiaok/FireAxe"),
                T(Texts.LicenseColon + "Apache-2.0", "fa-selectable")),
            Box("fa-tool-footer", ActionButton(Texts.OpenSourceLicenses, () => Run(OpenLicensesAsync), primary: true),
                ActionButton(Texts.OpenLogDirectory, () => Reveal(profile.LogsDirectory))));
    }
}

internal sealed partial class AppAlreadyRunningMessageWindow(AppState state) : ToolWindowContent(state)
{
    protected override void Accept() => Escape();
    protected override Node Build() => WindowBody(ToolWindowHeader(Icons.Info, "FireAxe Next"),
        Box("fa-tool-scroll", T(Texts.AppAlreadyRunningMessage, "fa-selectable")),
        Box("fa-tool-footer", ActionButton(Texts.Ok, Escape, primary: true)));
}

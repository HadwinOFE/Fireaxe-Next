using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.ViewModels;

namespace FireAxe.Views;

public partial class AppUpdateWindow : Window
{
    public AppUpdateWindow()
    {
        InitializeComponent();
        Opened += (_, _) => later.Focus();
        Closed += (_, _) =>
        {
            if (DataContext is AppUpdateViewModel { CanIgnore: true } model) model.Dispose();
        };
    }

    private AppUpdateViewModel Model => (AppUpdateViewModel)DataContext!;

    private async void Download(object? sender, RoutedEventArgs e) => await Model.DownloadAsync();
    private async void ConfirmMirror(object? sender, RoutedEventArgs e) => await Model.DownloadAsync(confirmMirror: true);
    private void CancelDownload(object? sender, RoutedEventArgs e) => Model.CancelDownload();
    private async void Install(object? sender, RoutedEventArgs e) => await Model.InstallAsync();
    private void OpenRelease(object? sender, RoutedEventArgs e) => Utils.OpenWebsite(Model.ReleaseUrl);
    private void Ignore(object? sender, RoutedEventArgs e)
    {
        if (!Model.CanIgnore) return;
        Close(UpdateRequestReply.Ignore);
    }
    private void Later(object? sender, RoutedEventArgs e) => Close(UpdateRequestReply.None);
}

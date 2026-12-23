using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.ViewModels;

namespace FireAxe.Views;

public partial class DeploymentPreviewView : UserControl
{
    public DeploymentPreviewView() => InitializeComponent();

    private async void Refresh(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DeploymentViewModel model) await model.RefreshAsync();
    }
}

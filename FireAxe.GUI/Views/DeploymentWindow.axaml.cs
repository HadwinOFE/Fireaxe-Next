using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.ViewModels;

namespace FireAxe.Views;

public partial class DeploymentWindow : Window
{
    public DeploymentWindow()
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (DataContext is DeploymentViewModel model) await model.RefreshAsync();
        };
        Closed += (_, _) => (DataContext as DeploymentViewModel)?.Dispose();
    }

    private void Disable(object? sender, RoutedEventArgs e) => Close(DeploymentDecision.DisableAndPush);
    private void Cancel(object? sender, RoutedEventArgs e) => Close(DeploymentDecision.Cancel);
    private void Push(object? sender, RoutedEventArgs e) => Close(DeploymentDecision.Push);
}

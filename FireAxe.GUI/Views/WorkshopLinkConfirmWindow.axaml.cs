using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FireAxe.Views;

public partial class WorkshopLinkConfirmWindow : Window
{
    public WorkshopLinkConfirmWindow() => InitializeComponent();

    public WorkshopLinkConfirmWindow(string link) : this() => linkText.Text = link;

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
    private void Create(object? sender, RoutedEventArgs e) => Close(true);
}

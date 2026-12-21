using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.Resources;
using FireAxe.ViewModels;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.Views;

public partial class WorkshopUpdatePromptWindow : Window
{
    public WorkshopUpdatePromptWindow() : this([]) { }

    public WorkshopUpdatePromptWindow(IReadOnlyList<string> items)
    {
        InitializeComponent();
        count.Text = items.Count.ToString();
        summary.Text = Texts.WorkshopUpdatesAvailableMessage.FormatNoThrow(items.Count);
        names.ItemsSource = items.Take(10).ToArray();
        more.IsVisible = items.Count > 10;
        more.Text = Texts.WorkshopUpdatesMoreMessage.FormatNoThrow(items.Count);
        Opened += (_, _) => later.Focus();
    }

    private void UpdateAll(object? sender, RoutedEventArgs e) => Close(WorkshopUpdatePromptReply.UpdateAll);
    private void Ignore(object? sender, RoutedEventArgs e) => Close(WorkshopUpdatePromptReply.IgnoreThisVersion);
    private void Later(object? sender, RoutedEventArgs e) => Close(WorkshopUpdatePromptReply.Later);
}

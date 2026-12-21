using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.Resources;
using FireAxe.ViewModels;
using System;

namespace FireAxe.Views;

public partial class WorkshopToLocalWindow : Window
{
    public WorkshopToLocalWindow()
    {
        InitializeComponent();
        Closing += (_, args) =>
        {
            if (args.CloseReason == WindowCloseReason.WindowClosing &&
                DataContext is WorkshopToLocalViewModel { IsBusy: true, RootIsValid: true }) args.Cancel = true;
        };
    }

    private async void ConvertSelected(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (DataContext is WorkshopToLocalViewModel model)
                await model.ConvertAsync(text => CommonMessageBoxes.ConfirmDanger(this, text, Texts.WorkshopToLocal));
        }
        catch (Exception ex)
        {
            if (IsVisible) await CommonMessageBoxes.ReportEventError(this, ex);
        }
    }
}
